using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Rules;

namespace EdgeAI.Domain.Tests;

public class CanaryPlanRuleTests
{
    [Theory]
    [InlineData(0, 10, 0)]
    [InlineData(1, 10, 1)]
    [InlineData(5, 10, 1)]
    [InlineData(10, 10, 1)]
    [InlineData(11, 10, 2)]
    [InlineData(16, 10, 2)]
    [InlineData(20, 10, 2)]
    [InlineData(100, 10, 10)]
    [InlineData(3, 100, 3)]
    [InlineData(7, 50, 4)]
    public void Canary_count_is_ceiling_of_percent_with_minimum_one(int total, int percent, int expected)
    {
        Assert.Equal(expected, CanaryPlanRule.CanaryCount(total, percent));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Rejects_invalid_percent(int percent)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CanaryPlanRule.CanaryCount(10, percent));
    }

    [Fact]
    public void Canary_selection_is_balanced_across_device_classes_and_deterministic()
    {
        var classA = Guid.Parse("00000000-0000-0000-0000-00000000000a");
        var classB = Guid.Parse("00000000-0000-0000-0000-00000000000b");
        var devices = Enumerable.Range(1, 12).Select(i => (Code: $"x64-{i:00}", Class: classA))
            .Concat(Enumerable.Range(1, 8).Select(i => (Code: $"arm-{i:00}", Class: classB)))
            .ToList();

        var first = CanaryPlanRule.SelectCanary(devices, 10, d => d.Class, d => d.Code);
        var second = CanaryPlanRule.SelectCanary(devices.AsEnumerable().Reverse().ToList(), 10, d => d.Class, d => d.Code);

        Assert.Equal(2, first.Count);
        Assert.Contains(first, d => d.Class == classA);
        Assert.Contains(first, d => d.Class == classB);
        Assert.Equal(first.Select(d => d.Code), second.Select(d => d.Code));
    }

    [Fact]
    public void Single_target_fleet_puts_that_target_in_canary()
    {
        var devices = new List<(string Code, Guid Class)> { ("only", Guid.NewGuid()) };
        var selected = CanaryPlanRule.SelectCanary(devices, 10, d => d.Class, d => d.Code);
        Assert.Single(selected);
    }
}

public class CompatibilityRuleTests
{
    private static DeviceClass X64() => new()
    {
        Code = "GATEWAY_X64", Name = "x64 gateway", Architecture = "x64",
        SupportedFormats = [ModelFormat.Onnx, ModelFormat.Tflite], SupportsLocalPythonRuntime = true,
    };

    private static DeviceClass Arm64() => new()
    {
        Code = "GATEWAY_ARM64", Name = "arm64 gateway", Architecture = "arm64",
        SupportedFormats = [ModelFormat.Onnx], SupportsLocalPythonRuntime = false,
    };

    private static ModelVersion Version(ModelFormat format) => new()
    {
        Version = "1.0.0", Format = format, InputSpec = "[]", OutputSpec = "[]",
        FileObjectKey = "k", OriginalFileName = "m", ChecksumSha256 = new string('0', 64),
    };

    [Fact]
    public void Onnx_version_targeting_both_classes_is_compatible_with_both()
    {
        var x64 = X64();
        var arm = Arm64();
        var v = Version(ModelFormat.Onnx);
        Assert.True(CompatibilityRule.Evaluate(v, x64, [x64.Id, arm.Id]).IsCompatible);
        Assert.True(CompatibilityRule.Evaluate(v, arm, [x64.Id, arm.Id]).IsCompatible);
    }

    [Fact]
    public void Tflite_version_is_incompatible_with_arm64_class_even_when_targeted()
    {
        var arm = Arm64();
        var verdict = CompatibilityRule.Evaluate(Version(ModelFormat.Tflite), arm, [arm.Id]);
        Assert.False(verdict.IsCompatible);
        Assert.Contains("cannot execute", verdict.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Version_not_targeting_the_class_is_incompatible()
    {
        var x64 = X64();
        var arm = Arm64();
        var verdict = CompatibilityRule.Evaluate(Version(ModelFormat.Onnx), arm, [x64.Id]);
        Assert.False(verdict.IsCompatible);
        Assert.Contains("does not target", verdict.Reason, StringComparison.Ordinal);
    }
}

public class HealthPolicyTests
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    [Fact]
    public void Passes_when_all_canary_healthy_after_window_with_enough_samples()
    {
        var input = new CanaryHealthInput(2, 2, 0, 0, 200, 2, 120, TimeSpan.FromSeconds(61));
        var result = HealthPolicy.Evaluate(input, Window, 0.05m, 500, 20);
        Assert.Equal(HealthVerdict.Pass, result.Verdict);
    }

    [Fact]
    public void Fails_immediately_when_a_target_failed()
    {
        var input = new CanaryHealthInput(2, 1, 1, 0, 0, 0, 0, TimeSpan.FromSeconds(5));
        var result = HealthPolicy.Evaluate(input, Window, 0.05m, 500, 20);
        Assert.Equal(HealthVerdict.Fail, result.Verdict);
    }

    [Fact]
    public void Fails_when_error_rate_exceeds_limit()
    {
        var input = new CanaryHealthInput(2, 2, 0, 0, 100, 20, 100, TimeSpan.FromSeconds(10));
        var result = HealthPolicy.Evaluate(input, Window, 0.05m, 500, 20);
        Assert.Equal(HealthVerdict.Fail, result.Verdict);
        Assert.Equal(0.2, result.ErrorRate, 3);
    }

    [Fact]
    public void Fails_when_most_results_are_anomalies_although_there_are_no_errors()
    {
        var input = new CanaryHealthInput(1, 1, 0, 0, 100, 0, 5, TimeSpan.FromSeconds(10), AnomalyCount: 100);
        Assert.Equal(HealthVerdict.Fail, HealthPolicy.Evaluate(input, Window, 0.05m, 500, 20, 0.5m).Verdict);
        Assert.Equal(HealthVerdict.Undecided, HealthPolicy.Evaluate(input with { AnomalyCount = 10 }, Window, 0.05m, 500, 20, 0.5m).Verdict);
        Assert.Equal(HealthVerdict.Undecided, HealthPolicy.Evaluate(input with { InferenceCount = 10, AnomalyCount = 10 }, Window, 0.05m, 500, 20, 0.5m).Verdict); // too few samples to judge
    }

    [Fact]
    public void Fails_when_p95_latency_exceeds_limit()
    {
        var input = new CanaryHealthInput(2, 2, 0, 0, 100, 0, 900, TimeSpan.FromSeconds(10));
        Assert.Equal(HealthVerdict.Fail, HealthPolicy.Evaluate(input, Window, 0.05m, 500, 20).Verdict);
    }

    [Fact]
    public void Undecided_while_window_open_and_nothing_wrong()
    {
        var input = new CanaryHealthInput(2, 1, 0, 1, 10, 0, 100, TimeSpan.FromSeconds(10));
        Assert.Equal(HealthVerdict.Undecided, HealthPolicy.Evaluate(input, Window, 0.05m, 500, 20).Verdict);
    }

    [Fact]
    public void Fails_when_window_closes_without_every_target_healthy()
    {
        var input = new CanaryHealthInput(2, 1, 0, 1, 100, 0, 100, TimeSpan.FromSeconds(61));
        Assert.Equal(HealthVerdict.Fail, HealthPolicy.Evaluate(input, Window, 0.05m, 500, 20).Verdict);
    }

    [Fact]
    public void Fails_when_window_closes_with_too_few_samples()
    {
        var input = new CanaryHealthInput(2, 2, 0, 0, 3, 0, 100, TimeSpan.FromSeconds(61));
        Assert.Equal(HealthVerdict.Fail, HealthPolicy.Evaluate(input, Window, 0.05m, 500, 20).Verdict);
    }
}

public class DriftRuleTests
{
    [Fact]
    public void Identical_histograms_have_zero_psi()
    {
        long[] h = [10, 20, 30, 20, 10];
        Assert.Equal(0f, DriftRule.ComputePsi(h, h), 5);
        Assert.Equal(DriftLevel.None, DriftRule.Classify(DriftRule.ComputePsi(h, h)));
    }

    [Fact]
    public void Shifted_distribution_is_flagged()
    {
        long[] baseline = [40, 30, 20, 10, 0];
        long[] shifted = [0, 10, 20, 30, 40];
        var psi = DriftRule.ComputePsi(baseline, shifted);
        Assert.True(psi > DriftRule.CriticalPsi);
        Assert.Equal(DriftLevel.Critical, DriftRule.Classify(psi));
    }

    [Theory]
    [InlineData(0.05f, DriftLevel.None)]
    [InlineData(0.10f, DriftLevel.Warning)]
    [InlineData(0.24f, DriftLevel.Warning)]
    [InlineData(0.25f, DriftLevel.Critical)]
    public void Classifies_by_thresholds(float psi, DriftLevel expected)
    {
        Assert.Equal(expected, DriftRule.Classify(psi));
    }

    [Fact]
    public void Mean_shift_z_grows_with_sample_count()
    {
        var z10 = DriftRule.MeanShiftZ(0, 1, 0.5, 10);
        var z100 = DriftRule.MeanShiftZ(0, 1, 0.5, 100);
        Assert.True(z100 > z10);
        Assert.Equal(0f, DriftRule.MeanShiftZ(0, 0, 0.5, 100));
    }

    [Fact]
    public void Mismatched_histograms_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => DriftRule.ComputePsi([1, 2], [1, 2, 3]));
    }
}
