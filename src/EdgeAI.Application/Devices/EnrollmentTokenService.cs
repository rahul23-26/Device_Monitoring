using System.Security.Cryptography;
using System.Text;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Security;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Devices;

public interface IEnrollmentTokenService
{
    Task<EnrollmentTokenCreatedDto> CreateAsync(CreateEnrollmentTokenRequest request, CancellationToken ct);
    Task<PagedResult<EnrollmentTokenDto>> ListAsync(EnrollmentTokenListQuery query, CancellationToken ct);
    Task RevokeAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// One-time enrolment tokens. The plain token ("eat_" + 32 random bytes, base64url) is shown once; only its
/// SHA-256 is stored, so a database read never yields a usable token.
/// </summary>
public sealed class EnrollmentTokenService(IEdgeAiDbContext db, IAuditWriter audit, ICurrentActor actor, TimeProvider clock) : IEnrollmentTokenService
{
    public const string Prefix = "eat_";

    public static string Hash(string token) => Sha256Hex.Compute(Encoding.UTF8.GetBytes(token.Trim()));

    public static string Generate() => Prefix + Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public async Task<EnrollmentTokenCreatedDto> CreateAsync(CreateEnrollmentTokenRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var deviceClass = await db.DeviceClasses.AsNoTracking().SingleOrDefaultAsync(c => c.Id == request.DeviceClassId, ct)
            ?? throw new NotFoundException("DeviceClass", request.DeviceClassId);
        DeviceGroup? group = null;
        if (request.DeviceGroupId is { } groupId)
        {
            group = await db.DeviceGroups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == groupId, ct) ?? throw new NotFoundException("DeviceGroup", groupId);
        }

        var now = clock.GetUtcNow();
        var token = Generate();
        var entity = new DeviceEnrollmentToken
        {
            TokenHash = Hash(token),
            DeviceClassId = deviceClass.Id,
            DeviceGroupId = group?.Id,
            OrganisationId = group?.OrganisationId ?? actor.OrganisationId,
            Description = request.Description,
            DeviceCode = string.IsNullOrWhiteSpace(request.DeviceCode) ? null : request.DeviceCode.Trim(),
            ExpiresAt = now.AddHours(request.TtlHours),
            CreatedBy = actor.RequiredUserId,
            CreatedAt = now,
        };
        db.DeviceEnrollmentTokens.Add(entity);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.enrollment_token.create", "DeviceEnrollmentToken", entity.Id, AuditOutcome.Success,
            new { deviceClass.Code, GroupId = group?.Id, entity.DeviceCode, entity.ExpiresAt }), ct);

        var dto = ToDto(entity, deviceClass.Code, group?.Name, now);
        return new EnrollmentTokenCreatedDto(entity.Id, token, entity.ExpiresAt, dto);
    }

    public async Task<PagedResult<EnrollmentTokenDto>> ListAsync(EnrollmentTokenListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var now = clock.GetUtcNow();
        var q = db.DeviceEnrollmentTokens.AsNoTracking().Include(t => t.DeviceClass).Include(t => t.DeviceGroup).AsQueryable();
        q = query.State switch
        {
            EnrollmentTokenState.Active => q.Where(t => t.UsedAt == null && t.RevokedAt == null && t.ExpiresAt > now),
            EnrollmentTokenState.Used => q.Where(t => t.UsedAt != null),
            EnrollmentTokenState.Revoked => q.Where(t => t.RevokedAt != null && t.UsedAt == null),
            EnrollmentTokenState.Expired => q.Where(t => t.UsedAt == null && t.RevokedAt == null && t.ExpiresAt <= now),
            _ => q,
        };
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.Trim().ToUpperInvariant();
            q = q.Where(t => (t.Description != null && t.Description.ToUpper().Contains(s)) || t.DeviceClass.Code.ToUpper().Contains(s));
        }

        var page = await q.OrderByDescending(t => t.CreatedAt).ToPagedResultAsync(query, ct);
        return new PagedResult<EnrollmentTokenDto>(page.Items.Select(t => ToDto(t, t.DeviceClass.Code, t.DeviceGroup?.Name, now)).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task RevokeAsync(Guid id, CancellationToken ct)
    {
        var token = await db.DeviceEnrollmentTokens.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("DeviceEnrollmentToken", id);
        if (token.UsedAt is not null)
        {
            throw new ConflictException("The enrollment token has already been used and cannot be revoked.");
        }

        if (token.RevokedAt is null)
        {
            token.RevokedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }

        await audit.WriteAsync(new AuditEntry("device.enrollment_token.revoke", "DeviceEnrollmentToken", id, AuditOutcome.Success, null), ct);
    }

    internal static EnrollmentTokenDto ToDto(DeviceEnrollmentToken t, string classCode, string? groupName, DateTimeOffset now)
    {
        var state = t.UsedAt is not null ? EnrollmentTokenState.Used
            : t.RevokedAt is not null ? EnrollmentTokenState.Revoked
            : t.ExpiresAt <= now ? EnrollmentTokenState.Expired
            : EnrollmentTokenState.Active;
        return new EnrollmentTokenDto(t.Id, t.DeviceClassId, classCode, t.DeviceGroupId, groupName, t.Description, state, t.ExpiresAt, t.UsedAt, t.UsedByDeviceId, t.RevokedAt, t.CreatedBy, t.CreatedAt);
    }

    private static string Base64UrlEncode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
