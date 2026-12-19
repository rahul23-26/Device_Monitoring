using System.Buffers.Binary;
using System.Text;

namespace EdgeAI.Shared.Training;

/// <summary>
/// Hand-encodes an ONNX ModelProto (protobuf wire format, no library) for a dense auto-encoder:
/// input[N,F] -> MatMul W1[F,H] -> Add b1 -> Relu -> MatMul W2[H,F] -> Add b2 -> Sub input -> Mul self -> ReduceMean(axis 1) -> output[N,1].
/// Output is the per-sample mean squared reconstruction error ("anomaly score"). Opset 13, IR 8.
/// </summary>
public sealed class OnnxModelBuilder
{
    public int Features { get; init; } = 16;
    public int Hidden { get; init; } = 8;
    public int Seed { get; init; } = 42;
    public string InputName { get; init; } = "input";
    public string OutputName { get; init; } = "reconstruction_error";
    public string ProducerName { get; init; } = "edgeai-modelforge";
    /// <summary>Multiplies the decoder weights so every sample reconstructs badly (the "faulty" demo model).</summary>
    public float DecoderGain { get; init; } = 1f;
    /// <summary>Constant added to every reconstructed feature; a non-zero value shifts every reconstruction so the error floor is bias^2 (faulty model).</summary>
    public float DecoderBias { get; init; }
    /// <summary>Trained weights (edgeai-modelforge train). When set, the random demo weights are not used and the graph starts with
    /// standardisation nodes (input - mean) / scale so the score is the reconstruction error in z-units.</summary>
    public AutoencoderWeights? Weights { get; init; }

    public byte[] Build()
    {
        if (Weights is { } trained)
        {
            return Encode(trained.W1, trained.B1, trained.W2, trained.B2, trained.Mean.Length, trained.Hidden, trained.Mean, trained.Scale,
                $"Linear auto-encoder {trained.Mean.Length}->{trained.Hidden}->{trained.Mean.Length} trained on real samples (PCA); input standardised; output = per-sample MSE in z-units.");
        }

        var rnd = new Random(Seed);
        // Encoder/decoder initialised as a scaled pseudo-inverse pair so normal (near-zero) inputs reconstruct well.
        var w1 = new float[Features * Hidden];
        var w2 = new float[Hidden * Features];
        for (var f = 0; f < Features; f++)
        {
            for (var h = 0; h < Hidden; h++)
            {
                var v = (float)((rnd.NextDouble() - 0.5) * 0.5);
                w1[(f * Hidden) + h] = v;
                w2[(h * Features) + f] = v * 2f * DecoderGain;
            }
        }

        var b1 = new float[Hidden];
        var b2 = Enumerable.Repeat(DecoderBias, Features).ToArray();
        return Encode(w1, b1, w2, b2, Features, Hidden, null, null,
            $"Dense auto-encoder {Features}->{Hidden}->{Features}; output = per-sample MSE. Seed {Seed}, decoder gain {DecoderGain}, decoder bias {DecoderBias}.");
    }

    private byte[] Encode(float[] w1, float[] b1, float[] w2, float[] b2, int features, int hidden, float[]? mean, float[]? scale, string description)
    {
        var normalised = mean is not null && scale is not null;
        var reference = normalised ? "z" : InputName;
        var graph = new ProtoWriter();
        graph.String(2, "autoencoder");
        if (normalised)
        {
            graph.Message(1, Node([InputName, "mean"], ["centered"], "Sub", "norm_center"));
            graph.Message(1, Node(["centered", "scale"], ["z"], "Div", "norm_scale"));
        }

        graph.Message(1, Node([reference, "W1"], ["h_lin"], "MatMul", "enc_matmul"));
        graph.Message(1, Node(["h_lin", "b1"], ["h_pre"], "Add", "enc_bias"));
        graph.Message(1, Node(["h_pre"], ["h"], "Relu", "enc_relu"));
        graph.Message(1, Node(["h", "W2"], ["x_lin"], "MatMul", "dec_matmul"));
        graph.Message(1, Node(["x_lin", "b2"], ["x_hat"], "Add", "dec_bias"));
        graph.Message(1, Node(["x_hat", reference], ["diff"], "Sub", "residual"));
        graph.Message(1, Node(["diff", "diff"], ["sq"], "Mul", "square"));
        graph.Message(1, Node(["sq"], [OutputName], "ReduceMean", "mse", w =>
        {
            w.Message(5, Attr("axes", ints: [1]));
            w.Message(5, Attr("keepdims", i: 1));
        }));
        graph.Message(5, Tensor("W1", [features, hidden], w1));
        graph.Message(5, Tensor("b1", [hidden], b1));
        graph.Message(5, Tensor("W2", [hidden, features], w2));
        graph.Message(5, Tensor("b2", [features], b2));
        if (normalised)
        {
            graph.Message(5, Tensor("mean", [features], mean!));
            graph.Message(5, Tensor("scale", [features], scale!));
        }

        graph.Message(11, ValueInfo(InputName, features));
        graph.Message(12, ValueInfo(OutputName, 1));

        var model = new ProtoWriter();
        model.Varint(1, 8); // ir_version
        model.String(2, ProducerName);
        model.String(3, "0.1");
        model.String(6, description);
        model.Message(7, graph);
        var opset = new ProtoWriter();
        opset.String(1, string.Empty);
        opset.Varint(2, 13);
        model.Message(8, opset);
        return model.ToArray();
    }

    private static ProtoWriter Node(string[] inputs, string[] outputs, string opType, string name, Action<ProtoWriter>? attributes = null)
    {
        var w = new ProtoWriter();
        foreach (var i in inputs)
        {
            w.String(1, i);
        }

        foreach (var o in outputs)
        {
            w.String(2, o);
        }

        w.String(3, name);
        w.String(4, opType);
        attributes?.Invoke(w);
        return w;
    }

    private static ProtoWriter Attr(string name, long? i = null, long[]? ints = null)
    {
        var w = new ProtoWriter();
        w.String(1, name);
        if (i is { } value)
        {
            w.Varint(3, value);
            w.Varint(20, 2); // INT
        }

        if (ints is not null)
        {
            foreach (var v in ints)
            {
                w.Varint(8, v);
            }

            w.Varint(20, 7); // INTS
        }

        return w;
    }

    private static ProtoWriter Tensor(string name, long[] dims, float[] data)
    {
        var w = new ProtoWriter();
        foreach (var d in dims)
        {
            w.Varint(1, d);
        }

        w.Varint(2, 1); // FLOAT
        w.String(8, name);
        var raw = new byte[data.Length * 4];
        for (var i = 0; i < data.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(raw.AsSpan(i * 4), data[i]);
        }

        w.Bytes(9, raw);
        return w;
    }

    private static ProtoWriter ValueInfo(string name, int width)
    {
        var dimN = new ProtoWriter();
        dimN.String(2, "N");
        var dimW = new ProtoWriter();
        dimW.Varint(1, width);
        var shape = new ProtoWriter();
        shape.Message(1, dimN);
        shape.Message(1, dimW);
        var tensor = new ProtoWriter();
        tensor.Varint(1, 1); // elem_type FLOAT
        tensor.Message(2, shape);
        var type = new ProtoWriter();
        type.Message(1, tensor);
        var w = new ProtoWriter();
        w.String(1, name);
        w.Message(2, type);
        return w;
    }

    /// <summary>Minimal protobuf encoder: varint (wire type 0) and length-delimited (wire type 2) fields.</summary>
    private sealed class ProtoWriter : IDisposable
    {
        private readonly MemoryStream _buffer = new();

        public void Varint(int field, long value)
        {
            WriteVarint((ulong)(field << 3));
            WriteVarint((ulong)value);
        }

        public void String(int field, string value) => Bytes(field, Encoding.UTF8.GetBytes(value));

        public void Bytes(int field, byte[] value)
        {
            WriteVarint((ulong)((field << 3) | 2));
            WriteVarint((ulong)value.Length);
            _buffer.Write(value);
        }

        public void Message(int field, ProtoWriter inner) => Bytes(field, inner.ToArray());

        public byte[] ToArray() => _buffer.ToArray();

        public void Dispose() => _buffer.Dispose();

        private void WriteVarint(ulong value)
        {
            while (value >= 0x80)
            {
                _buffer.WriteByte((byte)(value | 0x80));
                value >>= 7;
            }

            _buffer.WriteByte((byte)value);
        }
    }
}
