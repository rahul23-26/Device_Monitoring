using EdgeAI.Application.Models;
using EdgeAI.Domain.Enums;
using FluentValidation;

namespace EdgeAI.Application.Tests;

public class ModelFileInspectorTests
{
    [Fact]
    public void Detects_onnx_model_proto()
    {
        var bytes = SyntheticModels.Onnx();
        var r = ModelFileInspector.Inspect(bytes, bytes.Length, null);
        Assert.True(r.IsValid, r.Detail);
        Assert.Equal(ModelFormat.Onnx, r.Format);
    }

    [Fact]
    public void Detects_tflite_flatbuffer()
    {
        var bytes = SyntheticModels.Tflite();
        var r = ModelFileInspector.Inspect(bytes, bytes.Length, null);
        Assert.True(r.IsValid, r.Detail);
        Assert.Equal(ModelFormat.Tflite, r.Format);
    }

    [Fact]
    public void Declared_format_must_match_content()
    {
        var bytes = SyntheticModels.Tflite();
        var r = ModelFileInspector.Inspect(bytes, bytes.Length, ModelFormat.Onnx);
        Assert.False(r.IsValid);
        Assert.Contains("TFLite", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_file_renamed_to_onnx_is_rejected()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("#!/bin/sh\nrm -rf / # definitely not a model\n");
        var r = ModelFileInspector.Inspect(bytes, bytes.Length, ModelFormat.Onnx);
        Assert.False(r.IsValid);
    }

    [Fact]
    public void Onnx_without_graph_is_rejected()
    {
        byte[] bytes = [0x08, 0x09, 0x12, 0x04, (byte)'t', (byte)'e', (byte)'s', (byte)'t', 0x42, 0x02, 0x10, 0x11, 0x32, 0x04, 1, 2, 3, 4];
        var r = ModelFileInspector.Inspect(bytes, bytes.Length, null);
        Assert.False(r.IsValid);
        Assert.Contains("graph", r.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Onnx_field_claiming_more_bytes_than_the_file_is_rejected()
    {
        byte[] bytes = [0x08, 0x09, 0x3A, 0xFF, 0xFF, 0x7F, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        var r = ModelFileInspector.Inspect(bytes, bytes.Length, null);
        Assert.False(r.IsValid);
    }

    [Fact]
    public void Tflite_root_offset_outside_file_is_rejected()
    {
        var bytes = SyntheticModels.Tflite(32);
        bytes[0] = 0xFF;
        bytes[1] = 0xFF;
        var r = ModelFileInspector.Inspect(bytes, bytes.Length, null);
        Assert.False(r.IsValid);
    }

    [Fact]
    public void Tiny_files_are_rejected()
    {
        var r = ModelFileInspector.Inspect([0x08, 0x09], 2, null);
        Assert.False(r.IsValid);
    }
}

public class SpecParsingTests
{
    [Fact]
    public void Parses_valid_tensor_specs()
    {
        var specs = SpecParsing.ParseTensorSpecs(SyntheticModels.InputSpec, "inputSpec");
        Assert.Single(specs);
        Assert.Equal("input", specs[0].Name);
        Assert.Equal([-1, 16], specs[0].Shape);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""[{"name":"","dtype":"float32","shape":[1]}]""")]
    [InlineData("""[{"name":"x","dtype":"complex","shape":[1]}]""")]
    [InlineData("""[{"name":"x","dtype":"float32","shape":[0]}]""")]
    [InlineData("""[{"name":"x","dtype":"float32","shape":[1]},{"name":"x","dtype":"float32","shape":[1]}]""")]
    public void Rejects_invalid_tensor_specs(string json)
    {
        Assert.Throws<ValidationException>(() => SpecParsing.ParseTensorSpecs(json, "inputSpec"));
    }

    [Fact]
    public void Parses_baseline_and_rejects_mismatched_histograms()
    {
        var baseline = SpecParsing.ParseBaseline(SyntheticModels.BaselineStats);
        Assert.NotNull(baseline);
        Assert.Equal(4, baseline!["f0"].HistogramCounts.Count);
        Assert.Null(SpecParsing.ParseBaseline(null));
        Assert.Throws<ValidationException>(() => SpecParsing.ParseBaseline("""{"f0":{"mean":0,"std":1,"min":0,"max":1,"histogramEdges":[0,1],"histogramCounts":[1,2,3]}}"""));
    }
}
