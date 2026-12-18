using EdgeAI.Application.Models;
using EdgeAI.Application.Registry;
using EdgeAI.Shared.Agent;

namespace EdgeAI.Application.Tests;

public class RuntimeSupportTests
{
    [Theory]
    [InlineData("1.20.1", 21, 4)]
    [InlineData("1.17.0", 20, 4)]
    [InlineData("1.10", 15, 2)]
    public void A_listed_release_gives_the_published_operator_sets(string version, long onnx, long ml)
    {
        var support = OnnxRuntimeSupport.For(version)!;
        Assert.True(support.Exact);
        Assert.Equal((onnx, ml), (support.AiOnnx, support.AiOnnxMl));
    }

    [Fact]
    public void A_release_newer_than_the_table_is_a_lower_bound_and_says_so()
    {
        var support = OnnxRuntimeSupport.For("1.32.0")!;
        Assert.False(support.Exact);
        Assert.Equal(21, support.AiOnnx);
        Assert.Contains("at least", support.Basis, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nightly")]
    [InlineData("1.4.0")]
    public void A_release_that_is_unreadable_or_older_than_the_table_is_not_known(string? version) => Assert.Null(OnnxRuntimeSupport.For(version));

    [Fact]
    public void Agent_facts_hold_only_what_was_reported()
    {
        var facts = AgentFacts.FromHardware(new HardwareInfo("X86_64", 8, 16000, 0, null), "Microsoft Windows 11 Pro");
        Assert.Equal("x64", facts[CapabilityNames.Architecture]);
        Assert.Equal("windows", facts[CapabilityNames.OperatingSystem]);
        Assert.Equal("16000", facts[CapabilityNames.MemoryMb]);
        Assert.False(facts.ContainsKey(CapabilityNames.StorageMb)); // zero was "not read", so it is not a fact

        var none = AgentFacts.FromHardware(null, "SomethingElse 3");
        Assert.Equal([CapabilityNames.LocalAiExecution], none.Keys);

        var runtime = AgentFacts.FromRuntime(new RuntimeInfo("OnnxRuntime", "1.32.0", ["CPUExecutionProvider", "DmlExecutionProvider"]));
        Assert.Equal("onnxruntime", runtime[CapabilityNames.Runtimes]);
        Assert.Equal("1.32.0", runtime[CapabilityNames.OnnxRuntimeVersion]);
        Assert.Equal("CPUExecutionProvider,DmlExecutionProvider", runtime[CapabilityNames.ExecutionProviders]);
    }

    [Theory]
    [InlineData("aarch64", "arm64")]
    [InlineData("AMD64", "x64")]
    [InlineData("riscv64", "riscv64")]
    public void Architecture_names_of_the_same_family_are_one_name(string given, string expected) => Assert.Equal(expected, AgentFacts.Architecture(given));
}
