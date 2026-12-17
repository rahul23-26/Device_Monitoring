using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;

namespace EdgeAI.Domain.Rules;

public sealed record CompatibilityVerdict(bool IsCompatible, string? Reason)
{
    public static readonly CompatibilityVerdict Compatible = new(true, null);
    public static CompatibilityVerdict Incompatible(string reason) => new(false, reason);
}

/// <summary>
/// A device may run a model version when (1) the version explicitly targets the device's class and
/// (2) the class can execute the version's format (TFLite requires the local Python runtime).
/// </summary>
public static class CompatibilityRule
{
    public static CompatibilityVerdict Evaluate(ModelVersion version, DeviceClass deviceClass, IEnumerable<Guid> targetedClassIds)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(deviceClass);
        ArgumentNullException.ThrowIfNull(targetedClassIds);

        if (!targetedClassIds.Contains(deviceClass.Id))
        {
            return CompatibilityVerdict.Incompatible($"Model version does not target device class {deviceClass.Code}.");
        }

        if (!deviceClass.SupportedFormats.Contains(version.Format))
        {
            return CompatibilityVerdict.Incompatible($"Device class {deviceClass.Code} cannot execute {version.Format} models.");
        }

        if (version.Format == ModelFormat.Tflite && !deviceClass.SupportsLocalPythonRuntime)
        {
            return CompatibilityVerdict.Incompatible($"Device class {deviceClass.Code} has no local inference runtime for TFLite.");
        }

        return CompatibilityVerdict.Compatible;
    }
}
