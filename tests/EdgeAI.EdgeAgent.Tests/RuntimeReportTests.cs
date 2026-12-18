using EdgeAI.EdgeAgent.Inference;
using EdgeAI.EdgeAgent.Sensors;
using EdgeAI.Shared.Agent;

namespace EdgeAI.EdgeAgent.Tests;

public class RuntimeReportTests
{
    [Fact]
    public void The_agent_reports_the_runtime_it_really_carries()
    {
        var runtime = OnnxInProcessRuntime.Describe();

        Assert.NotNull(runtime);
        Assert.Equal("onnxruntime", runtime.Name);
        Assert.True(Version.TryParse(runtime.Version.Split('-', '+')[0], out var version), runtime.Version);
        Assert.True(version.Major >= 1);
        Assert.Contains("CPUExecutionProvider", runtime.ExecutionProviders);
    }

    [Fact]
    public void The_platform_knows_how_many_values_the_system_source_delivers() =>
        Assert.Equal(SensorSources.SystemFeatureCount, SystemSensorSource.FeatureNames.Length);
}
