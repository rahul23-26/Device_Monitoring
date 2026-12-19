using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Platform;

/// <summary>
/// HTTP client for the platform: anonymous registration, then mTLS for everything else. Every request with the device
/// identity is also signed with the device key, for a platform behind a proxy that ends TLS. Telemetry uploads are
/// idempotent (client batch ids + Idempotency-Key) so retries after a lost acknowledgement never duplicate data.
/// </summary>
public sealed class PlatformApiClient : IDisposable
{
    private readonly AgentOptions _options;
    private readonly CertificateStore _store;
    private readonly ILogger<PlatformApiClient> _logger;
    private readonly object _lock = new();
    private readonly HttpMessageHandler? _testHandler;
    private HttpClient? _client;
    private string _baseUrl;

    public PlatformApiClient(IOptions<AgentOptions> options, CertificateStore store, ILogger<PlatformApiClient> logger) : this(options, store, logger, null) { }

    /// <summary>Test constructor: all traffic goes through the given handler.</summary>
    public PlatformApiClient(IOptions<AgentOptions> options, CertificateStore store, ILogger<PlatformApiClient> logger, HttpMessageHandler? testHandler)
    {
        _options = options.Value;
        _store = store;
        _logger = logger;
        _testHandler = testHandler;
        _baseUrl = _options.ApiBaseUrl.TrimEnd('/');
    }

    public string BaseUrl
    {
        get => _baseUrl;
        set
        {
            lock (_lock)
            {
                _baseUrl = value.TrimEnd('/');
                _client?.Dispose();
                _client = null;
            }
        }
    }

    /// <summary>Drops the cached client so the next call picks up a new certificate.</summary>
    public void ResetIdentity()
    {
        lock (_lock)
        {
            _client?.Dispose();
            _client = null;
        }
    }

    public async Task<RegisterDeviceResponse> RegisterAsync(RegisterDeviceRequest request, CancellationToken ct)
    {
        using var client = CreateClient(withClientCertificate: false);
        using var response = await client.PostAsJsonAsync("/api/devices/register", request, AgentJsonContext.Default.RegisterDeviceRequest, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AgentJsonContext.Default.RegisterDeviceResponse, ct))!;
    }

    public async Task<AgentMeResponse> GetMeAsync(CancellationToken ct)
    {
        using var response = await Client.GetAsync("/api/agent/me", ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AgentJsonContext.Default.AgentMeResponse, ct))!;
    }

    public async Task<RenewCertificateResponse> RenewCertificateAsync(Guid deviceId, string csrPem, CancellationToken ct)
    {
        using var response = await Client.PostAsJsonAsync($"/api/devices/{deviceId}/certificates/renew", new RenewCertificateRequest(csrPem), AgentJsonContext.Default.RenewCertificateRequest, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AgentJsonContext.Default.RenewCertificateResponse, ct))!;
    }

    public async Task HeartbeatAsync(Heartbeat heartbeat, CancellationToken ct)
    {
        using var response = await Client.PostAsJsonAsync("/api/agent/heartbeat", heartbeat, AgentJsonContext.Default.Heartbeat, ct);
        await EnsureSuccessAsync(response, ct);
    }

    /// <summary>Waits up to the given time for commands (long poll). Returns an empty list when there are none.</summary>
    public async Task<IReadOnlyList<DeviceCommand>> ReceiveCommandsAsync(int waitSeconds, CancellationToken ct)
    {
        using var response = await Client.GetAsync($"/api/agent/commands?wait={waitSeconds}", ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AgentJsonContext.Default.DeviceCommandBatch, ct))!.Commands;
    }

    public async Task<bool> PingAsync(CancellationToken ct)
    {
        try
        {
            using var response = await Client.GetAsync("/api/agent/ping", ct);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    public async Task ReportProgressAsync(DeploymentProgress progress, CancellationToken ct)
    {
        using var response = await Client.PostAsJsonAsync($"/api/agent/deployments/{progress.CampaignId}/progress", progress, AgentJsonContext.Default.DeploymentProgress, ct);
        await EnsureSuccessAsync(response, ct);
    }

    public async Task<TelemetryAck> UploadInferenceAsync(InferenceTelemetryBatch batch, Guid idempotencyKey, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/telemetry/inference")
        {
            Content = JsonContent.Create(batch, AgentJsonContext.Default.InferenceTelemetryBatch),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey.ToString());
        using var response = await Client.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AgentJsonContext.Default.TelemetryAck, ct))!;
    }

    public async Task<TelemetryAck> UploadDeviceSamplesAsync(DeviceTelemetryBatch batch, Guid idempotencyKey, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/telemetry/device")
        {
            Content = JsonContent.Create(batch, AgentJsonContext.Default.DeviceTelemetryBatch),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey.ToString());
        using var response = await Client.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AgentJsonContext.Default.TelemetryAck, ct))!;
    }

    /// <summary>Problems of this device for the platform's Error Center (POST /api/agent/errors).</summary>
    public async Task ReportErrorsAsync(AgentErrorBatch batch, CancellationToken ct)
    {
        using var response = await Client.PostAsJsonAsync("/api/agent/errors", batch, AgentJsonContext.Default.AgentErrorBatch, ct);
        await EnsureSuccessAsync(response, ct);
    }

    /// <summary>Training readings of this device for its dataset on the platform (POST /api/agent/training/readings); returns how many were new.</summary>
    public async Task<int> SendTrainingReadingsAsync(AgentReadingBatch batch, CancellationToken ct)
    {
        using var response = await Client.PostAsJsonAsync("/api/agent/training/readings", batch, AgentJsonContext.Default.AgentReadingBatch, ct);
        await EnsureSuccessAsync(response, ct);
        var ack = await response.Content.ReadFromJsonAsync(AgentJsonContext.Default.TrainingReadingsAck, ct);
        return ack?.Added ?? 0;
    }

    /// <summary>Result of a training run on this device, with the new model when it should replace the one in use (POST /api/agent/training/runs).</summary>
    public async Task<string> ReportTrainingRunAsync(AgentTrainingRun run, CancellationToken ct)
    {
        using var response = await Client.PostAsJsonAsync("/api/agent/training/runs", run, AgentJsonContext.Default.AgentTrainingRun, ct);
        await EnsureSuccessAsync(response, ct);
        var ack = await response.Content.ReadFromJsonAsync(AgentJsonContext.Default.TrainingRunAck, ct);
        return ack?.Status ?? string.Empty;
    }

    /// <summary>The command that brings this device to the model the platform expects it to run (GET /api/agent/target); null when it runs it already.</summary>
    /// <param name="runsNoModel">Told to the platform: a device that was set up again or lost its storage gets the version of its last rollout back.</param>
    public async Task<DeviceCommand?> GetTargetAsync(bool runsNoModel, CancellationToken ct)
    {
        using var response = await Client.GetAsync(runsNoModel ? $"/api/agent/target?{TargetQuery.Running}={TargetQuery.NoModel}" : "/api/agent/target", ct);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }

        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(AgentJsonContext.Default.DeviceCommand, ct);
    }

    /// <summary>
    /// Downloads a package (absolute presigned URL or an API-relative path) into <paramref name="destination"/> in pieces of
    /// <paramref name="chunkBytes"/>, with HTTP Range requests. Bytes already in the file are kept: after a broken connection the
    /// next call continues where the file ends instead of starting again. A server that ignores Range answers 200 with the whole
    /// file, which then replaces the partial one. Without a known size (<paramref name="expectedSize"/> 0) one plain request
    /// fetches the file.
    /// </summary>
    public async Task DownloadToFileAsync(string url, string destination, long expectedSize, long chunkBytes, IProgress<long>? progress, CancellationToken ct)
    {
        var absolute = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : new Uri(BaseUrl + "/" + url.TrimStart('/'));
        // The platform's own download endpoint needs the device identity; a presigned object-storage URL is fetched anonymously.
        // The platform may name itself differently than this device reaches it (inside its own network, or behind a proxy):
        // its own endpoint is then fetched at the address this device uses for everything else.
        var platform = absolute.Host.Equals(new Uri(BaseUrl).Host, StringComparison.OrdinalIgnoreCase)
                       || absolute.AbsolutePath.StartsWith("/api/agent/", StringComparison.OrdinalIgnoreCase);
        if (platform && Uri.Compare(absolute, new Uri(BaseUrl), UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) != 0)
        {
            absolute = new Uri(BaseUrl + absolute.PathAndQuery);
        }

        var client = platform ? Client : Anonymous;
        await using var output = new FileStream(destination, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var offset = output.Length;
        if (expectedSize <= 0 || offset > expectedSize)
        {
            output.SetLength(0);
            offset = 0;
        }

        output.Position = offset;
        progress?.Report(offset);
        while (expectedSize <= 0 || offset < expectedSize)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, absolute);
            if (expectedSize > 0)
            {
                var last = chunkBytes > 0 ? Math.Min(expectedSize, offset + chunkBytes) - 1 : expectedSize - 1;
                request.Headers.Range = new RangeHeaderValue(offset, last);
            }

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                // The file on the server is shorter than the bytes kept here: they cannot belong to it.
                output.SetLength(0);
                throw new IOException($"The server cannot send bytes from {offset} on; the partial download was discarded.");
            }

            await EnsureSuccessAsync(response, ct);
            if (response.StatusCode != HttpStatusCode.PartialContent)
            {
                // The whole file: no size was known, or the server ignores Range.
                output.SetLength(0);
                output.Position = 0;
                await CopyAsync(response, output, 0, progress, ct);
                return;
            }

            var range = response.Content.Headers.ContentRange;
            if (range?.From != offset)
            {
                throw new IOException($"Asked for bytes from {offset} on, the server sent '{range}'.");
            }

            if (range.Length is { } total && total != expectedSize)
            {
                output.SetLength(0);
                throw new IOException($"The package on the server has {total} bytes, the command announced {expectedSize}; the partial download was discarded.");
            }

            var start = offset;
            offset = await CopyAsync(response, output, offset, progress, ct);
            await output.FlushAsync(ct);
            if (offset == start)
            {
                throw new IOException($"The server sent no bytes from {offset} on.");
            }
        }
    }

    /// <summary>Appends the response body at <paramref name="offset"/>. What arrived before a broken connection stays in the file.</summary>
    private static async Task<long> CopyAsync(HttpResponseMessage response, FileStream output, long offset, IProgress<long>? progress, CancellationToken ct)
    {
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            offset += read;
            progress?.Report(offset);
        }

        return offset;
    }

    private HttpClient Client
    {
        get
        {
            lock (_lock)
            {
                return _client ??= CreateClient(withClientCertificate: true);
            }
        }
    }

    private HttpClient? _anonymous;

    private HttpClient Anonymous
    {
        get
        {
            lock (_lock)
            {
                return _anonymous ??= CreateClient(withClientCertificate: false, absoluteOnly: true);
            }
        }
    }

    private HttpClient CreateClient(bool withClientCertificate, bool absoluteOnly = false)
    {
        if (_testHandler is not null)
        {
            var test = new HttpClient(_testHandler, disposeHandler: false);
            if (!absoluteOnly && !string.IsNullOrEmpty(_baseUrl))
            {
                test.BaseAddress = new Uri(_baseUrl + "/");
            }

            return test;
        }

        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AutomaticDecompression = DecompressionMethods.All };
        HttpMessageHandler pipeline = handler;
        if (withClientCertificate && _store.HasIdentity)
        {
            handler.SslOptions.ClientCertificates = [_store.LoadClientCertificate()];
            var (certificate, key) = _store.LoadSigningIdentity();
            pipeline = new RequestSigningHandler(certificate, key, handler);
        }

        ConfigureServerTrust(handler);
        var client = new HttpClient(pipeline, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(_options.DownloadTimeoutSeconds) };
        if (!absoluteOnly && !string.IsNullOrEmpty(_baseUrl))
        {
            client.BaseAddress = new Uri(_baseUrl + "/");
        }

        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("edgeai-agent", AgentState.AgentVersion));
        return client;
    }

    private void ConfigureServerTrust(SocketsHttpHandler handler)
    {
        if (_options.DangerousAcceptAnyServerCertificate)
        {
            _logger.LogWarning("TLS server certificate validation is DISABLED (Agent:DangerousAcceptAnyServerCertificate). Development only.");
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            return;
        }

        var cas = ServerTrust.LoadPrivateCas(_options, _store);
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, chain, errors) => ServerTrust.IsTrusted(certificate, chain, errors, cas);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(ct);
        throw new PlatformApiException(response.StatusCode, body.Length > 512 ? body[..512] : body);
    }

    public void Dispose()
    {
        _client?.Dispose();
        _anonymous?.Dispose();
    }
}

public sealed class PlatformApiException(HttpStatusCode status, string body) : Exception($"Platform API returned {(int)status} {status}: {body}")
{
    public HttpStatusCode Status { get; } = status;
    public string Body { get; } = body;
    public bool IsTransient => (int)Status >= 500 || Status == HttpStatusCode.TooManyRequests || Status == HttpStatusCode.RequestTimeout;
}
