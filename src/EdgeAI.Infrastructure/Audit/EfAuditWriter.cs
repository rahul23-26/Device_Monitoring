using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EdgeAI.Infrastructure.Audit;

/// <summary>Writes each audit row through its own short-lived context so it is committed regardless of the caller's transaction.</summary>
public sealed class EfAuditWriter(IDbContextFactory<EdgeAiDbContext> factory, ICurrentActor actor, TimeProvider clock, ILogger<EfAuditWriter> logger) : IAuditWriter
{
    public async Task WriteAsync(AuditEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            db.AuditLogs.Add(new AuditLog
            {
                OccurredAt = clock.GetUtcNow(),
                ActorType = entry.ActorUserId is not null ? Domain.Enums.ActorType.User : actor.ActorType,
                UserId = entry.ActorUserId ?? actor.UserId,
                DeviceId = actor.DeviceId,
                Action = entry.Action,
                EntityType = entry.EntityType,
                EntityId = entry.EntityId,
                Outcome = entry.Outcome,
                IpAddress = actor.IpAddress,
                UserAgent = Truncate(actor.UserAgent, 512),
                RequestId = actor.RequestId,
                Details = entry.Details is null ? null : JsonDefaults.Serialize(entry.Details),
            });
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Auditing must never break the business operation, but a lost audit row is itself an incident worth logging loudly.
            logger.LogError(ex, "Failed to persist audit entry {Action} for {EntityType}/{EntityId}", entry.Action, entry.EntityType, entry.EntityId);
        }
    }

    private static string? Truncate(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
