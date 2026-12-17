using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Notifications;

public sealed record NotificationDto(Guid Id, string Type, NotificationSeverity Severity, string Title, string Message, string? EntityType, Guid? EntityId, bool IsRead, DateTimeOffset CreatedAt);
public sealed record NotificationDraft(string Type, NotificationSeverity Severity, string Title, string Message, string? EntityType = null, Guid? EntityId = null, Guid? UserId = null);

public sealed record NotificationListQuery : PagingQuery
{
    public bool UnreadOnly { get; init; }
}

public interface INotificationService
{
    Task<PagedResult<NotificationDto>> ListAsync(NotificationListQuery query, CancellationToken ct);
    Task<int> UnreadCountAsync(CancellationToken ct);
    Task MarkReadAsync(Guid id, CancellationToken ct);
    Task MarkAllReadAsync(CancellationToken ct);
}

/// <summary>Used by workers and services to raise alerts (broadcast when UserId is null).</summary>
public interface INotificationPublisher
{
    Task PublishAsync(NotificationDraft draft, CancellationToken ct);
}

public sealed class NotificationService(IEdgeAiDbContext db, ICurrentActor actor, TimeProvider clock) : INotificationService, INotificationPublisher
{
    public async Task<PagedResult<NotificationDto>> ListAsync(NotificationListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var userId = actor.RequiredUserId;
        var q = db.Notifications.AsNoTracking().Where(n => n.UserId == null || n.UserId == userId);
        if (query.UnreadOnly) q = q.Where(n => !n.IsRead);
        return await q.OrderBy(n => n.IsRead).ThenByDescending(n => n.CreatedAt)
            .Select(n => new NotificationDto(n.Id, n.Type, n.Severity, n.Title, n.Message, n.EntityType, n.EntityId, n.IsRead, n.CreatedAt))
            .ToPagedResultAsync(query, ct);
    }

    public async Task<int> UnreadCountAsync(CancellationToken ct)
    {
        var userId = actor.RequiredUserId;
        return await db.Notifications.CountAsync(n => (n.UserId == null || n.UserId == userId) && !n.IsRead, ct);
    }

    public async Task MarkReadAsync(Guid id, CancellationToken ct)
    {
        var userId = actor.RequiredUserId;
        var n = await db.Notifications.SingleOrDefaultAsync(x => x.Id == id && (x.UserId == null || x.UserId == userId), ct) ?? throw new NotFoundException("Notification", id);
        n.IsRead = true;
        await db.SaveChangesAsync(ct);
    }

    public async Task MarkAllReadAsync(CancellationToken ct)
    {
        var userId = actor.RequiredUserId;
        await db.Notifications.Where(n => (n.UserId == null || n.UserId == userId) && !n.IsRead).ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true), ct);
    }

    public async Task PublishAsync(NotificationDraft draft, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var now = clock.GetUtcNow();
        var notification = new Notification
        {
            Type = draft.Type, Severity = draft.Severity, Title = draft.Title, Message = draft.Message,
            EntityType = draft.EntityType, EntityId = draft.EntityId, UserId = draft.UserId, CreatedAt = now,
            OrganisationId = draft.EntityType switch
            {
                "Device" => await db.Devices.Where(d => d.Id == draft.EntityId).Select(d => d.OrganisationId).SingleOrDefaultAsync(ct),
                "DeploymentCampaign" => await db.DeploymentCampaigns.Where(c => c.Id == draft.EntityId).Select(c => c.OrganisationId).SingleOrDefaultAsync(ct),
                _ => null,
            },
        };
        db.Notifications.Add(notification);

        // Same transaction as the notification: a message is queued exactly when the notification exists.
        var connectors = await db.WebhookConnectors.Where(c => c.IsEnabled && (c.Events.Contains(draft.Type) || c.Events.Contains("*"))).Select(c => c.Id).ToListAsync(ct);
        foreach (var connectorId in connectors)
        {
            db.WebhookDeliveries.Add(new WebhookDelivery
            {
                ConnectorId = connectorId, EventType = draft.Type, NextAttemptAt = now, CreatedAt = now,
                Payload = JsonDefaults.Serialize(new { notification.Id, draft.Type, draft.Severity, draft.Title, draft.Message, draft.EntityType, draft.EntityId, OccurredAt = now }),
            });
        }

        await db.SaveChangesAsync(ct);
    }
}
