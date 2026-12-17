using EdgeAI.Domain.Enums;

namespace EdgeAI.Application.Models;

public sealed record FileInspection(bool IsValid, ModelFormat? Format, string Detail);

/// <summary>
/// Content validation of uploaded model files, independent of the file name: a renamed text file is rejected.
/// ONNX: a protobuf ModelProto whose top-level fields are all known and that contains a graph (field 7).
/// TFLite: a FlatBuffer whose file identifier at offset 4 is "TFL3" and whose root offset lies inside the file.
/// </summary>
public static class ModelFileInspector
{
    private const int MaxHeaderBytes = 1024 * 1024;

    // ModelProto field numbers -> wire type (0 = varint, 2 = length-delimited).
    private static readonly IReadOnlyDictionary<int, int> OnnxModelProtoFields = new Dictionary<int, int>
    {
        [1] = 0, [2] = 2, [3] = 2, [4] = 2, [5] = 0, [6] = 2, [7] = 2, [8] = 2, [14] = 2, [20] = 2, [25] = 2,
    };

    public static FileInspection Inspect(ReadOnlySpan<byte> head, long totalLength, ModelFormat? expected)
    {
        if (totalLength < 16)
        {
            return new FileInspection(false, null, "File is too small to be a model.");
        }

        var tflite = IsTflite(head, totalLength);
        if (tflite)
        {
            return expected is null or ModelFormat.Tflite
                ? new FileInspection(true, ModelFormat.Tflite, "TFLite FlatBuffer (TFL3) detected.")
                : new FileInspection(false, ModelFormat.Tflite, $"File content is TFLite but {expected} was declared.");
        }

        var (isOnnx, onnxDetail) = IsOnnx(head, totalLength);
        if (isOnnx)
        {
            return expected is null or ModelFormat.Onnx
                ? new FileInspection(true, ModelFormat.Onnx, onnxDetail)
                : new FileInspection(false, ModelFormat.Onnx, $"File content is ONNX but {expected} was declared.");
        }

        return new FileInspection(false, null, "File content is neither an ONNX ModelProto nor a TFLite FlatBuffer: " + onnxDetail);
    }

    /// <summary>Bytes needed from the start of the file for inspection.</summary>
    public static int HeaderBytesToRead => MaxHeaderBytes;

    private static bool IsTflite(ReadOnlySpan<byte> head, long totalLength)
    {
        if (head.Length < 8 || head[4] != (byte)'T' || head[5] != (byte)'F' || head[6] != (byte)'L' || head[7] != (byte)'3')
        {
            return false;
        }

        var rootOffset = BitConverter.ToUInt32(head[..4]);
        return rootOffset >= 8 && rootOffset < totalLength;
    }

    private static (bool, string) IsOnnx(ReadOnlySpan<byte> head, long totalLength)
    {
        // Walk top-level fields. We only have the first MaxHeaderBytes; the graph is usually the large last field,
        // so we stop once the graph field is seen or the header is exhausted.
        var pos = 0;
        var seenGraph = false;
        long irVersion = -1;
        var fields = 0;
        while (pos < head.Length)
        {
            if (!TryReadVarint(head, ref pos, out var tag))
            {
                break;
            }

            var fieldNumber = (int)(tag >> 3);
            var wireType = (int)(tag & 7);
            if (!OnnxModelProtoFields.TryGetValue(fieldNumber, out var expectedWire) || wireType != expectedWire)
            {
                return (false, $"unexpected protobuf field {fieldNumber} (wire type {wireType}) at offset {pos}.");
            }

            fields++;
            if (wireType == 0)
            {
                if (!TryReadVarint(head, ref pos, out var value))
                {
                    break;
                }

                if (fieldNumber == 1)
                {
                    irVersion = (long)value;
                }

                continue;
            }

            if (!TryReadVarint(head, ref pos, out var length))
            {
                break;
            }

            if (pos + (long)length > totalLength)
            {
                return (false, $"protobuf field {fieldNumber} claims {length} bytes beyond the end of the file.");
            }

            if (fieldNumber == 7)
            {
                seenGraph = true;
                if (length == 0)
                {
                    return (false, "ONNX graph is empty.");
                }
            }

            pos += (int)Math.Min(length, (ulong)(head.Length - pos));
            if (seenGraph && (long)length > head.Length)
            {
                break; // graph extends past the inspected header; that is fine.
            }
        }

        if (irVersion < 1 || irVersion > 20)
        {
            return (false, irVersion < 0 ? "ir_version (field 1) is missing." : $"ir_version {irVersion} is out of range.");
        }

        return seenGraph
            ? (true, $"ONNX ModelProto (ir_version {irVersion}, {fields} top-level fields).")
            : (false, "ONNX graph (field 7) was not found in the first 1 MiB.");
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int pos, out ulong value)
    {
        value = 0;
        var shift = 0;
        while (pos < data.Length && shift <= 63)
        {
            var b = data[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return true;
            }

            shift += 7;
        }

        return false;
    }
}
