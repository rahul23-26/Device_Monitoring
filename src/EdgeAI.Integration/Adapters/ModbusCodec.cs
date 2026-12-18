using System.Buffers.Binary;
using System.Text;

namespace EdgeAI.Integration.Adapters;

public enum ModbusTable
{
    Coil = 1,
    Discrete = 2,
    Holding = 3,
    Input = 4,
}

public enum ModbusDataType
{
    Bool,
    UInt16,
    Int16,
    UInt32,
    Int32,
    Float32,
    Float64,
}

/// <summary>Builds and reads Modbus messages. No network code: the same bytes travel over TCP (MBAP header) and serial lines (address and CRC).</summary>
public static class ModbusCodec
{
    public const byte ReadDeviceIdentification = 0x2B;
    private const byte MeiDeviceIdentification = 0x0E;

    public static int Words(ModbusDataType type) => type switch
    {
        ModbusDataType.UInt32 or ModbusDataType.Int32 or ModbusDataType.Float32 => 2,
        ModbusDataType.Float64 => 4,
        _ => 1,
    };

    public static byte[] ReadRequest(ModbusTable table, ushort address, ushort quantity)
    {
        var pdu = new byte[5];
        pdu[0] = (byte)table;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3), quantity);
        return pdu;
    }

    public static byte[] IdentificationRequest() => [ReadDeviceIdentification, MeiDeviceIdentification, 0x01, 0x00];

    /// <summary>Checks the answer to a read request and returns its data bytes. A Modbus exception answer becomes an <see cref="AdapterException"/>.</summary>
    public static ReadOnlySpan<byte> ReadResponse(ReadOnlySpan<byte> pdu, ModbusTable table, ushort quantity)
    {
        ThrowIfException(pdu, (byte)table);
        var expected = table is ModbusTable.Coil or ModbusTable.Discrete ? (quantity + 7) / 8 : quantity * 2;
        if (pdu.Length < 2 || pdu[1] != expected || pdu.Length != expected + 2)
        {
            throw new AdapterException(ErrorCategory.Protocol, "modbus.malformed_response", "The device answered with a message of the wrong length.", $"Expected {expected} data bytes, received a PDU of {pdu.Length} bytes.");
        }

        return pdu[2..];
    }

    /// <summary>Vendor name, product code and revision from a "Read Device Identification" answer; null where the device sent none.</summary>
    public static DeviceIdentity Identification(ReadOnlySpan<byte> pdu)
    {
        ThrowIfException(pdu, ReadDeviceIdentification);
        if (pdu.Length < 7 || pdu[1] != MeiDeviceIdentification)
        {
            throw new AdapterException(ErrorCategory.Protocol, "modbus.malformed_response", "The device answered the identification request with an unexpected message.");
        }

        string? vendor = null, product = null, revision = null;
        var position = 7;
        for (var i = 0; i < pdu[6] && position + 2 <= pdu.Length; i++)
        {
            var id = pdu[position];
            var length = pdu[position + 1];
            if (position + 2 + length > pdu.Length)
            {
                break;
            }

            var text = Encoding.ASCII.GetString(pdu.Slice(position + 2, length)).Trim('\0', ' ');
            switch (id)
            {
                case 0: vendor = Text(text); break;
                case 1: product = Text(text); break;
                case 2: revision = Text(text); break;
                default: break;
            }

            position += 2 + length;
        }

        return new DeviceIdentity(vendor, product, null, revision);

        static string? Text(string value) => value.Length == 0 ? null : value;
    }

    public static void ThrowIfException(ReadOnlySpan<byte> pdu, byte function)
    {
        if (pdu.Length == 0)
        {
            throw new AdapterException(ErrorCategory.Protocol, "modbus.empty_response", "The device answered with an empty message.");
        }

        if (pdu[0] == (function | 0x80))
        {
            var code = pdu.Length > 1 ? pdu[1] : (byte)0;
            var (name, text, category) = code switch
            {
                1 => ("illegal_function", "The device does not support this kind of read.", ErrorCategory.Device),
                2 => ("illegal_data_address", "The device has no data at this address.", ErrorCategory.Configuration),
                3 => ("illegal_data_value", "The device rejected the number of values asked for.", ErrorCategory.Configuration),
                4 => ("server_device_failure", "The device reported an internal failure.", ErrorCategory.Device),
                5 => ("acknowledge", "The device accepted the request but needs more time.", ErrorCategory.Device),
                6 => ("server_device_busy", "The device is busy.", ErrorCategory.Device),
                8 => ("memory_parity_error", "The device reported a memory error.", ErrorCategory.Device),
                10 => ("gateway_path_unavailable", "The Modbus gateway has no path to the device.", ErrorCategory.Connection),
                11 => ("gateway_target_no_response", "The device behind the Modbus gateway did not answer.", ErrorCategory.Connection),
                _ => ("exception", "The device answered with an unknown Modbus exception.", ErrorCategory.Device),
            };
            throw new ModbusDeviceException(code, new AdapterException(category, $"modbus.{name}", text, $"Modbus exception code {code} for function {function}."));
        }

        if (pdu[0] != function)
        {
            throw new AdapterException(ErrorCategory.Protocol, "modbus.unexpected_function", "The device answered a different request.", $"Asked function {function}, answered {pdu[0]}.");
        }
    }

    /// <summary>Decodes a value. Bytes inside a 16-bit word are big-endian as the standard says; the order of the words differs between vendors.</summary>
    public static MetricValue Decode(ReadOnlySpan<byte> data, ModbusDataType type, bool lowWordFirst)
    {
        if (type == ModbusDataType.Bool)
        {
            return MetricValue.Of(data.Length > 1 ? (data[0] | data[1]) != 0 : (data[0] & 1) != 0);
        }

        Span<byte> ordered = stackalloc byte[Words(type) * 2];
        data[..ordered.Length].CopyTo(ordered);
        if (lowWordFirst)
        {
            for (int low = 0, high = ordered.Length - 2; low < high; low += 2, high -= 2)
            {
                (ordered[low], ordered[high]) = (ordered[high], ordered[low]);
                (ordered[low + 1], ordered[high + 1]) = (ordered[high + 1], ordered[low + 1]);
            }
        }

        return MetricValue.Of(type switch
        {
            ModbusDataType.UInt16 => BinaryPrimitives.ReadUInt16BigEndian(ordered),
            ModbusDataType.Int16 => BinaryPrimitives.ReadInt16BigEndian(ordered),
            ModbusDataType.UInt32 => BinaryPrimitives.ReadUInt32BigEndian(ordered),
            ModbusDataType.Int32 => BinaryPrimitives.ReadInt32BigEndian(ordered),
            ModbusDataType.Float32 => BinaryPrimitives.ReadSingleBigEndian(ordered),
            _ => BinaryPrimitives.ReadDoubleBigEndian(ordered),
        });
    }

    /// <summary>CRC-16 of a serial (RTU) frame; it is sent low byte first.</summary>
    public static ushort Crc16(ReadOnlySpan<byte> frame)
    {
        ushort crc = 0xFFFF;
        foreach (var b in frame)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
            }
        }

        return crc;
    }
}

/// <summary>The device answered, but with a Modbus exception. The connection is fine; the point that was read is not.</summary>
public sealed class ModbusDeviceException : Exception
{
    public ModbusDeviceException(byte code, AdapterException error) : base(error?.Message, error)
    {
        Code = code;
        Error = error ?? throw new ArgumentNullException(nameof(error));
    }

    public ModbusDeviceException() : this(0, new AdapterException())
    {
    }

    public ModbusDeviceException(string message) : this(0, new AdapterException(message))
    {
    }

    public ModbusDeviceException(string message, Exception innerException) : this(0, new AdapterException(message, innerException))
    {
    }

    public byte Code { get; }
    public AdapterException Error { get; }
}
