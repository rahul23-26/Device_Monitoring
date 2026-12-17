using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Rules;

namespace EdgeAI.Domain.Tests;

public class DeviceHealthRuleTests
{
    [Theory]
    [InlineData(20, 50, 50, 40, 100, 0, DeviceHealth.Healthy)]
    [InlineData(85, 50, 50, 40, 100, 0, DeviceHealth.Degraded)]
    [InlineData(20, 96, 50, 40, 100, 0, DeviceHealth.Unhealthy)]
    [InlineData(90, 50, 99, 40, 100, 0, DeviceHealth.Unhealthy)]
    [InlineData(20, 50, 50, 82, 100, 0, DeviceHealth.Degraded)]
    [InlineData(20, 50, 50, 40, 100, 25, DeviceHealth.Unhealthy)]
    [InlineData(20, 50, 50, 40, 10, 9, DeviceHealth.Healthy)] // too few inferences to judge the error rate
    public void Worst_reading_decides(double cpu, double memory, double disk, double temperature, long inferences, long failures, DeviceHealth expected) =>
        Assert.Equal(expected, DeviceHealthRule.Evaluate(new DeviceHealthInput(cpu, memory, disk, temperature, inferences, failures)).Health);

    [Fact]
    public void No_telemetry_is_unknown_not_healthy() =>
        Assert.Equal(DeviceHealth.Unknown, DeviceHealthRule.Evaluate(new DeviceHealthInput(null, null, null, null, 0, 0)).Health);

    [Fact]
    public void Configured_drift_thresholds_are_used()
    {
        Assert.Equal(DriftLevel.None, DriftRule.Classify(0.2f, 0.3f, 0.5f));
        Assert.Equal(DriftLevel.Warning, DriftRule.Classify(0.3f, 0.3f, 0.5f));
        Assert.Equal(DriftLevel.Critical, DriftRule.Classify(0.5f, 0.3f, 0.5f));
    }
}
