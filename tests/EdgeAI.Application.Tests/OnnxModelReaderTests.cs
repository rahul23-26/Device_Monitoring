using EdgeAI.Application.Models;
using EdgeAI.Shared.Training;

namespace EdgeAI.Application.Tests;

public class OnnxModelReaderTests
{
    private static OnnxModelInfo Read(byte[] model)
    {
        using var stream = new MemoryStream(model);
        return OnnxModelReader.Read(stream);
    }

    [Fact]
    public void Reads_inputs_outputs_opsets_operators_and_weights_from_a_real_model()
    {
        var info = Read(new OnnxModelBuilder { Features = 12, Hidden = 6, InputName = "sensors", OutputName = "score" }.Build());

        Assert.True(info.IrVersion >= 3);
        Assert.Equal("edgeai-modelforge", info.ProducerName);
        Assert.Contains(info.Opsets, o => o.Domain == "ai.onnx" && o.Version > 0);

        var input = Assert.Single(info.Inputs);
        Assert.Equal(("sensors", "float32", "tensor"), (input.Name, input.ElementType, input.Kind));
        Assert.Equal(12, input.Shape![^1].Value);
        Assert.Equal("score", Assert.Single(info.Outputs).Name);

        Assert.NotEmpty(info.Operators);
        Assert.Equal(info.NodeCount, info.Operators.Sum(o => o.Count));
        Assert.All(info.Operators, o => Assert.Equal("ai.onnx", o.Domain));
        Assert.True(info.InitializerCount > 0);
        Assert.True(info.InitializerElements >= 12 * 6);
        Assert.All(info.Initializers, i => Assert.Null(i.ExternalFile));
        Assert.Empty(info.ExternalFiles);
        Assert.DoesNotContain(info.Inputs, i => info.Initializers.Any(w => w.Name == i.Name));
    }

    [Fact]
    public void Two_models_with_different_inputs_are_reported_differently()
    {
        var small = Read(new OnnxModelBuilder { Features = 4, Hidden = 2 }.Build());
        var large = Read(new OnnxModelBuilder { Features = 64, Hidden = 8 }.Build());

        Assert.Equal(4, small.Inputs[0].Shape![^1].Value);
        Assert.Equal(64, large.Inputs[0].Shape![^1].Value);
        Assert.True(large.InitializerElements > small.InitializerElements);
    }

    [Fact]
    public void A_file_that_is_not_a_model_is_rejected()
    {
        Assert.Throws<OnnxFormatException>(() => Read("this is not a model, only text"u8.ToArray()));
        Assert.Throws<OnnxFormatException>(() => Read([]));
        var whole = new OnnxModelBuilder().Build();
        Assert.Throws<OnnxFormatException>(() => Read(whole[..(whole.Length / 2)]));
        // ir_version only, no graph.
        Assert.Throws<OnnxFormatException>(() => Read([0x08, 0x08]));
    }

    [Theory]
    [InlineData(1, "float32")]
    [InlineData(7, "int64")]
    [InlineData(11, "float64")]
    [InlineData(99, "type99")]
    public void Element_types_have_names(long code, string name) => Assert.Equal(name, OnnxModelReader.ElementTypeName(code));
}
