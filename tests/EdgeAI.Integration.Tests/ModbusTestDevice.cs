using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using EdgeAI.Integration.Adapters;

namespace EdgeAI.Integration.Tests;

/// <summary>A Modbus device for tests: a TCP listener that answers reads from its own register tables like a PLC would.</summary>
internal sealed class ModbusTestDevice : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public Dictionary<ushort, ushort> Holding { get; } = [];
    public Dictionary<ushort, ushort> Input { get; } = [];
    public Dictionary<ushort, bool> Coils { get; } = [];
    public string? Vendor { get; set; }
    public bool Rtu { get; init; }
    /// <summary>The device accepts the connection but never answers.</summary>
    public bool Silent { get; set; }
    public int Requests { get; private set; }

    public ModbusTestDevice()
    {
        _listener.Start();
        _loop = Task.Run(AcceptAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public string Settings(string points, int timeoutMs = 2000) =>
        $$"""{ "host": "127.0.0.1", "port": {{Port}}, "unitId": 7, "framing": "{{(Rtu ? "rtu-over-tcp" : "tcp")}}", "timeoutMs": {{timeoutMs}}, "points": [{{points}}] }""";

    private async Task AcceptAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (Exception)
        {
            // Listener stopped.
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var owned = client;
        var stream = client.GetStream();
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                byte[] pdu;
                ushort transaction = 0;
                byte unit;
                if (Rtu)
                {
                    var frame = new byte[8];
                    await stream.ReadExactlyAsync(frame, _stop.Token);
                    unit = frame[0];
                    pdu = frame[1..6];
                }
                else
                {
                    var header = new byte[7];
                    await stream.ReadExactlyAsync(header, _stop.Token);
                    transaction = BinaryPrimitives.ReadUInt16BigEndian(header);
                    unit = header[6];
                    pdu = new byte[BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4)) - 1];
                    await stream.ReadExactlyAsync(pdu, _stop.Token);
                }

                Requests++;
                if (Silent)
                {
                    continue;
                }

                var answer = Answer(pdu);
                if (Rtu)
                {
                    var frame = new byte[answer.Length + 3];
                    frame[0] = unit;
                    answer.CopyTo(frame, 1);
                    BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(frame.Length - 2), ModbusCodec.Crc16(frame.AsSpan(0, frame.Length - 2)));
                    await stream.WriteAsync(frame, _stop.Token);
                }
                else
                {
                    var frame = new byte[7 + answer.Length];
                    BinaryPrimitives.WriteUInt16BigEndian(frame, transaction);
                    BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)(answer.Length + 1));
                    frame[6] = unit;
                    answer.CopyTo(frame, 7);
                    await stream.WriteAsync(frame, _stop.Token);
                }
            }
        }
        catch (Exception)
        {
            // Client went away.
        }
    }

    private byte[] Answer(byte[] pdu)
    {
        var function = pdu[0];
        if (function == 0x2B)
        {
            if (Vendor is null)
            {
                return [0xAB, 0x01];
            }

            var vendor = Encoding.ASCII.GetBytes(Vendor);
            var product = Encoding.ASCII.GetBytes("PLC-200");
            var revision = Encoding.ASCII.GetBytes("2.4.1");
            return [0x2B, 0x0E, 0x01, 0x01, 0x00, 0x00, 0x03, 0x00, (byte)vendor.Length, .. vendor, 0x01, (byte)product.Length, .. product, 0x02, (byte)revision.Length, .. revision];
        }

        var address = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1));
        var quantity = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3));
        if (function is 3 or 4)
        {
            var table = function == 3 ? Holding : Input;
            var data = new byte[quantity * 2];
            for (var i = 0; i < quantity; i++)
            {
                if (!table.TryGetValue((ushort)(address + i), out var word))
                {
                    return [(byte)(function | 0x80), 0x02];
                }

                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i * 2), word);
            }

            return [function, (byte)data.Length, .. data];
        }

        if (function is 1 or 2)
        {
            return Coils.TryGetValue(address, out var on) ? [function, 0x01, (byte)(on ? 1 : 0)] : [(byte)(function | 0x80), 0x02];
        }

        return [(byte)(function | 0x80), 0x01];
    }

    public void SetFloat(ushort address, float value, bool lowWordFirst = false)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteSingleBigEndian(bytes, value);
        var high = BinaryPrimitives.ReadUInt16BigEndian(bytes);
        var low = BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]);
        Holding[address] = lowWordFirst ? low : high;
        Holding[(ushort)(address + 1)] = lowWordFirst ? high : low;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try
        {
            await _loop;
        }
        catch (Exception)
        {
            // Stopped.
        }

        _stop.Dispose();
    }
}
