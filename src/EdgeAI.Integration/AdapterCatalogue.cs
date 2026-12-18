using EdgeAI.Integration.Adapters;

namespace EdgeAI.Integration;

public enum AdapterAvailability
{
    /// <summary>The adapter is part of this platform and can be used.</summary>
    Included,
    /// <summary>No adapter ships with the platform. One can be written against <see cref="IDeviceAdapter"/> and registered.</summary>
    NotIncluded,
}

/// <summary>An integration the platform knows about: either an adapter that exists, or a family for which one still has to be written.</summary>
public sealed record IntegrationEntry(string Key, string Name, AdapterFamily Family, AdapterAvailability Availability, string Note, AdapterDescriptor? Adapter);

/// <summary>
/// The adapters of this installation. The platform's own adapters are registered here; others are added with <see cref="Register"/>
/// by the code that hosts them. Nothing in the platform looks at a protocol name to decide what to do: it asks the catalogue.
/// </summary>
public sealed class AdapterCatalogue
{
    private readonly Dictionary<string, IDeviceAdapter> _adapters = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Integration families named in the requirements for which no adapter is included. Listed so that nobody assumes support.</summary>
    private static readonly (string Key, string Name, AdapterFamily Family, string Note)[] NotIncluded =
    [
        ("opc-ua", "OPC UA", AdapterFamily.IndustrialProtocol, "Needs the OPC Foundation client library and certificate handling."),
        ("modbus-rtu-serial", "Modbus RTU on a serial port", AdapterFamily.IndustrialProtocol, "RTU through a serial-to-Ethernet converter is covered by the Modbus adapter; a local serial port is not."),
        ("siemens-s7", "Siemens S7", AdapterFamily.IndustrialProtocol, "Needs an S7 communication library; controllers must allow PUT/GET access."),
        ("ethernet-ip", "EtherNet/IP", AdapterFamily.IndustrialProtocol, "Needs a CIP library."),
        ("bacnet", "BACnet", AdapterFamily.IndustrialProtocol, "Needs a BACnet/IP stack."),
        ("can-bus", "CAN bus", AdapterFamily.IndustrialProtocol, "Needs a CAN interface on the gateway and its driver."),
        ("io-link", "IO-Link", AdapterFamily.IndustrialProtocol, "Reached through an IO-Link master; masters with an HTTP/JSON or MQTT interface can use those adapters."),
        ("websocket", "WebSocket", AdapterFamily.IotProtocol, "Not included."),
        ("tcp-udp", "Raw TCP / UDP", AdapterFamily.IotProtocol, "Needs a parser for the device's own message format."),
        ("pos", "POS terminals", AdapterFamily.DeviceSpecific, "Vendor API or SDK. Back ends with an HTTP/JSON interface can use the HTTP adapter."),
        ("etm", "Electronic ticketing machines", AdapterFamily.DeviceSpecific, "Vendor API or SDK. Back ends with an HTTP/JSON interface can use the HTTP adapter."),
        ("afc-gate", "AFC gates", AdapterFamily.DeviceSpecific, "Vendor integration."),
        ("gps-tracker", "GPS trackers", AdapterFamily.DeviceSpecific, "Trackers that publish JSON over MQTT or HTTP can use those adapters; binary tracker protocols are not included."),
        ("rfid-reader", "RFID readers", AdapterFamily.DeviceSpecific, "Vendor SDK or LLRP; not included."),
        ("camera", "Cameras and vision", AdapterFamily.DeviceSpecific, "RTSP/ONVIF or vendor SDK; not included."),
    ];

    public static AdapterCatalogue WithIncludedAdapters(HttpMessageHandler? httpHandler = null, TimeProvider? time = null)
    {
        var catalogue = new AdapterCatalogue();
        catalogue.Register(new ModbusAdapter(time));
        catalogue.Register(new MqttJsonAdapter(time));
        catalogue.Register(new HttpJsonAdapter(httpHandler, time));
        return catalogue;
    }

    public void Register(IDeviceAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        var key = adapter.Descriptor.Key;
        if (string.IsNullOrWhiteSpace(key) || !_adapters.TryAdd(key, adapter))
        {
            throw new ArgumentException($"An adapter needs a key that is not empty and not yet registered: \"{key}\".", nameof(adapter));
        }
    }

    public IDeviceAdapter? Find(string? key) => key is not null && _adapters.TryGetValue(key, out var adapter) ? adapter : null;

    public IDeviceAdapter Require(string? key) => Find(key)
        ?? throw new AdapterException(ErrorCategory.NotSupported, "adapter.not_available", $"No adapter \"{key}\" is installed.", transient: false);

    public IReadOnlyList<AdapterDescriptor> Adapters => [.. _adapters.Values.Select(a => a.Descriptor).OrderBy(d => d.Name, StringComparer.Ordinal)];

    /// <summary>Everything an administrator should see: the adapters that work, and the families that still need one.</summary>
    public IReadOnlyList<IntegrationEntry> Entries =>
    [
        .. Adapters.Select(d => new IntegrationEntry(d.Key, d.Name, d.Family, AdapterAvailability.Included, d.Description, d)),
        .. NotIncluded.Where(n => !_adapters.ContainsKey(n.Key)).Select(n => new IntegrationEntry(n.Key, n.Name, n.Family, AdapterAvailability.NotIncluded, n.Note, null)),
    ];
}
