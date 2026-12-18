# Adapter SDK: connecting a device the platform does not know yet

The platform does not claim to speak to every device natively. A device is supported when an **adapter** for its protocol exists.
Three adapters are included. Every other protocol needs an adapter written against the contract on this page.

## 1. What is included and what is not

| Key | Protocol | Devices | Identify | Discover |
|-----|----------|---------|----------|----------|
| `modbus-tcp` | Modbus TCP, and Modbus RTU through a serial-to-Ethernet converter | PLCs, meters, drives, I/O modules | Yes, where the device offers function 43/14 | No: Modbus has no discovery |
| `mqtt-json` | MQTT 3.1.1 / 5 with JSON messages | Sensors, trackers, gateways of other vendors | No | No |
| `http-json` | HTTP(S) with JSON answers | Back ends of POS, ticketing, energy and building systems | No | No |

Not included, and listed as "Not included" in the console (Devices > Device Registry > Protocols & Adapters) so that nobody assumes support:
OPC UA, Modbus RTU on a local serial port, Siemens S7, EtherNet/IP, BACnet, CAN bus, IO-Link, WebSocket, raw TCP/UDP,
vendor SDKs of POS terminals, ticketing machines, AFC gates, GPS trackers with binary protocols, RFID readers and cameras.
The list is in `src/EdgeAI.Integration/AdapterCatalogue.cs`.

## 2. The contract

Source: `src/EdgeAI.Integration/Contracts.cs`. An adapter is one class that implements `IDeviceAdapter`; one instance serves many devices and holds no connection itself.

```csharp
public interface IDeviceAdapter
{
    AdapterDescriptor Descriptor { get; }
    ConfigurationValidation Validate(AdapterConfiguration configuration);
    Task<IReadOnlyList<DiscoveredDevice>> DiscoverAsync(AdapterConfiguration scope, CancellationToken ct);
    Task<IDeviceConnection> ConnectAsync(AdapterConfiguration configuration, CancellationToken ct);
}

public interface IDeviceConnection : IAsyncDisposable
{
    ConnectionState State { get; }
    Task<DeviceIdentity> IdentifyAsync(CancellationToken ct);
    Task<ReadResult> ReadAsync(CancellationToken ct);
    Task<ConnectionDiagnostics> DiagnoseAsync(CancellationToken ct);
}
```

| Member | What it must do |
|--------|-----------------|
| `Descriptor` | Key (stored with each device), name, protocol name, family, integration mode, version, and two honest flags: `SupportsDiscovery`, `SupportsIdentification`. The console shows it unchanged |
| `Validate` | Check the settings **without contacting the device** and return every problem with the field it belongs to, not only the first one |
| `DiscoverAsync` | Return proposals. Throw `AdapterException` with category `NotSupported` when the protocol has no discovery |
| `ConnectAsync` | Open the connection and authenticate. It is called again after a loss, so it must be safe to call repeatedly |
| `IdentifyAsync` | Manufacturer, model, serial number, firmware as the device reports them. A field the device does not expose stays `null` |
| `ReadAsync` | Read the configured points, or hand over what arrived since the last call for protocols that push |
| `DiagnoseAsync` | The state of the connection in the adapter's own terms |

## 3. Rules every adapter follows

1. **A failed read has no value.** A point that could not be read is returned as a reading of quality `Bad` with `MetricValue.None(type)` and a detail text. Never `0`, never the last value, never an estimate.
2. **Every failure is an `AdapterException`** with a category, a stable code such as `modbus.illegal_data_address`, a message a person can read, the original words of the device or library (`OriginalError`), and `Transient` (true when trying again can help, false for wrong settings or a wrong password).
3. **No secret in the settings.** Settings are stored in the database and shown in the console. A password, token or key is referred to by name (`"secret": "PLANT_BROKER"`); the host passes the value in `AdapterConfiguration.Secrets`. On the platform the value comes from the configuration section `AdapterSecrets` (environment variable `AdapterSecrets__PLANT_BROKER`, or the same key from Vault). The API returns only the names of the secrets it was given.
4. **Say what is not supported.** An adapter does not pretend: no discovery means `SupportsDiscovery = false` and a `NotSupported` error.
5. **Time is UTC**, taken from the device where it delivers a timestamp, otherwise the time of the read.
6. **The original message** is returned in `ReadResult.OriginalPayload` where the protocol has one. The platform keeps it only when "Keep the original message of each read" is switched on for that device.

Error categories: `Connection`, `Authentication`, `Timeout`, `Protocol`, `Configuration`, `DataQuality`, `Device`, `Runtime`, `Deployment`, `NotSupported`, `Unknown`.
Severities: `Info`, `Warning`, `Error`, `Critical`.

## 4. What the platform does with an adapter

`AdapterRunner` (same project) owns the loop, so an adapter contains no retry logic of its own:

- connects, reads at the poll interval, and reconnects with growing delays after three failed reads in a row;
- does not retry a failure that is not transient (wrong settings are reported once);
- counts reconnects, timeouts, failed reads and missed readings;
- turns each reading into the canonical telemetry envelope and hands it to a sink.

The canonical envelope (`TelemetryEnvelope`, schema version 1):

| Field | Meaning |
|-------|---------|
| `EventId` | Unique id of this value |
| `ProjectId` | Project of the device, where it has one |
| `SourceDeviceId` | The device the value was measured on |
| `GatewayId` | The gateway that collected it; empty when the platform read the device itself. **Never equal to the source device**: the envelope refuses to be built that way |
| `DeviceCategory`, `DeviceType` | From the registry |
| `Protocol` | From the adapter descriptor |
| `Timestamp` | UTC |
| `MetricName`, `MetricValue`, `Unit`, `DataType` | The value; number, boolean or text |
| `Quality`, `QualityDetail` | `Good`, `Uncertain` or `Bad`, with the reason |
| `OriginalPayloadReference` | Where the unchanged message is kept, if it is kept |
| `SchemaVersion` | 1 |

On the platform, `AdapterHost` (`src/EdgeAI.API/Workers/AdapterHost.cs`) starts one runner for every device whose connection is switched on, stores the readings in `device_readings`, the errors in `adapter_errors` and the state of the connection in `device_connections`.

## 5. Writing an adapter, step by step

1. Create a class in `src/EdgeAI.Integration/Adapters/` that implements `IDeviceAdapter`. `HttpJsonAdapter.cs` is the shortest example to read first.
2. Read the settings with `SettingsReader` (`Settings.cs`): `Text`, `Integer`, `OneOf`, `List`, `SecretName`. It collects all problems with their field paths, which gives `Validate` for free.
3. For JSON payloads, reuse `JsonPoint` (path, data type, unit, scale, offset, timestamp path) instead of writing a parser.
4. Translate the failures of your library in one place into `AdapterException` with the right category.
5. Register it in `AdapterCatalogue.WithIncludedAdapters` and remove its line from the "not included" list.
6. Write tests against a real socket, as the included adapters do (`tests/EdgeAI.Integration.Tests`): a small test device in the test project answers the protocol, and the tests cover a good read, a point the device refuses, a device that does not answer, a device that is not there, wrong settings and wrong credentials.
7. Add an example of the settings to `ADAPTER_EXAMPLES` in the console (`frontend/edge-ai-dashboard/src/app/core/registry.models.ts`).

Nothing else changes: the registry, the connection test, discovery, the health page, the error center and the mapping to model inputs work with any adapter.

## 6. Settings of the included adapters

```json
{ "host": "192.168.1.50", "port": 502, "unitId": 1, "framing": "tcp", "timeoutMs": 2000,
  "points": [ { "metric": "temperature", "table": "holding", "address": 0, "dataType": "int16", "scale": 0.1, "unit": "C" } ] }
```

`modbus-tcp`: `framing` is `tcp` or `rtu-over-tcp`; `table` is `holding`, `input`, `coil` or `discrete`; `dataType` is `uint16` (default), `int16`, `uint32`, `int32`, `float32`, `float64`, or `bool` (required for coils and discrete inputs); `wordOrder` is `big` or `little` for values of two or more registers.

```json
{ "url": "https://device.example/api/status", "auth": "bearer", "secret": "DEVICE_API", "timeoutSeconds": 10,
  "points": [ { "metric": "voltage", "path": "data.voltage", "dataType": "number", "unit": "V" } ] }
```

`http-json`: `auth` is `none`, `bearer`, `basic` (with `userName`) or `header` (with `headerName`).

```json
{ "host": "broker.example", "port": 8883, "tls": true, "userName": "reader", "secret": "PLANT_BROKER",
  "topics": [ { "topic": "plant/line1/sensor7", "points": [ { "metric": "temperature", "path": "t", "unit": "C" } ] } ] }
```

`mqtt-json`: one entry per topic filter, each with its own points.

## 7. What was verified

All included adapters are tested against servers started by the tests on the loopback interface: a Modbus test device (TCP and RTU framing with CRC), an MQTT broker in the test process, and HTTP answers through a test handler and a real listener.
They were **not** run against a physical PLC, an industrial broker or a vendor back end. The first connection to a real device should be made with "Test Connection" on the page of the device, which reads once and stores nothing.
