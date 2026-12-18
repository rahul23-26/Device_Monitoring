namespace EdgeAI.Integration;

/// <summary>
/// The canonical form of one measured value, whatever the device and protocol. One envelope carries one metric:
/// a Modbus register, a field of a POS transaction and a GPS position all arrive in this shape.
/// </summary>
/// <param name="GatewayId">The gateway that collected the value; null when the device reported it itself. Never the same as the source device.</param>
/// <param name="OriginalPayloadReference">Where the unchanged payload is stored, if the retention policy keeps it.</param>
public sealed record TelemetryEnvelope(
    Guid EventId,
    Guid? ProjectId,
    Guid SourceDeviceId,
    Guid? GatewayId,
    string? DeviceCategory,
    string? DeviceType,
    string Protocol,
    DateTimeOffset Timestamp,
    string MetricName,
    MetricValue MetricValue,
    string? Unit,
    MetricDataType DataType,
    ReadingQuality Quality,
    string? QualityDetail,
    string? OriginalPayloadReference,
    int SchemaVersion)
{
    public const int CurrentSchemaVersion = 1;

    public static TelemetryEnvelope From(SourceReading reading, SourceContext context, string protocol, string? payloadReference = null)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(context);
        if (context.DeviceId is not { } device)
        {
            throw new ArgumentException("A reading needs the device it came from.", nameof(context));
        }

        if (context.GatewayId == device)
        {
            throw new ArgumentException("A gateway is never the source device of the values it collects.", nameof(context));
        }

        return new TelemetryEnvelope(Guid.NewGuid(), context.ProjectId, device, context.GatewayId, context.DeviceCategory, context.DeviceType, protocol,
            reading.Timestamp.ToUniversalTime(), reading.Metric, reading.Value, reading.Unit, reading.Value.DataType, reading.Quality, reading.Detail, payloadReference, CurrentSchemaVersion);
    }
}

/// <summary>Receives envelopes from the runner: the platform's ingest, a gateway's local buffer, or a test.</summary>
public interface ITelemetrySink
{
    /// <summary>Stores the unchanged payload if the retention policy allows it and returns its reference; null when it is not kept.</summary>
    Task<string?> KeepPayloadAsync(SourceContext context, ReadOnlyMemory<byte> payload, string? format, CancellationToken ct);

    Task PublishAsync(IReadOnlyList<TelemetryEnvelope> envelopes, CancellationToken ct);
}

public interface IErrorSink
{
    Task ReportAsync(NormalizedError error, CancellationToken ct);
}
