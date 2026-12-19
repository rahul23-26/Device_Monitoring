using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Identity;

/// <summary>Registers the device once (token + CSR -> certificate) and loads the stored identity on later starts.</summary>
public sealed class EnrollmentService(IOptions<AgentOptions> options, CertificateStore store, PlatformApiClient api, AgentState state, ILogger<EnrollmentService> logger)
{
    private readonly AgentOptions _options = options.Value;

    public async Task EnsureEnrolledAsync(CancellationToken ct)
    {
        if (store.HasIdentity)
        {
            state.DeviceId = store.LoadDeviceId();
            logger.LogInformation("Device {DeviceCode} already enrolled as {DeviceId}; certificate expires {Expiry}", _options.DeviceCode, state.DeviceId, store.CertificateExpiry());
            await RefreshFromServerAsync(ct);
            return;
        }

        var token = _options.EnrollmentToken;
        if (string.IsNullOrWhiteSpace(token) && File.Exists(_options.EnrollmentTokenFile))
        {
            token = (await File.ReadAllTextAsync(_options.EnrollmentTokenFile, ct)).Trim();
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException($"No identity and no enrollment token (Agent:EnrollmentToken or file {_options.EnrollmentTokenFile}).");
        }

        var csr = store.CreateCsr(_options.DeviceCode);
        var request = new RegisterDeviceRequest(token, _options.DeviceCode, string.IsNullOrWhiteSpace(_options.DeviceName) ? _options.DeviceCode : _options.DeviceName,
            _options.DeviceClassCode, csr, AgentState.AgentVersion, Environment.OSVersion.VersionString, HardwareProbe.Describe());

        var attempt = 0;
        while (true)
        {
            try
            {
                var response = await api.RegisterAsync(request, ct);
                store.Store(response.DeviceId, response.CertificatePem, response.CaChainPem);
                state.DeviceId = response.DeviceId;
                state.Configuration = response.Configuration;
                state.SigningKeys = response.SigningKeys;
                api.ResetIdentity();
                await UseAnnouncedAddressAsync(response.Endpoints.ApiBaseUrl, ct);
                if (File.Exists(_options.EnrollmentTokenFile))
                {
                    File.Delete(_options.EnrollmentTokenFile); // single use
                }

                logger.LogInformation("Enrolled as device {DeviceId}; {Keys} signing key(s) pinned", response.DeviceId, response.SigningKeys.Count);
                return;
            }
            catch (PlatformApiException ex) when (!ex.IsTransient)
            {
                throw new InvalidOperationException("Enrollment rejected: " + ex.Message, ex);
            }
            catch (Exception ex) when (ex is HttpRequestException or PlatformApiException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                attempt++;
                var delay = TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, attempt)));
                logger.LogWarning("Enrollment attempt {Attempt} failed ({Error}); retrying in {Delay}", attempt, ex.Message, delay);
                await Task.Delay(delay, ct);
            }
        }
    }

    /// <summary>
    /// The platform names the address devices should use from now on. This device takes it only when it can reach the platform
    /// there. A platform behind a deployment portal names an address of its own network, which a device outside cannot
    /// resolve: that device keeps the address it registered at, which is also the one it uses after every restart.
    /// </summary>
    private async Task UseAnnouncedAddressAsync(string? announced, CancellationToken ct)
    {
        var configured = api.BaseUrl;
        if (string.IsNullOrWhiteSpace(announced) || string.Equals(announced.TrimEnd('/'), configured, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        api.BaseUrl = announced;
        var reachable = false;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            reachable = await api.PingAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }

        if (!reachable)
        {
            api.BaseUrl = configured;
            logger.LogWarning("The platform announced the address {Announced}, which this device cannot reach; it keeps using {Configured}", announced, configured);
        }
    }

    /// <summary>Renews the certificate over mTLS when it is close to expiry. Safe to call often; returns true when a new certificate was stored.</summary>
    public async Task<bool> RenewCertificateIfNeededAsync(CancellationToken ct)
    {
        var expiry = store.CertificateExpiry();
        if (expiry is null || expiry.Value - DateTimeOffset.UtcNow > TimeSpan.FromDays(Math.Max(1, _options.CertificateRenewBeforeDays)))
        {
            return false;
        }

        try
        {
            var deviceId = store.LoadDeviceId();
            var renewed = await api.RenewCertificateAsync(deviceId, store.CreateCsr(_options.DeviceCode), ct);
            store.Store(deviceId, renewed.CertificatePem, renewed.CaChainPem);
            api.ResetIdentity();
            logger.LogInformation("Device certificate renewed; new expiry {Expiry}", renewed.CertificateExpiresAt);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or PlatformApiException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Certificate renewal failed ({Error}); will retry at the next heartbeat", ex.Message);
            return false;
        }
    }

    private async Task RefreshFromServerAsync(CancellationToken ct)
    {
        try
        {
            var me = await api.GetMeAsync(ct);
            state.Configuration = me.Configuration;
            state.SigningKeys = me.SigningKeys;
            logger.LogInformation("Configuration refreshed from platform; expected model version {Version}", me.ExpectedModelVersionId);
        }
        catch (Exception ex) when (ex is HttpRequestException or PlatformApiException or TaskCanceledException)
        {
            logger.LogWarning("Platform unreachable at start ({Error}); continuing with cached state", ex.Message);
        }
    }
}

public static class HardwareProbe
{
    public static HardwareInfo Describe()
    {
        var arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        var (memTotal, _) = Telemetry.ResourceSampler.ReadMemoryMb();
        var (diskTotal, _) = Telemetry.ResourceSampler.ReadDiskMb(Path.GetTempPath());
        return new HardwareInfo(arch, Environment.ProcessorCount, memTotal, diskTotal, null);
    }
}
