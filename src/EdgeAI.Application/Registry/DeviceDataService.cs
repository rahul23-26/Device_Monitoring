using System.Globalization;
using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.Notifications;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EdgeAI.Application.Registry;

// ---------------------------------------------------------------------------------------------- writing

/// <summary>Where a running adapter puts what it reads and what goes wrong. Called by whoever hosts the adapter.</summary>
public interface IAdapterIngest
{
    Task<string?> KeepPayloadAsync(SourceContext context, ReadOnlyMemory<byte> payload, string? format, CancellationToken ct);
    Task StoreReadingsAsync(IReadOnlyList<TelemetryEnvelope> envelopes, CancellationToken ct);
    Task StoreErrorAsync(NormalizedError error, string? adapterKey, CancellationToken ct);
    Task UpdateConnectionAsync(Guid deviceId, string adapterKey, Guid? gatewayId, AdapterHealth health, CancellationToken ct);
}

public sealed class AdapterIngest(IEdgeAiDbContext db, IObjectStorage storage, INotificationPublisher notifications, TimeProvider clock, ILogger<AdapterIngest> logger) : IAdapterIngest
{
    public async Task<string?> KeepPayloadAsync(SourceContext context, ReadOnlyMemory<byte> payload, string? format, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (payload.IsEmpty || context.DeviceId is not { } device)
        {
            return null;
        }

        var keep = await db.DeviceAdapterConfigurations.IgnoreQueryFilters().Where(c => c.DeviceId == device).Select(c => (bool?)c.KeepOriginalPayload).SingleOrDefaultAsync(ct);
        if (keep != true)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var extension = string.Equals(format, "json", StringComparison.OrdinalIgnoreCase) ? "json" : "bin";
        var key = string.Create(CultureInfo.InvariantCulture, $"payloads/{device}/{now:yyyyMMdd}/{Guid.CreateVersion7()}.{extension}");
        using var content = new MemoryStream(payload.ToArray(), writable: false);
        await storage.PutAsync(key, content, extension == "json" ? "application/json" : "application/octet-stream", ct);
        return key;
    }

    public async Task StoreReadingsAsync(IReadOnlyList<TelemetryEnvelope> envelopes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelopes);
        if (envelopes.Count == 0)
        {
            return;
        }

        var now = clock.GetUtcNow();
        db.DeviceReadings.AddRange(envelopes.Select(e => ReadingStore.ToRow(e, now)));
        await db.SaveChangesAsync(ct);
        foreach (var device in envelopes.Where(e => e.Quality != ReadingQuality.Bad).Select(e => e.SourceDeviceId).Distinct())
        {
            await db.Devices.IgnoreQueryFilters().Where(d => d.Id == device).ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenAt, now), ct);
        }
    }

    public async Task StoreErrorAsync(NormalizedError error, string? adapterKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(error);
        var open = nameof(ResolutionStatus.Open);
        var first = false;
        if (adapterKey is not null)
        {
            var existing = await db.AdapterErrors.IgnoreQueryFilters().FirstOrDefaultAsync(e => e.DeviceId == error.DeviceId && e.Component == error.Component && e.ErrorCode == error.ErrorCode && e.Resolution == open, ct);
            if (existing is null)
            {
                var row = Fill(new AdapterError { AdapterKey = adapterKey, Component = error.Component, Category = error.Category.ToString(), Severity = error.Severity.ToString(), ErrorCode = error.ErrorCode, OriginalError = "", Message = "", CorrelationId = error.CorrelationId }, error);
                db.AdapterErrors.Add(row);
                first = true;
            }
            else
            {
                Repeat(existing, error);
            }
        }
        else
        {
            var existing = await db.DeviceErrors.IgnoreQueryFilters().FirstOrDefaultAsync(e => e.DeviceId == error.DeviceId && e.Component == error.Component && e.ErrorCode == error.ErrorCode && e.ModelId == error.ModelId && e.Resolution == open, ct);
            if (existing is null)
            {
                db.DeviceErrors.Add(Fill(new DeviceError { Component = error.Component, Category = error.Category.ToString(), Severity = error.Severity.ToString(), ErrorCode = error.ErrorCode, OriginalError = "", Message = "", CorrelationId = error.CorrelationId }, error));
                first = true;
            }
            else
            {
                Repeat(existing, error);
            }
        }

        await db.SaveChangesAsync(ct);
        if (first && error.Severity >= ErrorSeverity.Error)
        {
            // One alert when an error starts; its repetitions are counted on the error, not sent again.
            var name = error.DeviceId is { } id ? await db.Devices.IgnoreQueryFilters().Where(d => d.Id == id).Select(d => d.Name).SingleOrDefaultAsync(ct) : null;
            try
            {
                await notifications.PublishAsync(new NotificationDraft(adapterKey is null ? "device.error" : "adapter.error",
                    error.Severity == ErrorSeverity.Critical ? NotificationSeverity.Critical : NotificationSeverity.Warning,
                    name is null ? $"{error.Category} error" : $"{error.Category} error on {name}", error.Message, error.DeviceId is null ? null : "Device", error.DeviceId), ct);
            }
            catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException)
            {
                logger.LogWarning(ex, "The alert for error {Code} could not be published", error.ErrorCode);
            }
        }
    }

    public async Task UpdateConnectionAsync(Guid deviceId, string adapterKey, Guid? gatewayId, AdapterHealth health, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(health);
        var now = clock.GetUtcNow();
        var device = await db.Devices.IgnoreQueryFilters().SingleOrDefaultAsync(d => d.Id == deviceId, ct);
        if (device is null)
        {
            return;
        }

        var row = await db.DeviceConnections.IgnoreQueryFilters().SingleOrDefaultAsync(c => c.DeviceId == deviceId, ct);
        if (row is null)
        {
            row = new DeviceConnection { DeviceId = deviceId, AdapterKey = adapterKey, State = health.State.ToString() };
            db.DeviceConnections.Add(row);
        }

        row.AdapterKey = adapterKey;
        row.GatewayDeviceId = gatewayId;
        row.State = health.State.ToString();
        row.ConnectedSince = health.ConnectedSince;
        row.LastReadingAt = health.LastReadingAt;
        row.LastErrorAt = health.LastErrorAt;
        row.LastErrorCode = health.LastErrorCode is { Length: > 96 } code ? code[..96] : health.LastErrorCode;
        row.Reconnects = health.Reconnects;
        row.ReadErrors = health.ReadErrors;
        row.Timeouts = health.Timeouts;
        row.SamplingGaps = health.SamplingGaps;
        row.ReadingsPublished = health.ReadingsPublished;
        row.BadReadings = health.BadReadings;
        row.UpdatedAt = now;

        // What can be said about a device that is only read from outside: it answers and delivers, it answers badly, or it does not answer.
        // A device that does not answer is offline with unknown health; nothing is known about its inside.
        var connected = health.State == ConnectionState.Connected;
        var newHealth = health.State switch
        {
            ConnectionState.Connected => health.ConsecutiveFailures > 0 ? DeviceHealth.Degraded : DeviceHealth.Healthy,
            ConnectionState.Faulted => DeviceHealth.Unhealthy,
            _ => DeviceHealth.Unknown,
        };
        var newStatus = device.Status == DeviceStatus.Maintenance ? DeviceStatus.Maintenance : connected ? DeviceStatus.Online : DeviceStatus.Offline;
        if (device.Health != newHealth || device.Status != newStatus)
        {
            device.Health = newHealth;
            device.Status = newStatus;
            device.UpdatedAt = now;
            db.DeviceHealthHistory.Add(new DeviceHealthRecord
            {
                DeviceId = deviceId,
                RecordedAt = now,
                Health = newHealth.ToString(),
                Metrics = JsonDefaults.Serialize(new { state = row.State, row.Reconnects, row.ReadErrors, row.Timeouts, row.SamplingGaps, row.ReadingsPublished, row.BadReadings }),
                Detail = connected ? null : health.LastErrorCode,
            });
        }

        await db.SaveChangesAsync(ct);
    }

    private static T Fill<T>(T row, NormalizedError error) where T : PlatformError
    {
        row.Id = error.ErrorId;
        row.ProjectId = error.ProjectId;
        row.DeviceId = error.DeviceId;
        row.GatewayId = error.GatewayId;
        row.ModelId = error.ModelId;
        row.DeploymentId = error.DeploymentId;
        row.OriginalError = Cut(error.OriginalError, 4000);
        row.Message = Cut(error.Message, 512);
        row.OccurredAt = error.Timestamp;
        row.LastOccurredAt = error.Timestamp;
        row.Resolution = nameof(ResolutionStatus.Open);
        return row;
    }

    private static void Repeat(PlatformError existing, NormalizedError error)
    {
        existing.Occurrences++;
        existing.LastOccurredAt = error.Timestamp;
        existing.OriginalError = Cut(error.OriginalError, 4000);
        if (Enum.TryParse<ErrorSeverity>(existing.Severity, out var known) && error.Severity > known)
        {
            existing.Severity = error.Severity.ToString();
        }
    }

    private static string Cut(string text, int length) => text.Length > length ? text[..length] : text;
}

// ---------------------------------------------------------------------------------------------- reading

public sealed record ReadingQuery
{
    public string? Metric { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    public int Limit { get; init; } = 500;
}

/// <param name="Value">Null when the device does not deliver this measurement or the last read failed. Never a stand-in zero.</param>
public sealed record HealthMetricDto(string Name, double? Value, string? Text, string? Unit, DateTimeOffset? At, string Source);

public sealed record GatewayChildDto(Guid DeviceId, string DeviceCode, string Name, string? ConnectionState, DateTimeOffset? LastReadingAt);

public sealed record GatewayHealthDto(int ConnectedDevices, int? ReadByGateway, string? MqttStatus, string? ModelRuntimeStatus, long? BufferedItems, DateTimeOffset? LastSyncAt, IReadOnlyList<GatewayChildDto> Devices);

public sealed record HealthHistoryDto(DateTimeOffset RecordedAt, string Health, JsonElement Metrics, string? Detail);

/// <summary>
/// Health of one device in the terms of its kind. <see cref="NotAvailable"/> lists what this kind of device cannot report,
/// with the reason, so that a screen shows "not available" instead of an empty or zero value.
/// </summary>
public sealed record DeviceHealthViewDto(
    Guid DeviceId, string Name, string IntegrationMode, string Status, string Health, DateTimeOffset? LastCommunicationAt, string DataSource,
    IReadOnlyList<HealthMetricDto> Metrics, ConnectionDto? Connection, GatewayHealthDto? Gateway, IReadOnlyList<ReadingDto> LatestReadings,
    IReadOnlyList<string> NotAvailable, IReadOnlyList<HealthHistoryDto> History);

public sealed record ErrorQuery : PagingQuery
{
    public Guid? ProjectId { get; init; }
    public Guid? CategoryId { get; init; }
    public Guid? DeviceId { get; init; }
    public Guid? GatewayId { get; init; }
    public Guid? ModelId { get; init; }
    public string? Severity { get; init; }
    public string? ErrorCategory { get; init; }
    public string? Resolution { get; init; }
    /// <summary>"device" or "adapter"; both when empty.</summary>
    public string? Kind { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
}

public sealed record PlatformErrorDto(
    Guid Id, string Kind, Guid? ProjectId, Guid? DeviceId, string? DeviceName, string? DeviceCategory, string? DeviceType, Guid? GatewayId, Guid? ModelId, Guid? DeploymentId, string Component, string Category,
    string Severity, string ErrorCode, string OriginalError, string Message, DateTimeOffset OccurredAt, DateTimeOffset LastOccurredAt, long Occurrences, string CorrelationId, string Resolution,
    DateTimeOffset? ResolvedAt, string? AdapterKey, bool FixedAutomatically = false);

public sealed record ErrorSummaryDto(long Open, long Critical, long Error, long Warning, long Info, long Acknowledged);

public sealed record SetResolutionRequest(string Resolution);

public interface IDeviceDataService
{
    Task<IReadOnlyList<ReadingDto>> LatestReadingsAsync(Guid deviceId, CancellationToken ct);
    Task<IReadOnlyList<ReadingDto>> ReadingsAsync(Guid deviceId, ReadingQuery query, CancellationToken ct);
    Task<DeviceHealthViewDto> HealthAsync(Guid deviceId, CancellationToken ct);
    Task<PagedResult<PlatformErrorDto>> ErrorsAsync(ErrorQuery query, CancellationToken ct);
    Task<ErrorSummaryDto> ErrorSummaryAsync(Guid? projectId, CancellationToken ct);
    Task<PlatformErrorDto> SetResolutionAsync(string kind, Guid id, SetResolutionRequest request, CancellationToken ct);
}

public sealed class DeviceDataService(IEdgeAiDbContext db, IAuditWriter audit, ICurrentActor actor, TimeProvider clock) : IDeviceDataService
{
    public async Task<IReadOnlyList<ReadingDto>> LatestReadingsAsync(Guid deviceId, CancellationToken ct)
    {
        await RequireDeviceAsync(deviceId, ct);
        return [.. (await ReadingStore.LatestAsync(db, deviceId, ct)).Select(ToDto)];
    }

    public async Task<IReadOnlyList<ReadingDto>> ReadingsAsync(Guid deviceId, ReadingQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        await RequireDeviceAsync(deviceId, ct);
        var rows = db.DeviceReadings.AsNoTracking().Where(r => r.SourceDeviceId == deviceId);
        if (!string.IsNullOrWhiteSpace(query.Metric))
        {
            rows = rows.Where(r => r.MetricName == query.Metric);
        }

        if (query.From is { } from)
        {
            rows = rows.Where(r => r.Timestamp >= from);
        }

        if (query.To is { } to)
        {
            rows = rows.Where(r => r.Timestamp <= to);
        }

        var list = await rows.OrderByDescending(r => r.Timestamp).Take(Math.Clamp(query.Limit, 1, 5000)).ToListAsync(ct);
        list.Reverse();
        return [.. list.Select(ToDto)];
    }

    public async Task<DeviceHealthViewDto> HealthAsync(Guid deviceId, CancellationToken ct)
    {
        var device = await db.Devices.AsNoTracking().Where(d => d.Id == deviceId)
            .Select(d => new { d.Id, d.Name, d.IntegrationMode, d.Status, d.Health, d.LastSeenAt, d.DataSource, d.AgentVersion }).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Device", deviceId);
        var metrics = new List<HealthMetricDto>();
        var missing = new List<string>();
        var latest = new List<ReadingDto>();
        ConnectionDto? connection = null;

        if (device.IntegrationMode == DeviceIntegrationMode.NativeEdgeAgent)
        {
            var sample = await db.DeviceLatestTelemetry.AsNoTracking().SingleOrDefaultAsync(t => t.DeviceId == deviceId, ct);
            if (sample is null)
            {
                missing.Add("CPU, memory, storage and buffer: the agent has not sent a resource sample yet.");
            }
            else
            {
                const string source = "agent";
                metrics.Add(new HealthMetricDto("cpu_percent", Math.Round(sample.CpuPercent, 1), null, "%", sample.CollectedAt, source));
                metrics.Add(new HealthMetricDto("memory_used_mb", sample.MemoryUsedMb, null, "MB", sample.CollectedAt, source));
                metrics.Add(new HealthMetricDto("memory_total_mb", sample.MemoryTotalMb, null, "MB", sample.CollectedAt, source));
                metrics.Add(new HealthMetricDto("storage_used_mb", sample.DiskUsedMb, null, "MB", sample.CollectedAt, source));
                metrics.Add(new HealthMetricDto("storage_total_mb", sample.DiskTotalMb, null, "MB", sample.CollectedAt, source));
                metrics.Add(new HealthMetricDto("buffered_items", sample.BufferedItems, null, null, sample.CollectedAt, source));
            }
        }
        else
        {
            missing.Add("CPU, memory, storage and temperature of the device itself: it does not run the agent, so only what it delivers over its protocol is known.");
            connection = await db.DeviceConnections.AsNoTracking().Where(c => c.DeviceId == deviceId)
                .Select(c => new ConnectionDto(c.AdapterKey, c.GatewayDeviceId, c.State, c.ConnectedSince, c.LastReadingAt, c.LastErrorAt, c.LastErrorCode, c.Reconnects, c.ReadErrors, c.Timeouts, c.SamplingGaps, c.ReadingsPublished, c.BadReadings, c.UpdatedAt))
                .SingleOrDefaultAsync(ct);
            if (connection is null)
            {
                missing.Add("Connection figures: no adapter has run for this device yet.");
            }
            else
            {
                const string source = "adapter";
                metrics.Add(new HealthMetricDto("connection_state", null, connection.State, null, connection.UpdatedAt, source));
                metrics.Add(new HealthMetricDto("reconnects", connection.Reconnects, null, null, connection.UpdatedAt, source));
                metrics.Add(new HealthMetricDto("read_errors", connection.ReadErrors, null, null, connection.UpdatedAt, source));
                metrics.Add(new HealthMetricDto("timeouts", connection.Timeouts, null, null, connection.UpdatedAt, source));
                metrics.Add(new HealthMetricDto("sampling_gaps", connection.SamplingGaps, null, null, connection.UpdatedAt, source));
                metrics.Add(new HealthMetricDto("readings_published", connection.ReadingsPublished, null, null, connection.UpdatedAt, source));
                metrics.Add(new HealthMetricDto("bad_readings", connection.BadReadings, null, null, connection.UpdatedAt, source));
            }

            latest = [.. (await ReadingStore.LatestAsync(db, deviceId, ct)).Select(ToDto)];
        }

        GatewayHealthDto? gateway = null;
        var children = await db.DeviceRelationships.AsNoTracking().Where(r => r.ParentDeviceId == deviceId && r.Type == DeviceRelationshipType.Gateway).OrderBy(r => r.Child.Name)
            .Select(r => new { r.ChildDeviceId, r.Child.DeviceCode, r.Child.Name }).ToListAsync(ct);
        var gatewayRow = await db.Gateways.AsNoTracking().SingleOrDefaultAsync(g => g.DeviceId == deviceId, ct);
        if (gatewayRow is not null || children.Count > 0)
        {
            var ids = children.Select(c => c.ChildDeviceId).ToList();
            var connections = await db.DeviceConnections.AsNoTracking().Where(c => ids.Contains(c.DeviceId)).Select(c => new { c.DeviceId, c.State, c.LastReadingAt, c.GatewayDeviceId }).ToListAsync(ct);
            gateway = new GatewayHealthDto(children.Count, connections.Count(c => c.GatewayDeviceId == deviceId), gatewayRow?.MqttStatus, gatewayRow?.ModelRuntimeStatus, gatewayRow?.BufferedItems, gatewayRow?.LastSyncAt,
                [.. children.Select(c => new GatewayChildDto(c.ChildDeviceId, c.DeviceCode, c.Name, connections.FirstOrDefault(x => x.DeviceId == c.ChildDeviceId)?.State, connections.FirstOrDefault(x => x.DeviceId == c.ChildDeviceId)?.LastReadingAt))]);
            if (gatewayRow?.MqttStatus is null)
            {
                missing.Add("Broker status, model runtime status and synchronisation of the gateway: the agent does not report them in this release.");
            }
        }

        var history = await db.DeviceHealthHistory.AsNoTracking().Where(h => h.DeviceId == deviceId).OrderByDescending(h => h.RecordedAt).Take(50).ToListAsync(ct);
        return new DeviceHealthViewDto(device.Id, device.Name, RegistryService.ModeCode(device.IntegrationMode), device.Status.ToString(), device.Health.ToString(), device.LastSeenAt, device.DataSource.ToString(),
            metrics, connection, gateway, latest, missing, [.. history.Select(h => new HealthHistoryDto(h.RecordedAt, h.Health, Parse(h.Metrics), h.Detail))]);
    }

    public async Task<PagedResult<PlatformErrorDto>> ErrorsAsync(ErrorQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var take = query.Page * query.PageSize;
        var items = new List<PlatformErrorDto>();
        long total = 0;
        if (!string.Equals(query.Kind, "adapter", StringComparison.OrdinalIgnoreCase))
        {
            var rows = Filter(db.DeviceErrors.AsNoTracking(), query);
            total += await rows.LongCountAsync(ct);
            items.AddRange((await Project(rows.OrderByDescending(e => e.LastOccurredAt).Take(take), "device").ToListAsync(ct)).Select(r => r.ToDto(null)));
        }

        if (!string.Equals(query.Kind, "device", StringComparison.OrdinalIgnoreCase))
        {
            var rows = Filter(db.AdapterErrors.AsNoTracking(), query);
            total += await rows.LongCountAsync(ct);
            var keys = await rows.OrderByDescending(e => e.LastOccurredAt).Take(take).Select(e => new { e.Id, e.AdapterKey }).ToListAsync(ct);
            var byId = keys.ToDictionary(k => k.Id, k => k.AdapterKey);
            items.AddRange((await Project(rows.OrderByDescending(e => e.LastOccurredAt).Take(take), "adapter").ToListAsync(ct)).Select(r => r.ToDto(byId.GetValueOrDefault(r.Id))));
        }

        var page = items.OrderByDescending(e => e.LastOccurredAt).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToList();
        return new PagedResult<PlatformErrorDto>(page, query.Page, query.PageSize, total);
    }

    public async Task<ErrorSummaryDto> ErrorSummaryAsync(Guid? projectId, CancellationToken ct)
    {
        var filter = new ErrorQuery { ProjectId = projectId };
        var counts = new Dictionary<(string Resolution, string Severity), long>();
        foreach (var group in await Filter(db.DeviceErrors.AsNoTracking(), filter).GroupBy(e => new { e.Resolution, e.Severity }).Select(g => new { g.Key.Resolution, g.Key.Severity, Count = g.LongCount() }).ToListAsync(ct))
        {
            counts[(group.Resolution, group.Severity)] = counts.GetValueOrDefault((group.Resolution, group.Severity)) + group.Count;
        }

        foreach (var group in await Filter(db.AdapterErrors.AsNoTracking(), filter).GroupBy(e => new { e.Resolution, e.Severity }).Select(g => new { g.Key.Resolution, g.Key.Severity, Count = g.LongCount() }).ToListAsync(ct))
        {
            counts[(group.Resolution, group.Severity)] = counts.GetValueOrDefault((group.Resolution, group.Severity)) + group.Count;
        }

        long Open(string severity) => counts.GetValueOrDefault((nameof(ResolutionStatus.Open), severity));
        return new ErrorSummaryDto(counts.Where(c => c.Key.Resolution == nameof(ResolutionStatus.Open)).Sum(c => c.Value), Open(nameof(ErrorSeverity.Critical)), Open(nameof(ErrorSeverity.Error)),
            Open(nameof(ErrorSeverity.Warning)), Open(nameof(ErrorSeverity.Info)), counts.Where(c => c.Key.Resolution == nameof(ResolutionStatus.Acknowledged)).Sum(c => c.Value));
    }

    public async Task<PlatformErrorDto> SetResolutionAsync(string kind, Guid id, SetResolutionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.TryParse<ResolutionStatus>(request.Resolution, true, out var status) || !Enum.IsDefined(status))
        {
            throw new BusinessRuleException("unknown_resolution", "The resolution must be Open, Acknowledged or Resolved.");
        }

        var adapter = string.Equals(kind, "adapter", StringComparison.OrdinalIgnoreCase);
        PlatformError row = adapter
            ? await db.AdapterErrors.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("AdapterError", id)
            : await db.DeviceErrors.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("DeviceError", id);
        row.Resolution = status.ToString();
        row.ResolvedBy = status == ResolutionStatus.Open ? null : actor.UserId;
        row.ResolvedAt = status == ResolutionStatus.Open ? null : clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("error.resolution", adapter ? "AdapterError" : "DeviceError", id, AuditOutcome.Success, new { row.ErrorCode, Resolution = row.Resolution }), ct);
        var dto = adapter
            ? (await Project(db.AdapterErrors.AsNoTracking().Where(e => e.Id == id), "adapter").SingleAsync(ct)).ToDto(((AdapterError)row).AdapterKey)
            : (await Project(db.DeviceErrors.AsNoTracking().Where(e => e.Id == id), "device").SingleAsync(ct)).ToDto(null);
        return dto;
    }

    // ------------------------------------------------------------------ helpers

    private sealed record ErrorRow(
        Guid Id, string Kind, Guid? ProjectId, Guid? DeviceId, string? DeviceName, string? DeviceCategory, string? DeviceType, Guid? GatewayId, Guid? ModelId, Guid? DeploymentId, string Component, string Category,
        string Severity, string ErrorCode, string OriginalError, string Message, DateTimeOffset OccurredAt, DateTimeOffset LastOccurredAt, long Occurrences, string CorrelationId, string Resolution, DateTimeOffset? ResolvedAt, Guid? ResolvedBy)
    {
        public PlatformErrorDto ToDto(string? adapterKey) => new(Id, Kind, ProjectId, DeviceId, DeviceName, DeviceCategory, DeviceType, GatewayId, ModelId, DeploymentId, Component, Category, Severity, ErrorCode, OriginalError, Message,
            OccurredAt, LastOccurredAt, Occurrences, CorrelationId, Resolution, ResolvedAt, adapterKey, Resolution == nameof(ResolutionStatus.Resolved) && ResolvedBy is null);
    }

    private static IQueryable<ErrorRow> Project<T>(IQueryable<T> rows, string kind) where T : PlatformError => rows.Select(e => new ErrorRow(
        e.Id, kind, e.ProjectId, e.DeviceId, e.Device == null ? null : e.Device.Name,
        e.Device == null || e.Device.DeviceType == null ? null : e.Device.DeviceType.Category.Name, e.Device == null || e.Device.DeviceType == null ? null : e.Device.DeviceType.Name,
        e.GatewayId, e.ModelId, e.DeploymentId, e.Component, e.Category, e.Severity, e.ErrorCode, e.OriginalError, e.Message, e.OccurredAt, e.LastOccurredAt, e.Occurrences, e.CorrelationId, e.Resolution, e.ResolvedAt, e.ResolvedBy));

    private IQueryable<T> Filter<T>(IQueryable<T> rows, ErrorQuery query) where T : PlatformError
    {
        if (query.ProjectId is { } project)
        {
            // An error belongs to a project by its own mark or through the device it happened on.
            rows = rows.Where(e => e.ProjectId == project || (e.DeviceId != null && db.ProjectDevices.Any(m => m.ProjectId == project && m.DeviceId == e.DeviceId)));
        }

        if (query.CategoryId is { } category)
        {
            rows = rows.Where(e => e.Device != null && e.Device.DeviceType != null && e.Device.DeviceType.CategoryId == category);
        }

        if (query.DeviceId is { } device)
        {
            rows = rows.Where(e => e.DeviceId == device);
        }

        if (query.GatewayId is { } gateway)
        {
            rows = rows.Where(e => e.GatewayId == gateway || e.DeviceId == gateway);
        }

        if (query.ModelId is { } model)
        {
            rows = rows.Where(e => e.ModelId == model);
        }

        if (!string.IsNullOrWhiteSpace(query.Severity))
        {
            rows = rows.Where(e => e.Severity == query.Severity);
        }

        if (!string.IsNullOrWhiteSpace(query.ErrorCategory))
        {
            rows = rows.Where(e => e.Category == query.ErrorCategory);
        }

        if (!string.IsNullOrWhiteSpace(query.Resolution))
        {
            rows = rows.Where(e => e.Resolution == query.Resolution);
        }

        if (query.From is { } from)
        {
            rows = rows.Where(e => e.LastOccurredAt >= from);
        }

        if (query.To is { } to)
        {
            rows = rows.Where(e => e.OccurredAt <= to);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var text = query.Search.Trim().ToUpperInvariant();
            rows = rows.Where(e => e.ErrorCode.ToUpper().Contains(text) || e.Message.ToUpper().Contains(text) || e.OriginalError.ToUpper().Contains(text));
        }

        return rows;
    }

    private async Task RequireDeviceAsync(Guid id, CancellationToken ct)
    {
        if (!await db.Devices.AnyAsync(d => d.Id == id, ct))
        {
            throw new NotFoundException("Device", id);
        }
    }

    private static ReadingDto ToDto(DeviceReading r) => new(r.MetricName, r.DataType, r.NumberValue, r.BooleanValue, r.TextValue, r.Unit, r.Timestamp, r.Quality, r.QualityDetail, r.Protocol, r.GatewayId);

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
