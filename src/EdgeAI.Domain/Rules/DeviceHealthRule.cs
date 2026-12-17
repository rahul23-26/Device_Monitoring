using EdgeAI.Domain.Enums;

namespace EdgeAI.Domain.Rules;

/// <summary>Recent resource use and inference outcome of one device. Null means nothing was reported.</summary>
public sealed record DeviceHealthInput(
    double? CpuPercent,
    double? MemoryPercent,
    double? DiskPercent,
    double? TemperatureC,
    long Inferences,
    long Failures);

public sealed record DeviceHealthVerdict(DeviceHealth Health, IReadOnlyList<string> Reasons);

/// <summary>Grades a device from its latest telemetry. The worst single finding decides the grade.</summary>
public static class DeviceHealthRule
{
    public const int MinInferencesForErrorRate = 20;

    public static DeviceHealthVerdict Evaluate(DeviceHealthInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.CpuPercent is null && input.MemoryPercent is null && input.DiskPercent is null && input.Inferences == 0)
        {
            return new DeviceHealthVerdict(DeviceHealth.Unknown, ["No recent telemetry."]);
        }

        var health = DeviceHealth.Healthy;
        var reasons = new List<string>();
        Check("CPU", input.CpuPercent, 85, 95, "%");
        Check("Memory", input.MemoryPercent, 85, 95, "%");
        Check("Disk", input.DiskPercent, 85, 95, "%");
        Check("Temperature", input.TemperatureC, 80, 90, " C");
        if (input.Inferences >= MinInferencesForErrorRate)
        {
            Check("Inference error rate", 100d * input.Failures / input.Inferences, 5, 20, "%");
        }

        return new DeviceHealthVerdict(health, reasons);

        void Check(string name, double? value, double degraded, double unhealthy, string unit)
        {
            if (value is not { } v || v < degraded)
            {
                return;
            }

            var level = v >= unhealthy ? DeviceHealth.Unhealthy : DeviceHealth.Degraded;
            health = level > health ? level : health;
            reasons.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{name} {v:F0}{unit}"));
        }
    }
}
