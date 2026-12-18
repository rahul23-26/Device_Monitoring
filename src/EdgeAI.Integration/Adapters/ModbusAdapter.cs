using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;

namespace EdgeAI.Integration.Adapters;

public sealed record ModbusPoint(string Metric, ModbusTable Table, ushort Address, ModbusDataType DataType, bool LowWordFirst, double Scale, double Offset, string? Unit);

public sealed record ModbusSettings(string Host, int Port, byte UnitId, bool RtuFraming, TimeSpan Timeout, IReadOnlyList<ModbusPoint> Points)
{
    private static readonly string[] Tables = ["coil", "discrete", "holding", "input"];
    private static readonly string[] Types = ["bool", "uint16", "int16", "uint32", "int32", "float32", "float64"];

    public static ModbusSettings Read(SettingsReader reader, int defaultPort)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var points = reader.List("points", p =>
        {
            var table = (ModbusTable)(Array.IndexOf(Tables, p.OneOf("table", Tables, "holding")) + 1);
            var bit = table is ModbusTable.Coil or ModbusTable.Discrete;
            var type = (ModbusDataType)Math.Max(0, Array.IndexOf(Types, p.OneOf("dataType", Types, bit ? "bool" : "uint16")));
            if (bit && type != ModbusDataType.Bool)
            {
                p.Problem("dataType", "must be bool for coils and discrete inputs.");
            }

            var address = p.Integer("address", 0, 65535);
            if (address + ModbusCodec.Words(type) - 1 > 65535)
            {
                p.Problem("address", "leaves no room for a value of this data type.");
            }

            return new ModbusPoint(p.Text("metric", maxLength: 128), table, (ushort)Math.Clamp(address, 0, 65535), type,
                p.OneOf("wordOrder", ["big", "little"], "big") == "little", p.Number("scale", 1), p.Number("offset", 0), p.OptionalText("unit"));
        });
        foreach (var repeated in points.GroupBy(p => p.Metric, StringComparer.OrdinalIgnoreCase).Where(g => g.Key.Length > 0 && g.Count() > 1))
        {
            reader.Problem("points", $"has the metric \"{repeated.Key}\" more than once.");
        }

        return new ModbusSettings(reader.Text("host", maxLength: 253), reader.Integer("port", 1, 65535, defaultPort), (byte)reader.Integer("unitId", 0, 255, 1),
            reader.OneOf("framing", ["tcp", "rtu-over-tcp"], "tcp") == "rtu-over-tcp", TimeSpan.FromMilliseconds(reader.Integer("timeoutMs", 100, 60000, 3000)), points);
    }
}

/// <summary>
/// Modbus over a TCP connection: Modbus TCP (MBAP header), or serial RTU frames carried by a serial-to-Ethernet converter.
/// Reads coils, discrete inputs, holding and input registers. Modbus has no discovery, and addresses are the zero-based
/// addresses of the protocol (register 40001 of a manual is address 0 of the holding table).
/// </summary>
public sealed class ModbusAdapter(TimeProvider? time = null) : IDeviceAdapter
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public AdapterDescriptor Descriptor { get; } = new("modbus-tcp", "Modbus TCP", "Modbus TCP", AdapterFamily.IndustrialProtocol, IntegrationMode.ProtocolConnectedDevice,
        SupportsDiscovery: false, SupportsIdentification: true, "1.0",
        "Reads coils, inputs and registers of PLCs, meters and controllers over Modbus TCP, or Modbus RTU through a serial-to-Ethernet converter. A direct serial port is not supported yet.");

    public ConfigurationValidation Validate(AdapterConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var reader = new SettingsReader(configuration.Settings);
        ModbusSettings.Read(reader, 502);
        return reader.Result;
    }

    public Task<IReadOnlyList<DiscoveredDevice>> DiscoverAsync(AdapterConfiguration scope, CancellationToken ct) =>
        throw new AdapterException(ErrorCategory.NotSupported, "modbus.discovery_not_supported", "Modbus has no discovery. Enter the address of the device.", transient: false, severity: ErrorSeverity.Info);

    public async Task<IDeviceConnection> ConnectAsync(AdapterConfiguration configuration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var settings = ModbusSettings.Read(new SettingsReader(configuration.Settings), 502);
        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(settings.Host, settings.Port, ct);
            return new ModbusConnection(client, settings, _time);
        }
        catch (Exception ex)
        {
            client.Dispose();
            if (ex is OperationCanceledException)
            {
                throw;
            }

            throw new AdapterException(ErrorCategory.Connection, "modbus.connect_failed", $"No connection to {settings.Host}:{settings.Port.ToString(CultureInfo.InvariantCulture)}.", ex.Message, inner: ex);
        }
    }
}

internal sealed class ModbusConnection(TcpClient client, ModbusSettings settings, TimeProvider time) : IDeviceConnection
{
    private readonly NetworkStream _stream = client.GetStream();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ushort _transaction;
    private long _pointErrors;
    private long _timeouts;
    private string? _lastPointError;

    public ConnectionState State { get; private set; } = ConnectionState.Connected;

    public async Task<DeviceIdentity> IdentifyAsync(CancellationToken ct)
    {
        if (settings.RtuFraming)
        {
            // The length of an identification answer cannot be known in advance on serial framing; it is not read there.
            return DeviceIdentity.Unknown;
        }

        try
        {
            var answer = await ExchangeAsync(ModbusCodec.IdentificationRequest(), 0, ct);
            return ModbusCodec.Identification(answer);
        }
        catch (ModbusDeviceException)
        {
            // Many devices do not implement the identification function; that is not a fault.
            return DeviceIdentity.Unknown;
        }
    }

    public async Task<ReadResult> ReadAsync(CancellationToken ct)
    {
        var readings = new List<SourceReading>(settings.Points.Count);
        foreach (var point in settings.Points)
        {
            var quantity = (ushort)ModbusCodec.Words(point.DataType);
            try
            {
                var answer = await ExchangeAsync(ModbusCodec.ReadRequest(point.Table, point.Address, quantity), ExpectedDataBytes(point.Table, quantity), ct);
                var value = ModbusCodec.Decode(ModbusCodec.ReadResponse(answer, point.Table, quantity), point.DataType, point.LowWordFirst);
                if (value.Number is { } number)
                {
                    number = number * point.Scale + point.Offset;
                    value = double.IsFinite(number) ? MetricValue.Of(number) : MetricValue.None(MetricDataType.Number);
                }

                readings.Add(value.HasValue
                    ? new SourceReading(point.Metric, value, point.Unit, time.GetUtcNow(), ReadingQuality.Good)
                    : new SourceReading(point.Metric, value, point.Unit, time.GetUtcNow(), ReadingQuality.Bad, "The register holds no finite number."));
            }
            catch (ModbusDeviceException ex)
            {
                // The device is reachable but refuses this point: the other points are still read, and this one has no value.
                _pointErrors++;
                _lastPointError = $"{point.Metric}: {ex.Error.Code}";
                var type = point.DataType == ModbusDataType.Bool ? MetricDataType.Boolean : MetricDataType.Number;
                readings.Add(new SourceReading(point.Metric, MetricValue.None(type), point.Unit, time.GetUtcNow(), ReadingQuality.Bad, $"{ex.Error.Code}: {ex.Error.Message}"));
            }
        }

        return new ReadResult(readings);
    }

    public Task<ConnectionDiagnostics> DiagnoseAsync(CancellationToken ct)
    {
        var details = new Dictionary<string, string>
        {
            ["endpoint"] = $"{settings.Host}:{settings.Port.ToString(CultureInfo.InvariantCulture)}",
            ["unitId"] = settings.UnitId.ToString(CultureInfo.InvariantCulture),
            ["framing"] = settings.RtuFraming ? "rtu-over-tcp" : "tcp",
            ["pointReadErrors"] = _pointErrors.ToString(CultureInfo.InvariantCulture),
            ["timeouts"] = _timeouts.ToString(CultureInfo.InvariantCulture),
        };
        if (_lastPointError is not null)
        {
            details["lastPointError"] = _lastPointError;
        }

        return Task.FromResult(new ConnectionDiagnostics(State, details));
    }

    public ValueTask DisposeAsync()
    {
        State = ConnectionState.Disconnected;
        client.Dispose();
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }

    private static int ExpectedDataBytes(ModbusTable table, ushort quantity) => table is ModbusTable.Coil or ModbusTable.Discrete ? (quantity + 7) / 8 : quantity * 2;

    /// <summary>Sends one request and returns the PDU of the answer. One request at a time: Modbus devices answer in order.</summary>
    private async Task<byte[]> ExchangeAsync(byte[] pdu, int expectedDataBytes, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(settings.Timeout);
        try
        {
            return settings.RtuFraming ? await ExchangeRtuAsync(pdu, expectedDataBytes, limit.Token) : await ExchangeTcpAsync(pdu, limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Bytes of a late answer may still arrive; the connection is opened again instead of guessing where the next message starts.
            _timeouts++;
            State = ConnectionState.Faulted;
            throw new AdapterException(ErrorCategory.Connection, "modbus.timeout", "The device did not answer in time.", $"No answer within {settings.Timeout.TotalMilliseconds:F0} ms.");
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            State = ConnectionState.Faulted;
            throw new AdapterException(ErrorCategory.Connection, "modbus.connection_lost", "The connection to the device was lost.", ex.Message, inner: ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<byte[]> ExchangeTcpAsync(byte[] pdu, CancellationToken ct)
    {
        var id = ++_transaction;
        var frame = new byte[7 + pdu.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame, id);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)(pdu.Length + 1));
        frame[6] = settings.UnitId;
        pdu.CopyTo(frame, 7);
        await _stream.WriteAsync(frame, ct);

        var header = new byte[7];
        while (true)
        {
            await _stream.ReadExactlyAsync(header, ct);
            var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
            if (BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2)) != 0 || length < 2 || length > 254)
            {
                State = ConnectionState.Faulted;
                throw new AdapterException(ErrorCategory.Connection, "modbus.malformed_header", "The device sent data that is not Modbus TCP.", Convert.ToHexString(header));
            }

            var answer = new byte[length - 1];
            await _stream.ReadExactlyAsync(answer, ct);
            if (BinaryPrimitives.ReadUInt16BigEndian(header) == id)
            {
                return answer;
            }
            // An answer to an earlier request that had timed out: skip it.
        }
    }

    private async Task<byte[]> ExchangeRtuAsync(byte[] pdu, int expectedDataBytes, CancellationToken ct)
    {
        var frame = new byte[pdu.Length + 3];
        frame[0] = settings.UnitId;
        pdu.CopyTo(frame, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(frame.Length - 2), ModbusCodec.Crc16(frame.AsSpan(0, frame.Length - 2)));
        await _stream.WriteAsync(frame, ct);

        // Address and function first: an exception answer is shorter than a normal one.
        var head = new byte[2];
        await _stream.ReadExactlyAsync(head, ct);
        var exception = (head[1] & 0x80) != 0;
        var rest = new byte[exception ? 3 : expectedDataBytes + 3];
        await _stream.ReadExactlyAsync(rest, ct);
        var whole = new byte[head.Length + rest.Length];
        head.CopyTo(whole, 0);
        rest.CopyTo(whole, 2);
        var crc = BinaryPrimitives.ReadUInt16LittleEndian(whole.AsSpan(whole.Length - 2));
        if (crc != ModbusCodec.Crc16(whole.AsSpan(0, whole.Length - 2)))
        {
            State = ConnectionState.Faulted;
            throw new AdapterException(ErrorCategory.Connection, "modbus.crc_mismatch", "The answer of the device was damaged on the line.", Convert.ToHexString(whole));
        }

        return whole[1..^2];
    }
}
