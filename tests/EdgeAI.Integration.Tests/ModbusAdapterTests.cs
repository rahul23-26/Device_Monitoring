using EdgeAI.Integration.Adapters;

namespace EdgeAI.Integration.Tests;

public class ModbusAdapterTests
{
    private static readonly ModbusAdapter Adapter = new();

    [Fact]
    public void Crc16_matches_the_reference_frame_of_the_specification()
    {
        // 01 03 00 00 00 0A -> CRC C5 CD on the wire (low byte first).
        Assert.Equal(0xCDC5, ModbusCodec.Crc16([0x01, 0x03, 0x00, 0x00, 0x00, 0x0A]));
    }

    [Fact]
    public void Decode_respects_sign_and_word_order()
    {
        Assert.Equal(-2, ModbusCodec.Decode([0xFF, 0xFE], ModbusDataType.Int16, false).Number);
        Assert.Equal(65534, ModbusCodec.Decode([0xFF, 0xFE], ModbusDataType.UInt16, false).Number);
        Assert.Equal(123.5, ModbusCodec.Decode([0x42, 0xF7, 0x00, 0x00], ModbusDataType.Float32, false).Number);
        Assert.Equal(123.5, ModbusCodec.Decode([0x00, 0x00, 0x42, 0xF7], ModbusDataType.Float32, true).Number);
        Assert.Equal(70000, ModbusCodec.Decode([0x00, 0x01, 0x11, 0x70], ModbusDataType.UInt32, false).Number);
    }

    [Fact]
    public async Task Reads_registers_coils_and_floats_from_a_device()
    {
        await using var device = new ModbusTestDevice();
        device.Holding[10] = 215;
        device.Input[3] = 0xFFFE;
        device.Coils[1] = true;
        device.SetFloat(20, 3.25f, lowWordFirst: true);
        var config = AdapterConfiguration.Parse(device.Settings("""
            { "metric": "temperature", "address": 10, "scale": 0.1, "unit": "C" },
            { "metric": "offset", "table": "input", "address": 3, "dataType": "int16" },
            { "metric": "running", "table": "coil", "address": 1 },
            { "metric": "pressure", "address": 20, "dataType": "float32", "wordOrder": "little", "unit": "bar" }
            """));
        Assert.True(Adapter.Validate(config).IsValid);

        await using var connection = await Adapter.ConnectAsync(config, CancellationToken.None);
        var result = await connection.ReadAsync(CancellationToken.None);

        Assert.All(result.Readings, r => Assert.Equal(ReadingQuality.Good, r.Quality));
        Assert.Equal(21.5, result.Readings[0].Value.Number!.Value, 6);
        Assert.Equal("C", result.Readings[0].Unit);
        Assert.Equal(-2, result.Readings[1].Value.Number);
        Assert.True(result.Readings[2].Value.Flag);
        Assert.Equal(3.25, result.Readings[3].Value.Number);
    }

    [Fact]
    public async Task A_point_the_device_refuses_has_no_value_and_the_others_are_still_read()
    {
        await using var device = new ModbusTestDevice();
        device.Holding[1] = 42;
        var config = AdapterConfiguration.Parse(device.Settings("""{ "metric": "missing", "address": 900 }, { "metric": "present", "address": 1 }"""));

        await using var connection = await Adapter.ConnectAsync(config, CancellationToken.None);
        var result = await connection.ReadAsync(CancellationToken.None);

        Assert.Equal(ReadingQuality.Bad, result.Readings[0].Quality);
        Assert.False(result.Readings[0].Value.HasValue);
        Assert.Contains("modbus.illegal_data_address", result.Readings[0].Detail, StringComparison.Ordinal);
        Assert.Equal(42, result.Readings[1].Value.Number);
        var diagnostics = await connection.DiagnoseAsync(CancellationToken.None);
        Assert.Equal("1", diagnostics.Details["pointReadErrors"]);
    }

    [Fact]
    public async Task Identification_is_read_when_the_device_offers_it_and_unknown_otherwise()
    {
        await using var device = new ModbusTestDevice { Vendor = "Acme Controls" };
        var config = AdapterConfiguration.Parse(device.Settings("""{ "metric": "a", "address": 1 }"""));
        await using (var connection = await Adapter.ConnectAsync(config, CancellationToken.None))
        {
            var identity = await connection.IdentifyAsync(CancellationToken.None);
            Assert.Equal(new DeviceIdentity("Acme Controls", "PLC-200", null, "2.4.1"), identity);
        }

        device.Vendor = null;
        await using var second = await Adapter.ConnectAsync(config, CancellationToken.None);
        Assert.Equal(DeviceIdentity.Unknown, await second.IdentifyAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Serial_framing_through_a_converter_is_read_with_crc()
    {
        await using var device = new ModbusTestDevice { Rtu = true };
        device.Holding[5] = 1234;
        var config = AdapterConfiguration.Parse(device.Settings("""{ "metric": "speed", "address": 5 }, { "metric": "none", "address": 77 }"""));

        await using var connection = await Adapter.ConnectAsync(config, CancellationToken.None);
        var result = await connection.ReadAsync(CancellationToken.None);

        Assert.Equal(1234, result.Readings[0].Value.Number);
        Assert.Equal(ReadingQuality.Bad, result.Readings[1].Quality);
    }

    [Fact]
    public async Task A_device_that_does_not_answer_gives_a_timeout_not_a_value()
    {
        await using var device = new ModbusTestDevice { Silent = true };
        var config = AdapterConfiguration.Parse(device.Settings("""{ "metric": "a", "address": 1 }""", timeoutMs: 200));

        await using var connection = await Adapter.ConnectAsync(config, CancellationToken.None);
        var error = await Assert.ThrowsAsync<AdapterException>(() => connection.ReadAsync(CancellationToken.None));

        Assert.Equal("modbus.timeout", error.Code);
        Assert.Equal(ConnectionState.Faulted, connection.State);
    }

    [Fact]
    public async Task An_unreachable_device_is_a_connection_error()
    {
        int port;
        await using (var device = new ModbusTestDevice())
        {
            port = device.Port;
        }

        var config = AdapterConfiguration.Parse($$"""{ "host": "127.0.0.1", "port": {{port}}, "points": [{ "metric": "a", "address": 1 }] }""");
        var error = await Assert.ThrowsAsync<AdapterException>(() => Adapter.ConnectAsync(config, CancellationToken.None));
        Assert.Equal(ErrorCategory.Connection, error.Category);
        Assert.True(error.Transient);
    }

    [Fact]
    public void Validation_lists_every_problem_of_the_settings()
    {
        var config = AdapterConfiguration.Parse("""
            { "port": 70000, "points": [
              { "metric": "a", "table": "tag", "address": 1 },
              { "metric": "a", "table": "coil", "address": 2, "dataType": "float32" },
              { "address": 65535, "dataType": "float32" } ] }
            """);
        var problems = Adapter.Validate(config).Problems.Select(p => p.Field).ToList();

        Assert.Contains("host", problems);
        Assert.Contains("port", problems);
        Assert.Contains("points[0].table", problems);
        Assert.Contains("points[1].dataType", problems);
        Assert.Contains("points[2].metric", problems);
        Assert.Contains("points[2].address", problems);
        Assert.Contains("points", problems);
    }

    [Fact]
    public async Task Discovery_is_refused_because_modbus_has_none()
    {
        Assert.False(Adapter.Descriptor.SupportsDiscovery);
        var error = await Assert.ThrowsAsync<AdapterException>(() => Adapter.DiscoverAsync(AdapterConfiguration.Parse("{}"), CancellationToken.None));
        Assert.Equal(ErrorCategory.NotSupported, error.Category);
    }
}
