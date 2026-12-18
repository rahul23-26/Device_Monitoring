using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Integration;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Registry;

/// <summary>Between the canonical envelope of the integration layer and its rows in device_readings.</summary>
public static class ReadingStore
{
    /// <summary>How far back "the newest value of each metric" looks.</summary>
    public static readonly TimeSpan LatestWindow = TimeSpan.FromDays(30);

    public static DeviceReading ToRow(TelemetryEnvelope envelope, DateTimeOffset receivedAt)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new DeviceReading
        {
            EventId = envelope.EventId,
            ProjectId = envelope.ProjectId,
            SourceDeviceId = envelope.SourceDeviceId,
            GatewayId = envelope.GatewayId,
            DeviceCategory = envelope.DeviceCategory,
            DeviceType = envelope.DeviceType,
            Protocol = envelope.Protocol,
            Timestamp = envelope.Timestamp.ToUniversalTime(),
            MetricName = Cut(envelope.MetricName, 128)!,
            // A failed read has no value: the three columns stay null. Nothing is written as zero.
            NumberValue = envelope.MetricValue.Number is { } number && double.IsFinite(number) ? number : null,
            BooleanValue = envelope.MetricValue.Flag,
            TextValue = Cut(envelope.MetricValue.Text, 2048),
            Unit = Cut(envelope.Unit, 32),
            DataType = envelope.DataType.ToString(),
            Quality = envelope.Quality.ToString(),
            QualityDetail = Cut(envelope.QualityDetail, 512),
            OriginalPayloadReference = envelope.OriginalPayloadReference,
            SchemaVersion = envelope.SchemaVersion,
            ReceivedAt = receivedAt,
        };
    }

    public static TelemetryEnvelope ToEnvelope(DeviceReading row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var type = Enum.TryParse<MetricDataType>(row.DataType, out var parsedType) ? parsedType : MetricDataType.Text;
        var quality = Enum.TryParse<ReadingQuality>(row.Quality, out var parsedQuality) ? parsedQuality : ReadingQuality.Uncertain;
        return new TelemetryEnvelope(row.EventId, row.ProjectId, row.SourceDeviceId, row.GatewayId, row.DeviceCategory, row.DeviceType, row.Protocol, row.Timestamp, row.MetricName,
            new MetricValue(type, row.NumberValue, row.BooleanValue, row.TextValue), row.Unit, type, quality, row.QualityDetail, row.OriginalPayloadReference, row.SchemaVersion);
    }

    public static InputMapping ToMapping(DeviceInputMapping row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var fields = JsonSerializer.Deserialize<List<InputField>>(row.Fields, JsonDefaults.Options) ?? [];
        return new InputMapping(row.ModelInput, fields, TimeSpan.FromSeconds(row.MaxAgeSeconds));
    }

    /// <summary>The newest reading of each metric of a device, good or bad: a failed last read is shown as failed, not hidden behind an older value.</summary>
    public static async Task<List<DeviceReading>> LatestAsync(IEdgeAiDbContext db, Guid deviceId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var since = DateTimeOffset.UtcNow - LatestWindow;
        var newest = db.DeviceReadings.Where(r => r.SourceDeviceId == deviceId && r.Timestamp > since).GroupBy(r => r.MetricName).Select(g => new { Metric = g.Key, At = g.Max(x => x.Timestamp) });
        var rows = await db.DeviceReadings.AsNoTracking().Where(r => r.SourceDeviceId == deviceId && r.Timestamp > since)
            .Join(newest, r => new { Metric = r.MetricName, At = r.Timestamp }, n => new { n.Metric, n.At }, (r, n) => r)
            .OrderBy(r => r.MetricName).ToListAsync(ct);
        // Two values of one metric with the same time stamp: one of them is enough.
        return [.. rows.GroupBy(r => r.MetricName, StringComparer.Ordinal).Select(g => g.First())];
    }

    private static string? Cut(string? text, int length) => text is null ? null : text.Length > length ? text[..length] : text;
}
