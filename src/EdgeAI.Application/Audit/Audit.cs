using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Audit;

/// <summary>
/// One audit event. Actor, IP, user-agent and request id are filled in by the writer from <see cref="ICurrentActor"/>.
/// <see cref="ActorUserId"/> names the acting user when no token exists yet (login, refresh), so the row is attributed correctly.
/// </summary>
public sealed record AuditEntry(string Action, string? EntityType, Guid? EntityId, AuditOutcome Outcome, object? Details)
{
    public Guid? ActorUserId { get; init; }
}

/// <summary>Persists audit entries independently of the caller's unit of work, so denied/failed outcomes are kept even when the main transaction rolls back.</summary>
public interface IAuditWriter
{
    Task WriteAsync(AuditEntry entry, CancellationToken ct);
}

public sealed record AuditLogDto(long Id, DateTimeOffset OccurredAt, ActorType ActorType, Guid? UserId, string? Username, Guid? DeviceId, string Action, string? EntityType, Guid? EntityId, AuditOutcome Outcome, string? IpAddress, string? RequestId, string? Details);

public sealed record AuditListQuery : PagingQuery
{
    public Guid? UserId { get; init; }
    public Guid? DeviceId { get; init; }
    public string? Action { get; init; }
    public string? EntityType { get; init; }
    public Guid? EntityId { get; init; }
    public AuditOutcome? Outcome { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
}

public interface IAuditQueryService
{
    Task<PagedResult<AuditLogDto>> ListAsync(AuditListQuery query, CancellationToken ct);
    Task<AuditLogDto> GetAsync(long id, CancellationToken ct);
}

public sealed class AuditQueryService(IEdgeAiDbContext db) : IAuditQueryService
{
    public async Task<PagedResult<AuditLogDto>> ListAsync(AuditListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = db.AuditLogs.AsNoTracking();
        if (query.UserId is { } uid) q = q.Where(a => a.UserId == uid);
        if (query.DeviceId is { } did) q = q.Where(a => a.DeviceId == did);
        if (!string.IsNullOrWhiteSpace(query.Action)) q = q.Where(a => a.Action.StartsWith(query.Action));
        if (!string.IsNullOrWhiteSpace(query.EntityType)) q = q.Where(a => a.EntityType == query.EntityType);
        if (query.EntityId is { } eid) q = q.Where(a => a.EntityId == eid);
        if (query.Outcome is { } outcome) q = q.Where(a => a.Outcome == outcome);
        if (query.From is { } from) q = q.Where(a => a.OccurredAt >= from);
        if (query.To is { } to) q = q.Where(a => a.OccurredAt < to);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search;
            q = q.Where(a => a.Action.Contains(s) || (a.EntityType != null && a.EntityType.Contains(s)) || (a.User != null && a.User.Username.Contains(s)));
        }

        return await q.OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.Id).Select(Projection).ToPagedResultAsync(query, ct);
    }

    public async Task<AuditLogDto> GetAsync(long id, CancellationToken ct) =>
        await db.AuditLogs.AsNoTracking().Where(a => a.Id == id).Select(Projection).SingleOrDefaultAsync(ct)
        ?? throw new NotFoundException("AuditLog", id.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static readonly System.Linq.Expressions.Expression<Func<AuditLog, AuditLogDto>> Projection = a =>
        new AuditLogDto(a.Id, a.OccurredAt, a.ActorType, a.UserId, a.User != null ? a.User.Username : null, a.DeviceId, a.Action, a.EntityType, a.EntityId, a.Outcome, a.IpAddress, a.RequestId, a.Details);
}
