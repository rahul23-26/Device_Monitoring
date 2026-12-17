namespace EdgeAI.TestSupport;

/// <summary>Minimal but structurally valid model files for tests (no real weights; never used for inference).</summary>
public static class SyntheticModels
{
    /// <summary>ONNX ModelProto: ir_version=9, producer_name, a graph with one Relu node, opset 17, plus a doc_string of the requested size.</summary>
    public static byte[] Onnx(int padding = 64)
    {
        var graph = new List<byte> { 0x12, 0x01, (byte)'g', 0x0A, 0x06, 0x22, 0x04, (byte)'R', (byte)'e', (byte)'l', (byte)'u' };
        var bytes = new List<byte> { 0x08, 0x09, 0x12, 0x04, (byte)'t', (byte)'e', (byte)'s', (byte)'t' };
        bytes.Add(0x32); // field 6 doc_string
        bytes.AddRange(Varint(padding));
        bytes.AddRange(Enumerable.Repeat((byte)'x', padding));
        bytes.Add(0x3A); // field 7 graph
        bytes.AddRange(Varint(graph.Count));
        bytes.AddRange(graph);
        bytes.AddRange([0x42, 0x02, 0x10, 0x11]); // field 8 opset_import { version = 17 }
        return [.. bytes];
    }

    /// <summary>TFLite FlatBuffer header: root offset 16, file identifier TFL3, zero payload.</summary>
    public static byte[] Tflite(int size = 64)
    {
        var bytes = new byte[Math.Max(size, 24)];
        bytes[0] = 16;
        bytes[4] = (byte)'T';
        bytes[5] = (byte)'F';
        bytes[6] = (byte)'L';
        bytes[7] = (byte)'3';
        return bytes;
    }

    public const string InputSpec = """[{"name":"input","dtype":"float32","shape":[-1,16]}]""";
    public const string OutputSpec = """[{"name":"reconstruction_error","dtype":"float32","shape":[-1,1]}]""";
    public const string BaselineStats = """{"f0":{"mean":0.0,"std":1.0,"min":-3.0,"max":3.0,"histogramEdges":[-3,-1.5,0,1.5,3],"histogramCounts":[100,400,400,100]}}""";

    public static readonly Guid GatewayX64ClassId = Guid.Parse("c0000000-0000-7000-8000-000000000001");
    public static readonly Guid GatewayArm64ClassId = Guid.Parse("c0000000-0000-7000-8000-000000000002");

    private static IEnumerable<byte> Varint(int value)
    {
        var v = (uint)value;
        while (v >= 0x80)
        {
            yield return (byte)(v | 0x80);
            v >>= 7;
        }

        yield return (byte)v;
    }
}
