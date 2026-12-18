using System.Text;

namespace EdgeAI.Application.Models;

public sealed record OnnxOpset(string Domain, long Version);

/// <summary>A declared input or output. A dimension is a number, a symbol such as "batch", or unknown; <see cref="Shape"/> is null when the model declares no shape.</summary>
public sealed record OnnxValue(string Name, string ElementType, IReadOnlyList<OnnxDimension>? Shape, string Kind);

public sealed record OnnxDimension(long? Value, string? Symbol)
{
    public override string ToString() => Value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? Symbol ?? "?";
}

public sealed record OnnxOperator(string Domain, string Type, int Count);

public sealed record OnnxInitializer(string Name, string ElementType, IReadOnlyList<long> Dimensions, string? ExternalFile);

/// <summary>What an ONNX file really contains, read from the file itself. Nothing here is assumed or filled in.</summary>
public sealed record OnnxModelInfo(
    long IrVersion,
    string? ProducerName,
    string? ProducerVersion,
    string? Domain,
    long? ModelVersion,
    string? Description,
    string? GraphName,
    IReadOnlyList<OnnxOpset> Opsets,
    IReadOnlyList<OnnxValue> Inputs,
    IReadOnlyList<OnnxValue> Outputs,
    IReadOnlyList<OnnxOperator> Operators,
    int NodeCount,
    int SubgraphCount,
    int FunctionCount,
    int InitializerCount,
    long InitializerElements,
    IReadOnlyList<OnnxInitializer> Initializers,
    IReadOnlyList<string> ExternalFiles,
    IReadOnlyDictionary<string, string> Metadata);

public sealed class OnnxFormatException : Exception
{
    public OnnxFormatException()
    {
    }

    public OnnxFormatException(string message) : base(message)
    {
    }

    public OnnxFormatException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Reads the structure of an ONNX model (a protobuf ModelProto) without a runtime and without loading the weights: tensor data is
/// skipped in the stream, so a model of several hundred megabytes is inspected in little memory. Throws
/// <see cref="OnnxFormatException"/> for a file that is not a well-formed model with a graph.
/// </summary>
public static class OnnxModelReader
{
    /// <summary>Initializers are counted in full; only this many are listed by name.</summary>
    public const int MaxListedInitializers = 500;
    private const int MaxTextBytes = 1024 * 1024;
    private const int MaxDepth = 32;

    private static readonly string[] ElementTypes =
        ["undefined", "float32", "uint8", "int8", "uint16", "int16", "int32", "int64", "string", "bool", "float16", "float64", "uint32", "uint64", "complex64", "complex128", "bfloat16",
         "float8e4m3fn", "float8e4m3fnuz", "float8e5m2", "float8e5m2fnuz", "uint4", "int4", "float4e2m1"];

    public static string ElementTypeName(long code) => code >= 0 && code < ElementTypes.Length ? ElementTypes[code] : $"type{code}";

    public static OnnxModelInfo Read(Stream model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (!model.CanSeek)
        {
            throw new ArgumentException("A seekable stream is needed, because tensor data is skipped.", nameof(model));
        }

        var state = new State();
        try
        {
            var reader = new Proto(model, model.Length);
            while (reader.Next(out var field, out var wire))
            {
                switch (field)
                {
                    case 1 when wire == 0: state.IrVersion = reader.Varint(); break;
                    case 2 when wire == 2: state.ProducerName = reader.Text(); break;
                    case 3 when wire == 2: state.ProducerVersion = reader.Text(); break;
                    case 4 when wire == 2: state.Domain = reader.Text(); break;
                    case 5 when wire == 0: state.ModelVersion = reader.Varint(); break;
                    case 6 when wire == 2: state.Description = reader.Text(); break;
                    case 7 when wire == 2: state.HasGraph = true; Graph(reader.Sub(), state, top: true, depth: 0); break;
                    case 8 when wire == 2: state.Opsets.Add(Opset(reader.Sub())); break;
                    case 14 when wire == 2: var (key, value) = Entry(reader.Sub()); state.Metadata[key] = value; break;
                    case 25 when wire == 2: state.Functions++; reader.Skip(wire); break;
                    default: reader.Skip(wire); break;
                }
            }
        }
        catch (EndOfStreamException ex)
        {
            throw new OnnxFormatException("The file ends in the middle of the model.", ex);
        }

        if (state.IrVersion < 1)
        {
            throw new OnnxFormatException("The file has no ir_version; it is not an ONNX model.");
        }

        if (!state.HasGraph)
        {
            throw new OnnxFormatException("The model has no graph.");
        }

        if (state.Outputs.Count == 0)
        {
            throw new OnnxFormatException("The model declares no output.");
        }

        // Up to IR version 3 the weights are also listed as graph inputs; they are not inputs a caller supplies.
        var inputs = state.Inputs.Where(i => !state.InitializerNames.Contains(i.Name)).ToList();
        return new OnnxModelInfo(state.IrVersion, Empty(state.ProducerName), Empty(state.ProducerVersion), Empty(state.Domain), state.ModelVersion, Empty(state.Description), Empty(state.GraphName),
            state.Opsets, inputs, state.Outputs,
            [.. state.Operators.Select(o => new OnnxOperator(o.Key.Domain, o.Key.Type, o.Value)).OrderBy(o => o.Domain, StringComparer.Ordinal).ThenBy(o => o.Type, StringComparer.Ordinal)],
            state.Nodes, state.Subgraphs, state.Functions, state.InitializerNames.Count, state.Elements, state.Initializers,
            [.. state.ExternalFiles.Order(StringComparer.Ordinal)], state.Metadata);

        static string? Empty(string? text) => string.IsNullOrEmpty(text) ? null : text;
    }

    private sealed class State
    {
        public long IrVersion;
        public string? ProducerName, ProducerVersion, Domain, Description, GraphName;
        public long? ModelVersion;
        public bool HasGraph;
        public int Nodes, Subgraphs, Functions;
        public long Elements;
        public List<OnnxOpset> Opsets { get; } = [];
        public List<OnnxValue> Inputs { get; } = [];
        public List<OnnxValue> Outputs { get; } = [];
        public Dictionary<(string Domain, string Type), int> Operators { get; } = [];
        public HashSet<string> InitializerNames { get; } = new(StringComparer.Ordinal);
        public List<OnnxInitializer> Initializers { get; } = [];
        public HashSet<string> ExternalFiles { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Metadata { get; } = new(StringComparer.Ordinal);
    }

    private static void Graph(Proto reader, State state, bool top, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new OnnxFormatException("The model nests graphs too deeply.");
        }

        if (!top)
        {
            state.Subgraphs++;
        }

        while (reader.Next(out var field, out var wire))
        {
            switch (field)
            {
                case 1 when wire == 2: Node(reader.Sub(), state, depth); break;
                case 2 when wire == 2 && top: state.GraphName = reader.Text(); break;
                case 5 when wire == 2: Initializer(reader.Sub(), state, top); break;
                case 11 when wire == 2 && top: state.Inputs.Add(Value(reader.Sub())); break;
                case 12 when wire == 2 && top: state.Outputs.Add(Value(reader.Sub())); break;
                default: reader.Skip(wire); break;
            }
        }
    }

    private static void Node(Proto reader, State state, int depth)
    {
        string type = "", domain = "";
        while (reader.Next(out var field, out var wire))
        {
            switch (field)
            {
                case 4 when wire == 2: type = reader.Text(); break;
                case 7 when wire == 2: domain = reader.Text(); break;
                case 5 when wire == 2: Attribute(reader.Sub(), state, depth); break;
                default: reader.Skip(wire); break;
            }
        }

        if (type.Length == 0)
        {
            throw new OnnxFormatException("The model has a node without an operator type.");
        }

        state.Nodes++;
        var key = (domain.Length == 0 ? "ai.onnx" : domain, type);
        state.Operators[key] = state.Operators.GetValueOrDefault(key) + 1;
    }

    /// <summary>Attributes matter only for the graphs inside them (If, Loop, Scan): their operators must be supported too.</summary>
    private static void Attribute(Proto reader, State state, int depth)
    {
        while (reader.Next(out var field, out var wire))
        {
            if (field is 6 or 11 && wire == 2)
            {
                Graph(reader.Sub(), state, top: false, depth + 1);
            }
            else
            {
                reader.Skip(wire);
            }
        }
    }

    private static void Initializer(Proto reader, State state, bool top)
    {
        var dims = new List<long>();
        long type = 0;
        var name = "";
        string? location = null;
        var external = false;
        while (reader.Next(out var field, out var wire))
        {
            switch (field)
            {
                case 1 when wire == 0: dims.Add(reader.Varint()); break;
                case 1 when wire == 2:
                    var packed = reader.Sub();
                    while (packed.More)
                    {
                        dims.Add(packed.Varint());
                    }

                    break;
                case 2 when wire == 0: type = reader.Varint(); break;
                case 8 when wire == 2: name = reader.Text(); break;
                case 13 when wire == 2:
                    var (key, value) = Entry(reader.Sub());
                    if (key == "location")
                    {
                        location = value;
                    }

                    break;
                case 14 when wire == 0: external = reader.Varint() == 1; break;
                default: reader.Skip(wire); break;
            }
        }

        if (external && location is not null)
        {
            state.ExternalFiles.Add(location);
        }

        if (!top)
        {
            return;
        }

        state.InitializerNames.Add(name);
        if (dims.All(d => d >= 0))
        {
            state.Elements += dims.Aggregate(1L, (total, d) => total > long.MaxValue / Math.Max(1, d) ? long.MaxValue : total * d);
        }

        if (state.Initializers.Count < MaxListedInitializers)
        {
            state.Initializers.Add(new OnnxInitializer(name, ElementTypeName(type), dims, external ? location : null));
        }
    }

    private static OnnxValue Value(Proto reader)
    {
        var name = "";
        var type = ("undefined", (IReadOnlyList<OnnxDimension>?)null, "unknown");
        while (reader.Next(out var field, out var wire))
        {
            switch (field)
            {
                case 1 when wire == 2: name = reader.Text(); break;
                case 2 when wire == 2: type = Type(reader.Sub()); break;
                default: reader.Skip(wire); break;
            }
        }

        return new OnnxValue(name, type.Item1, type.Item2, type.Item3);
    }

    private static (string Element, IReadOnlyList<OnnxDimension>? Shape, string Kind) Type(Proto reader)
    {
        var result = ("undefined", (IReadOnlyList<OnnxDimension>?)null, "unknown");
        while (reader.Next(out var field, out var wire))
        {
            if (wire != 2)
            {
                reader.Skip(wire);
                continue;
            }

            switch (field)
            {
                case 1: result = Tensor(reader.Sub(), "tensor"); break;
                case 8: result = Tensor(reader.Sub(), "sparse_tensor"); break;
                case 4: reader.Skip(wire); result = ("undefined", null, "sequence"); break;
                case 5: reader.Skip(wire); result = ("undefined", null, "map"); break;
                case 9: reader.Skip(wire); result = ("undefined", null, "optional"); break;
                default: reader.Skip(wire); break;
            }
        }

        return result;
    }

    private static (string Element, IReadOnlyList<OnnxDimension>? Shape, string Kind) Tensor(Proto reader, string kind)
    {
        long element = 0;
        List<OnnxDimension>? shape = null;
        while (reader.Next(out var field, out var wire))
        {
            switch (field)
            {
                case 1 when wire == 0: element = reader.Varint(); break;
                case 2 when wire == 2:
                    shape = [];
                    var dims = reader.Sub();
                    while (dims.Next(out var f, out var w))
                    {
                        if (f == 1 && w == 2)
                        {
                            shape.Add(Dimension(dims.Sub()));
                        }
                        else
                        {
                            dims.Skip(w);
                        }
                    }

                    break;
                default: reader.Skip(wire); break;
            }
        }

        return (ElementTypeName(element), shape, kind);
    }

    private static OnnxDimension Dimension(Proto reader)
    {
        long? value = null;
        string? symbol = null;
        while (reader.Next(out var field, out var wire))
        {
            switch (field)
            {
                case 1 when wire == 0: value = reader.Varint(); break;
                case 2 when wire == 2: symbol = reader.Text(); break;
                default: reader.Skip(wire); break;
            }
        }

        // Exporters write -1 or 0 for "any size"; that is a dynamic dimension, not a size.
        return value is > 0 ? new OnnxDimension(value, null) : new OnnxDimension(null, string.IsNullOrEmpty(symbol) ? null : symbol);
    }

    private static OnnxOpset Opset(Proto reader)
    {
        var domain = "";
        long version = 0;
        while (reader.Next(out var field, out var wire))
        {
            switch (field)
            {
                case 1 when wire == 2: domain = reader.Text(); break;
                case 2 when wire == 0: version = reader.Varint(); break;
                default: reader.Skip(wire); break;
            }
        }

        return new OnnxOpset(domain.Length == 0 ? "ai.onnx" : domain, version);
    }

    private static (string Key, string Value) Entry(Proto reader)
    {
        string key = "", value = "";
        while (reader.Next(out var field, out var wire))
        {
            switch (field)
            {
                case 1 when wire == 2: key = reader.Text(); break;
                case 2 when wire == 2: value = reader.Text(); break;
                default: reader.Skip(wire); break;
            }
        }

        return (key, value);
    }

    /// <summary>A protobuf message inside a stream: reads fields up to its end and skips what the caller does not want.</summary>
    private readonly struct Proto(Stream stream, long end)
    {
        public bool More => stream.Position < end;

        public bool Next(out int field, out int wire)
        {
            field = 0;
            wire = 0;
            if (stream.Position >= end)
            {
                return false;
            }

            var key = Varint();
            field = (int)(key >> 3);
            wire = (int)(key & 7);
            if (field == 0)
            {
                throw new OnnxFormatException("The file is not a protobuf message (field number 0).");
            }

            return true;
        }

        public long Varint()
        {
            ulong value = 0;
            for (var shift = 0; shift < 70; shift += 7)
            {
                var b = stream.ReadByte();
                if (b < 0 || stream.Position > end)
                {
                    throw new EndOfStreamException();
                }

                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                {
                    return (long)value;
                }
            }

            throw new OnnxFormatException("The file is not a protobuf message (number too long).");
        }

        private long Length()
        {
            var length = Varint();
            if (length < 0 || stream.Position + length > end)
            {
                throw new OnnxFormatException("The file is not a well-formed ONNX model: a field is longer than the data that contains it.");
            }

            return length;
        }

        public Proto Sub()
        {
            // The length is read first: it moves the position to the start of the message.
            var length = Length();
            return new Proto(stream, stream.Position + length);
        }

        public string Text()
        {
            var length = Length();
            if (length > MaxTextBytes)
            {
                stream.Seek(length, SeekOrigin.Current);
                return "";
            }

            var bytes = new byte[length];
            stream.ReadExactly(bytes);
            return Encoding.UTF8.GetString(bytes);
        }

        public void Skip(int wire)
        {
            switch (wire)
            {
                case 0: Varint(); break;
                case 1: Advance(8); break;
                case 2: Advance(Length()); break;
                case 5: Advance(4); break;
                default: throw new OnnxFormatException($"The file is not a protobuf message (wire type {wire}).");
            }
        }

        private void Advance(long count)
        {
            if (stream.Position + count > end)
            {
                throw new EndOfStreamException();
            }

            stream.Seek(count, SeekOrigin.Current);
        }
    }
}
