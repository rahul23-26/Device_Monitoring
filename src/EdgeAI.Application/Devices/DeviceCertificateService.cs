using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Devices;

/// <summary>What the authentication handler learns about a presented certificate.</summary>
public sealed record DeviceCertificateIdentity(Guid DeviceId, string DeviceCode, Guid CertificateId, CertificateStatus Status, DateTimeOffset NotAfter, DeviceStatus DeviceStatus);

public sealed record RenewedCertificateDto(Guid DeviceId, string CertificatePem, string CaChainPem, DateTimeOffset CertificateExpiresAt, DeviceCertificateDto Certificate);

public interface IDeviceCertificateService
{
    /// <summary>Looks up a presented client certificate by SHA-256 thumbprint. Null when unknown.</summary>
    Task<DeviceCertificateIdentity?> FindByThumbprintAsync(string thumbprintSha256, CancellationToken ct);

    Task<IReadOnlyList<DeviceCertificateDto>> ListAsync(Guid deviceId, CancellationToken ct);

    /// <summary>Operator action: revokes every active certificate of the device; it must re-enrol with a new token.</summary>
    Task<IReadOnlyList<DeviceCertificateDto>> RevokeActiveAsync(Guid deviceId, string reason, CancellationToken ct);

    /// <summary>Agent action over mTLS: a new certificate from a fresh CSR. The previous one stays valid until it expires.</summary>
    Task<RenewedCertificateDto> RenewAsync(Guid deviceId, string csrPem, CancellationToken ct);
}

public sealed class DeviceCertificateService(IEdgeAiDbContext db, ICertificateAuthority ca, ISystemConfigReader config, ICurrentActor actor, IAuditWriter audit, TimeProvider clock) : IDeviceCertificateService
{
    public async Task<DeviceCertificateIdentity?> FindByThumbprintAsync(string thumbprintSha256, CancellationToken ct)
    {
        var normalized = thumbprintSha256.ToLowerInvariant();
        return await db.DeviceCertificates.AsNoTracking()
            .Where(c => c.ThumbprintSha256 == normalized)
            .Select(c => new DeviceCertificateIdentity(c.DeviceId, c.Device.DeviceCode, c.Id, c.Status, c.NotAfter, c.Device.Status))
            .SingleOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<DeviceCertificateDto>> ListAsync(Guid deviceId, CancellationToken ct)
    {
        await EnsureDeviceAsync(deviceId, ct);
        return await db.DeviceCertificates.AsNoTracking().Where(c => c.DeviceId == deviceId).OrderByDescending(c => c.IssuedAt)
            .Select(c => new DeviceCertificateDto(c.Id, c.SerialNumber, c.ThumbprintSha256, c.Subject, c.NotBefore, c.NotAfter, c.Status, c.IssuedAt, c.RevokedAt, c.RevocationReason))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<DeviceCertificateDto>> RevokeActiveAsync(Guid deviceId, string reason, CancellationToken ct)
    {
        await EnsureDeviceAsync(deviceId, ct);
        var now = clock.GetUtcNow();
        var active = await db.DeviceCertificates.Where(c => c.DeviceId == deviceId && c.Status == CertificateStatus.Active).ToListAsync(ct);
        foreach (var cert in active)
        {
            cert.Status = CertificateStatus.Revoked;
            cert.RevokedAt = now;
            cert.RevocationReason = reason;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.certificate.revoke", "Device", deviceId, AuditOutcome.Success, new { Count = active.Count, Serials = active.Select(c => c.SerialNumber).ToList(), reason }), ct);
        return active.Select(DeviceMapping.ToDto).ToList();
    }

    public async Task<RenewedCertificateDto> RenewAsync(Guid deviceId, string csrPem, CancellationToken ct)
    {
        if (actor.DeviceId != deviceId)
        {
            await audit.WriteAsync(new AuditEntry("device.certificate.renew", "Device", deviceId, AuditOutcome.Denied, new { Reason = "identity_mismatch", Caller = actor.DeviceId }), ct);
            throw new ForbiddenException("A device may only renew its own certificate.");
        }

        var device = await db.Devices.SingleOrDefaultAsync(d => d.Id == deviceId, ct) ?? throw new NotFoundException("Device", deviceId);
        var ttlDays = await config.GetIntAsync(SystemConfigKeys.CertificatesDeviceTtlDays, 90, ct);
        var issued = await ca.IssueFromCsrAsync(csrPem, device.DeviceCode, TimeSpan.FromDays(ttlDays), ct);
        var now = clock.GetUtcNow();
        var cert = new DeviceCertificate
        {
            DeviceId = device.Id,
            SerialNumber = issued.SerialNumber,
            ThumbprintSha256 = issued.ThumbprintSha256,
            Subject = issued.Subject,
            NotBefore = issued.NotBefore,
            NotAfter = issued.NotAfter,
            Status = CertificateStatus.Active,
            IssuedAt = now,
        };
        db.DeviceCertificates.Add(cert);
        device.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.certificate.renew", "Device", deviceId, AuditOutcome.Success, new { issued.SerialNumber, issued.NotAfter }), ct);
        return new RenewedCertificateDto(device.Id, issued.CertificatePem, issued.CaChainPem, issued.NotAfter, DeviceMapping.ToDto(cert));
    }

    private async Task EnsureDeviceAsync(Guid deviceId, CancellationToken ct)
    {
        if (!await db.Devices.AnyAsync(d => d.Id == deviceId, ct))
        {
            throw new NotFoundException("Device", deviceId);
        }
    }
}
