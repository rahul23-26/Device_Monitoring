using System.Text.Json;

namespace EdgeAI.Integration;

/// <summary>How the platform reaches a device. Every registered device has exactly one.</summary>
public enum IntegrationMode
{
    /// <summary>The device runs the Edge AI agent and a model runtime itself.</summary>
    NativeEdgeAgent,
    /// <summary>The device speaks a supported protocol (PLC, meter, controller, sensor) but cannot run a model.</summary>
    ProtocolConnectedDevice,
    /// <summary>The device is reached through a vendor API, SDK or an external integration service (POS, ETM, gate, tracker).</summary>
    ExternalAdapterDevice,
}

public static class IntegrationModes
{
    public const string NativeEdgeAgent = "NATIVE_EDGE_AGENT";
    public const string ProtocolConnectedDevice = "PROTOCOL_CONNECTED_DEVICE";
    public const string ExternalAdapterDevice = "EXTERNAL_ADAPTER_DEVICE";

    public static string Code(this IntegrationMode mode) => mode switch
    {
        IntegrationMode.NativeEdgeAgent => NativeEdgeAgent,
        IntegrationMode.ProtocolConnectedDevice => ProtocolConnectedDevice,
        _ => ExternalAdapterDevice,
    };

    public static bool TryParse(string? code, out IntegrationMode mode)
    {
        (var known, mode) = code switch
        {
            NativeEdgeAgent => (true, IntegrationMode.NativeEdgeAgent),
            ProtocolConnectedDevice => (true, IntegrationMode.ProtocolConnectedDevice),
            ExternalAdapterDevice => (true, IntegrationMode.ExternalAdapterDevice),
            _ => (false, IntegrationMode.ExternalAdapterDevice),
        };
        return known;
    }

    /// <summary>Only a device that runs the agent can execute a model itself; the others need a gateway.</summary>
    public static bool CanRunModelsLocally(this IntegrationMode mode) => mode == IntegrationMode.NativeEdgeAgent;
}

public enum AdapterFamily
{
    IndustrialProtocol,
    IotProtocol,
    DeviceSpecific,
}

/// <summary>What an adapter is and what it can do. Shown in the console as it is; an adapter must not claim more than it does.</summary>
/// <param name="Key">Stable identifier stored with a device, e.g. "modbus-tcp".</param>
/// <param name="Protocol">Protocol name written into every telemetry envelope, e.g. "Modbus TCP".</param>
/// <param name="SupportsDiscovery">False for protocols without discovery (Modbus), where the administrator enters the device.</param>
/// <param name="SupportsIdentification">The device can be asked for manufacturer, model or firmware.</param>
/// <param name="Mode">The integration mode of devices connected through this adapter.</param>
public sealed record AdapterDescriptor(
    string Key,
    string Name,
    string Protocol,
    AdapterFamily Family,
    IntegrationMode Mode,
    bool SupportsDiscovery,
    bool SupportsIdentification,
    string Version,
    string Description);

/// <summary>
/// Settings of one device connection. <see cref="Settings"/> is the JSON stored by the platform and never holds a password or key;
/// those arrive in <see cref="Secrets"/> under the names the settings refer to, resolved by the host from its secret store.
/// </summary>
public sealed record AdapterConfiguration(JsonElement Settings, IReadOnlyDictionary<string, string> Secrets)
{
    public static readonly IReadOnlyDictionary<string, string> NoSecrets = new Dictionary<string, string>();

    public static AdapterConfiguration Parse(string settingsJson, IReadOnlyDictionary<string, string>? secrets = null)
    {
        using var document = JsonDocument.Parse(settingsJson);
        return new AdapterConfiguration(document.RootElement.Clone(), secrets ?? NoSecrets);
    }
}

public sealed record ConfigurationProblem(string Field, string Message);

public sealed record ConfigurationValidation(IReadOnlyList<ConfigurationProblem> Problems)
{
    public bool IsValid => Problems.Count == 0;
}

/// <summary>A device found by discovery. It is a proposal: nothing is registered until an administrator accepts it.</summary>
public sealed record DiscoveredDevice(string Address, string? Name, DeviceIdentity Identity, JsonElement? SuggestedSettings);

/// <summary>What the device itself reports about its identity. A null field means the device does not expose it.</summary>
public sealed record DeviceIdentity(string? Manufacturer, string? Model, string? SerialNumber, string? FirmwareVersion)
{
    public static readonly DeviceIdentity Unknown = new(null, null, null, null);
}

public enum MetricDataType
{
    Number,
    Boolean,
    Text,
}

public enum ReadingQuality
{
    /// <summary>The device delivered the value and did not flag it.</summary>
    Good,
    /// <summary>The value arrived, but the device or the adapter cannot vouch for it (stale, out of range, sensor warning).</summary>
    Uncertain,
    /// <summary>No usable value: the read failed or the device reported a fault. The value of such a reading is empty.</summary>
    Bad,
}

/// <summary>One value of one metric. Exactly the field that matches <see cref="DataType"/> is set; a failed read has none.</summary>
public readonly record struct MetricValue(MetricDataType DataType, double? Number, bool? Flag, string? Text)
{
    public static MetricValue Of(double value) => new(MetricDataType.Number, value, null, null);
    public static MetricValue Of(bool value) => new(MetricDataType.Boolean, null, value, null);
    public static MetricValue Of(string value) => new(MetricDataType.Text, null, null, value);
    public static MetricValue None(MetricDataType type) => new(type, null, null, null);

    public bool HasValue => Number is not null || Flag is not null || Text is not null;

    public override string ToString() => DataType switch
    {
        MetricDataType.Number => Number?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "",
        MetricDataType.Boolean => Flag is null ? "" : Flag.Value ? "true" : "false",
        _ => Text ?? "",
    };
}

/// <summary>A value as the device delivered it, before the platform adds project, device and gateway.</summary>
public sealed record SourceReading(string Metric, MetricValue Value, string? Unit, DateTimeOffset Timestamp, ReadingQuality Quality, string? Detail = null);

/// <summary>The readings of one exchange with the device, with the payload they were taken from where the protocol has one.</summary>
public sealed record ReadResult(IReadOnlyList<SourceReading> Readings, ReadOnlyMemory<byte> OriginalPayload = default, string? PayloadFormat = null)
{
    public static readonly ReadResult Empty = new([]);
}

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Faulted,
}

/// <summary>What the connection knows about itself, in the adapter's own words (register errors, broker session, HTTP status).</summary>
public sealed record ConnectionDiagnostics(ConnectionState State, IReadOnlyDictionary<string, string> Details);

/// <summary>
/// The contract of the integration layer. One adapter instance serves many devices; it holds no connection itself.
/// Implementations: translate every failure into an <see cref="AdapterException"/>, never invent a value for a failed read,
/// and say in the descriptor what is not supported instead of pretending.
/// </summary>
public interface IDeviceAdapter
{
    AdapterDescriptor Descriptor { get; }

    /// <summary>Checks the settings without contacting the device.</summary>
    ConfigurationValidation Validate(AdapterConfiguration configuration);

    /// <summary>Looks for devices. Throws <see cref="AdapterException"/> with category <see cref="ErrorCategory.NotSupported"/> when the protocol has no discovery.</summary>
    Task<IReadOnlyList<DiscoveredDevice>> DiscoverAsync(AdapterConfiguration scope, CancellationToken ct);

    /// <summary>Opens the connection and authenticates. Called again after a loss; it must be safe to call repeatedly.</summary>
    Task<IDeviceConnection> ConnectAsync(AdapterConfiguration configuration, CancellationToken ct);
}

public interface IDeviceConnection : IAsyncDisposable
{
    ConnectionState State { get; }

    /// <summary>Asks the device who it is, for registration. Fields the device does not expose stay null.</summary>
    Task<DeviceIdentity> IdentifyAsync(CancellationToken ct);

    /// <summary>Reads the configured points, or hands over what arrived since the last call for protocols that push.</summary>
    Task<ReadResult> ReadAsync(CancellationToken ct);

    Task<ConnectionDiagnostics> DiagnoseAsync(CancellationToken ct);
}
