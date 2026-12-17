using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Auth;
using EdgeAI.Application.Common;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Constants;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EdgeAI.Application.Connectors;

public sealed record WebhookConnectorDto(Guid Id, string Name, string Url, IReadOnlyList<string> Events, bool IsEnabled, int Pending, int Failed, DateTimeOffset? LastDeliveredAt, DateTimeOffset CreatedAt);

public sealed record SaveWebhookConnectorRequest(string Name, string Url, IReadOnlyList<string> Events, bool IsEnabled = true);

public sealed record WebhookSecretDto(string Secret, string Header);

public sealed record WebhookDeliveryDto(Guid Id, string EventType, DeliveryStatus Status, int Attempts, int? ResponseCode, string? LastError, DateTimeOffset NextAttemptAt, DateTimeOffset CreatedAt, DateTimeOffset? DeliveredAt);

public sealed class SaveWebhookConnectorRequestValidator : AbstractValidator<SaveWebhookConnectorRequest>
{
    public SaveWebhookConnectorRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Url).NotEmpty().MaximumLength(1024)
            .Must(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0)
            .WithMessage("Use an https:// address without a user name in it.");
        RuleFor(x => x.Events).NotEmpty().Must(e => e is null || (e.Count <= 50 && e.All(v => v == "*" || (v.Length <= 64 && v.Contains('.', StringComparison.Ordinal))))).WithMessage("Use event names such as deployment.rolled_back, or * for all.");
    }
}

/// <summary>Sends one signed request. Implemented in Infrastructure, where private network addresses are refused.</summary>
public interface IWebhookSender
{
    Task<int> SendAsync(Uri url, string payload, IReadOnlyDictionary<string, string> headers, CancellationToken ct);
}

public interface IWebhookService
{
    Task<IReadOnlyList<WebhookConnectorDto>> ListAsync(CancellationToken ct);
    Task<WebhookConnectorDto> CreateAsync(SaveWebhookConnectorRequest request, CancellationToken ct);
    Task<WebhookConnectorDto> UpdateAsync(Guid id, SaveWebhookConnectorRequest request, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<WebhookSecretDto> GetSecretAsync(Guid id, CancellationToken ct);
    /// <summary>Queues a test message for the connector.</summary>
    Task TestAsync(Guid id, CancellationToken ct);
    Task<PagedResult<WebhookDeliveryDto>> DeliveriesAsync(Guid id, PagingQuery query, CancellationToken ct);
    /// <summary>Sends what is due. Returns delivered and not delivered.</summary>
    Task<(int Delivered, int Failed)> DeliverDueAsync(CancellationToken ct);
}

public sealed class WebhookService(IEdgeAiDbContext db, IWebhookSender sender, IOptions<AuthOptions> auth, ISystemConfigReader config, ICurrentActor actor, IAuditWriter audit, TimeProvider clock) : IWebhookService
{
    public const string SignatureHeader = "X-EdgeAI-Signature";
    public const string TestEvent = "connector.test";
    private const int BatchSize = 20;
    private static readonly TimeSpan[] Pauses = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(4)];

    public async Task<IReadOnlyList<WebhookConnectorDto>> ListAsync(CancellationToken ct) => await Project(db.WebhookConnectors.AsNoTracking().OrderBy(c => c.Name)).ToListAsync(ct);

    public async Task<WebhookConnectorDto> CreateAsync(SaveWebhookConnectorRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureNameFreeAsync(request.Name, null, ct);
        var now = clock.GetUtcNow();
        var connector = new WebhookConnector { Name = request.Name.Trim(), Url = request.Url.Trim(), Events = [.. request.Events.Distinct()], IsEnabled = request.IsEnabled, CreatedBy = actor.RequiredUserId, CreatedAt = now, UpdatedAt = now };
        db.WebhookConnectors.Add(connector);
        await db.SaveChangesAsync(ct);
        await AuditAsync("connector.create", connector, ct);
        return await GetAsync(connector.Id, ct);
    }

    public async Task<WebhookConnectorDto> UpdateAsync(Guid id, SaveWebhookConnectorRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var connector = await LoadAsync(id, ct);
        await EnsureNameFreeAsync(request.Name, id, ct);
        connector.Name = request.Name.Trim();
        connector.Url = request.Url.Trim();
        connector.Events = [.. request.Events.Distinct()];
        connector.IsEnabled = request.IsEnabled;
        connector.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await AuditAsync("connector.update", connector, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var connector = await LoadAsync(id, ct);
        db.WebhookConnectors.Remove(connector);
        await db.SaveChangesAsync(ct);
        await AuditAsync("connector.delete", connector, ct);
    }

    public async Task<WebhookSecretDto> GetSecretAsync(Guid id, CancellationToken ct)
    {
        var connector = await LoadAsync(id, ct);
        await AuditAsync("connector.show_secret", connector, ct);
        return new WebhookSecretDto(Convert.ToHexStringLower(Secret(id)), SignatureHeader);
    }

    public async Task TestAsync(Guid id, CancellationToken ct)
    {
        await LoadAsync(id, ct);
        var now = clock.GetUtcNow();
        db.WebhookDeliveries.Add(new WebhookDelivery { ConnectorId = id, EventType = TestEvent, Payload = JsonDefaults.Serialize(new { Type = TestEvent, Title = "Test message", OccurredAt = now }), NextAttemptAt = now, CreatedAt = now });
        await db.SaveChangesAsync(ct);
    }

    public async Task<PagedResult<WebhookDeliveryDto>> DeliveriesAsync(Guid id, PagingQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        await LoadAsync(id, ct);
        return await db.WebhookDeliveries.AsNoTracking().Where(d => d.ConnectorId == id).OrderByDescending(d => d.CreatedAt)
            .Select(d => new WebhookDeliveryDto(d.Id, d.EventType, d.Status, d.Attempts, d.ResponseCode, d.LastError, d.NextAttemptAt, d.CreatedAt, d.DeliveredAt)).ToPagedResultAsync(query, ct);
    }

    public async Task<(int Delivered, int Failed)> DeliverDueAsync(CancellationToken ct)
    {
        if (!await config.GetBoolAsync(SystemConfigKeys.FeatureWebhooks, true, ct))
        {
            return (0, 0);
        }

        var now = clock.GetUtcNow();
        var due = await db.WebhookDeliveries.Include(d => d.Connector).Where(d => d.Status == DeliveryStatus.Pending && d.NextAttemptAt <= now && d.Connector.IsEnabled)
            .OrderBy(d => d.NextAttemptAt).Take(BatchSize).ToListAsync(ct);
        var (delivered, failed) = (0, 0);
        foreach (var delivery in due)
        {
            delivery.Attempts++;
            try
            {
                var timestamp = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                var signature = HMACSHA256.HashData(Secret(delivery.ConnectorId), Encoding.UTF8.GetBytes($"{timestamp}.{delivery.Payload}"));
                delivery.ResponseCode = await sender.SendAsync(new Uri(delivery.Connector.Url), delivery.Payload, new Dictionary<string, string>
                {
                    ["X-EdgeAI-Event"] = delivery.EventType,
                    ["X-EdgeAI-Delivery"] = delivery.Id.ToString(),
                    [SignatureHeader] = $"t={timestamp},v1={Convert.ToHexStringLower(signature)}",
                }, ct);
                delivery.LastError = delivery.ResponseCode is >= 200 and < 300 ? null : $"The receiver answered {delivery.ResponseCode}.";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException && !ct.IsCancellationRequested)
            {
                delivery.ResponseCode = null;
                delivery.LastError = ex is TaskCanceledException ? "No answer in time." : ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            }

            if (delivery.LastError is null)
            {
                delivery.Status = DeliveryStatus.Delivered;
                delivery.DeliveredAt = clock.GetUtcNow();
                delivered++;
            }
            else
            {
                failed++;
                if (delivery.Attempts > Pauses.Length)
                {
                    delivery.Status = DeliveryStatus.Failed;
                }
                else
                {
                    delivery.NextAttemptAt = now + Pauses[delivery.Attempts - 1];
                }
            }

            await db.SaveChangesAsync(ct);
        }

        return (delivered, failed);
    }

    /// <summary>Different for every connector and derived, so no connector secret is kept in the database or its backups.</summary>
    private byte[] Secret(Guid connectorId) => HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(auth.Value.SigningKey!), 32, info: Encoding.UTF8.GetBytes("webhook:" + connectorId));

    private async Task EnsureNameFreeAsync(string name, Guid? except, CancellationToken ct)
    {
        var wanted = name.Trim();
        if (await db.WebhookConnectors.AnyAsync(c => c.Name == wanted && c.Id != except, ct))
        {
            throw new ConflictException($"A connector named '{wanted}' already exists.");
        }
    }

    private Task AuditAsync(string action, WebhookConnector c, CancellationToken ct) => audit.WriteAsync(new AuditEntry(action, "WebhookConnector", c.Id, AuditOutcome.Success, new { c.Name, Host = new Uri(c.Url).Host, c.Events, c.IsEnabled }), ct);

    private async Task<WebhookConnector> LoadAsync(Guid id, CancellationToken ct) => await db.WebhookConnectors.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("WebhookConnector", id);

    private async Task<WebhookConnectorDto> GetAsync(Guid id, CancellationToken ct) => await Project(db.WebhookConnectors.AsNoTracking().Where(c => c.Id == id)).SingleAsync(ct);

    private IQueryable<WebhookConnectorDto> Project(IQueryable<WebhookConnector> q) => q.Select(c => new WebhookConnectorDto(c.Id, c.Name, c.Url, c.Events.ToList(), c.IsEnabled,
        db.WebhookDeliveries.Count(d => d.ConnectorId == c.Id && d.Status == DeliveryStatus.Pending), db.WebhookDeliveries.Count(d => d.ConnectorId == c.Id && d.Status == DeliveryStatus.Failed),
        db.WebhookDeliveries.Where(d => d.ConnectorId == c.Id).Max(d => d.DeliveredAt), c.CreatedAt));
}
