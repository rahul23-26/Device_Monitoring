using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EdgeAI.Application.Devices;

/// <summary>Endpoints handed to agents at enrolment (section "Agent"). ApiBaseUrl defaults to the URL the request arrived on.</summary>
public sealed class AgentEndpointOptions
{
    public const string SectionName = "Agent";

    public string? ApiBaseUrl { get; set; }
    public string MqttHost { get; set; } = "localhost";
    public int MqttPort { get; set; } = 8883;
    public bool MqttTls { get; set; } = true;
}

public interface IEnrollmentService
{
    /// <summary>Anonymous registration with a one-time token and a CSR. Returns the issued certificate and the agent's bootstrap data.</summary>
    Task<RegisterDeviceResponse> RegisterAsync(RegisterDeviceRequest request, Uri requestBaseUrl, CancellationToken ct);
}

public sealed class EnrollmentService(
    IEdgeAiDbContext db,
    ICertificateAuthority ca,
    ITrustedSigningKeys trustedKeys,
    ISystemConfigReader config,
    IOptions<AgentEndpointOptions> endpoints,
    IAuditWriter audit,
    Registry.ICapabilityService capabilities,
    TimeProvider clock) : IEnrollmentService
{
    public async Task<RegisterDeviceResponse> RegisterAsync(RegisterDeviceRequest request, Uri requestBaseUrl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(requestBaseUrl);
        var now = clock.GetUtcNow();
        var hash = EnrollmentTokenService.Hash(request.EnrollmentToken);
        var token = await db.DeviceEnrollmentTokens.Include(t => t.DeviceClass).SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (token is null || !token.IsUsable(now))
        {
            await audit.WriteAsync(new AuditEntry("device.register", "Device", null, AuditOutcome.Denied, new { request.DeviceCode, Reason = token is null ? "unknown_token" : "token_not_usable" }), ct);
            throw new UnauthorizedException("Enrollment token is invalid, expired or already used.");
        }

        if (!token.DeviceClass.Code.Equals(request.DeviceClassCode, StringComparison.OrdinalIgnoreCase))
        {
            await audit.WriteAsync(new AuditEntry("device.register", "Device", null, AuditOutcome.Denied, new { request.DeviceCode, Reason = "class_mismatch", Expected = token.DeviceClass.Code, Actual = request.DeviceClassCode }), ct);
            throw new ForbiddenException($"Enrollment token is bound to device class {token.DeviceClass.Code}.");
        }

        if (token.DeviceCode is { } reserved && !reserved.Equals(request.DeviceCode, StringComparison.OrdinalIgnoreCase))
        {
            await audit.WriteAsync(new AuditEntry("device.register", "Device", null, AuditOutcome.Denied, new { request.DeviceCode, Reason = "code_mismatch", Expected = reserved }), ct);
            throw new ForbiddenException($"This registration key is for device {reserved}.");
        }

        // A decommissioned device that registers again comes back with its history.
        var device = await db.Devices.WithDecommissioned().Include(d => d.Certificates).SingleOrDefaultAsync(d => d.DeviceCode == request.DeviceCode, ct);
        if (device is not null)
        {
            if (DeviceMapping.ActiveCertificate(device.Certificates, now) is not null)
            {
                await audit.WriteAsync(new AuditEntry("device.register", "Device", device.Id, AuditOutcome.Denied, new { request.DeviceCode, Reason = "already_registered" }), ct);
                throw new ConflictException("A device with this code already holds an active certificate. Revoke it before re-enrolling.");
            }

            if (device.DeviceClassId != token.DeviceClassId && device.Status != DeviceStatus.Decommissioned)
            {
                throw new ConflictException("The device code is registered under a different device class.");
            }
        }

        var ttlDays = await config.GetIntAsync(SystemConfigKeys.CertificatesDeviceTtlDays, 90, ct);
        var issued = await ca.IssueFromCsrAsync(request.CsrPem, request.DeviceCode, TimeSpan.FromDays(ttlDays), ct);

        var hardwareJson = JsonDefaults.Serialize(request.Hardware);
        if (device is null)
        {
            device = new Device
            {
                DeviceCode = request.DeviceCode,
                Name = request.Name,
                DeviceClassId = token.DeviceClassId,
                OrganisationId = token.OrganisationId,
                Health = DeviceHealth.Unknown,
                Configuration = DeviceMapping.SerializeConfiguration(AgentConfiguration.Default),
                RegisteredAt = now,
            };
        }

        // Holds a certificate now, but is Online only after its first heartbeat (PresenceService).
        var previousStatus = device.Status;
        device.Status = DeviceStatus.Provisioning;
        device.DecommissionedAt = null;
        device.DeviceClassId = token.DeviceClassId;
        device.Name = request.Name;
        device.AgentVersion = request.AgentVersion;
        device.OsVersion = request.OsVersion;
        device.Hostname = string.IsNullOrWhiteSpace(request.Hostname) ? device.Hostname : request.Hostname.Trim();
        device.HardwareInfo = hardwareJson;
        device.UpdatedAt = now;

        var certificate = new DeviceCertificate
        {
            SerialNumber = issued.SerialNumber,
            ThumbprintSha256 = issued.ThumbprintSha256,
            Subject = issued.Subject,
            NotBefore = issued.NotBefore,
            NotAfter = issued.NotAfter,
            Status = CertificateStatus.Active,
            IssuedAt = now,
        };
        DeviceGroupMapping? mapping = null;
        if (token.DeviceGroupId is { } groupId && !await db.DeviceGroupMappings.AnyAsync(m => m.DeviceId == device.Id && m.GroupId == groupId, ct))
        {
            mapping = new DeviceGroupMapping { GroupId = groupId, AddedAt = now };
        }

        var newDevice = device;
        // The retrying execution strategy re-runs the whole unit on transient failures; entity instances are reused so a retry never duplicates rows.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            // Claim the token atomically so two concurrent registrations with the same token cannot both succeed.
            var claimed = await db.DeviceEnrollmentTokens
                .Where(t => t.Id == token.Id && t.UsedAt == null && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct);
            if (claimed == 0)
            {
                throw new UnauthorizedException("Enrollment token is invalid, expired or already used.");
            }

            if (db.Devices.Local.All(d => d.Id != newDevice.Id))
            {
                db.Devices.Add(newDevice);
            }

            if (!newDevice.Certificates.Contains(certificate))
            {
                newDevice.Certificates.Add(certificate);
            }

            if (mapping is not null && !newDevice.GroupMappings.Contains(mapping))
            {
                newDevice.GroupMappings.Add(mapping);
            }

            token.UsedAt = now;
            token.UsedByDeviceId = newDevice.Id;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });

        await audit.WriteAsync(new AuditEntry("device.register", "Device", device.Id, AuditOutcome.Success,
            new { request.DeviceCode, token.DeviceClass.Code, TokenId = token.Id, CertificateSerial = issued.SerialNumber, issued.NotAfter, From = previousStatus, To = DeviceStatus.Provisioning }), ct);

        // What the device says about its own hardware is its first set of discovered capabilities.
        await capabilities.RecordDiscoveredAsync(device.Id, Registry.AgentFacts.FromHardware(request.Hardware, request.OsVersion), ct);

        var keys = await trustedKeys.ListAsync(ct);
        var ep = endpoints.Value;
        var apiBase = string.IsNullOrWhiteSpace(ep.ApiBaseUrl) ? requestBaseUrl.GetLeftPart(UriPartial.Authority) : ep.ApiBaseUrl.TrimEnd('/');
        return new RegisterDeviceResponse(
            device.Id,
            device.DeviceCode,
            issued.CertificatePem,
            issued.CaChainPem,
            issued.NotAfter,
            new AgentEndpoints(apiBase, ep.MqttHost, ep.MqttPort, ep.MqttTls),
            keys.Select(k => new TrustedKey(k.KeyId, k.PublicKeyPem)).ToList(),
            DeviceMapping.ParseConfiguration(device.Configuration),
            now);
    }
}
