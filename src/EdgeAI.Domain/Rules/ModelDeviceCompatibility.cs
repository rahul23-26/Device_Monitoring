using System.Globalization;

namespace EdgeAI.Domain.Rules;

public enum CompatibilityResult
{
    DirectExecutionSupported,
    GatewayExecutionRequired,
    CompatibleWithWarning,
    Incompatible,
    CompatibilityUnknown,
}

public enum ExecutionPath
{
    /// <summary>No device was found that can run the model.</summary>
    None,
    Direct,
    Gateway,
}

public enum CheckOutcome
{
    Pass,
    Warning,
    Fail,
    /// <summary>The fact needed for this check is not known. It is never counted as a pass.</summary>
    Unknown,
}

public sealed record CompatibilityCheck(string Check, CheckOutcome Outcome, string Reason);

/// <param name="ExecutionDeviceId">The device that would run the model: the target itself, or its gateway.</param>
public sealed record CompatibilityReport(CompatibilityResult Result, ExecutionPath Path, Guid? ExecutionDeviceId, IReadOnlyList<CompatibilityCheck> Checks)
{
    public string Code => Result switch
    {
        CompatibilityResult.DirectExecutionSupported => "DIRECT_EXECUTION_SUPPORTED",
        CompatibilityResult.GatewayExecutionRequired => "GATEWAY_EXECUTION_REQUIRED",
        CompatibilityResult.CompatibleWithWarning => "COMPATIBLE_WITH_WARNING",
        CompatibilityResult.Incompatible => "INCOMPATIBLE",
        _ => "COMPATIBILITY_UNKNOWN",
    };
}

/// <summary>What a model version needs, from its file and its registration. An empty list means "no restriction", null means "not known".</summary>
/// <param name="Runtime">Runtime that executes the format, e.g. "onnxruntime".</param>
/// <param name="Opsets">Operator set versions the model imports, by domain ("ai.onnx" for the standard set).</param>
/// <param name="OperatorDomains">Domains of the operators the graph uses.</param>
/// <param name="MemoryRequiredMb">Working memory the model needs; null when nobody has measured or estimated it.</param>
public sealed record ModelRequirements(
    string Runtime,
    IReadOnlyDictionary<string, long> Opsets,
    IReadOnlyList<string> OperatorDomains,
    long PackageSizeBytes,
    long? MemoryRequiredMb,
    IReadOnlyList<string> Architectures,
    IReadOnlyList<string> OperatingSystems,
    string? RequiredExecutionProvider,
    IReadOnlyList<string> ExternalFilesMissing);

/// <summary>What is known about a device that might execute a model. Every null is "not known" and is reported as such.</summary>
/// <param name="RunsModels">True: the device runs the agent with a model runtime. False: it cannot (PLC, sensor, POS). Null: not determined.</param>
/// <param name="MaxOpsets">Highest operator set version the device's runtime supports, by domain.</param>
public sealed record ExecutorFacts(
    Guid DeviceId,
    string Name,
    bool? RunsModels,
    string? Architecture,
    string? OperatingSystem,
    IReadOnlyList<string>? Runtimes,
    IReadOnlyDictionary<string, long>? MaxOpsets,
    IReadOnlyList<string>? ExecutionProviders,
    long? MemoryMb,
    long? FreeStorageMb);

public enum InputDataState
{
    /// <summary>Nobody has checked whether the device's data fits the model input.</summary>
    Unknown,
    Matches,
    /// <summary>The data fits after the configured preprocessing (scaling, unit conversion, windowing).</summary>
    NeedsPreprocessing,
    NoMapping,
    Mismatch,
}

/// <summary>The source of the data: the device the model is about.</summary>
/// <param name="Gateway">The gateway linked to the source device, if there is one.</param>
/// <param name="GatewayLinkActive">The gateway reads this device now: adapter configured and connected. Null when never observed.</param>
public sealed record SourceFacts(ExecutorFacts Device, InputDataState InputData, string? InputDataDetail, ExecutorFacts? Gateway, bool? GatewayLinkActive, string? GatewayLinkDetail);

/// <summary>
/// Decides whether a model version can serve a device, and where it would run. A device that cannot run a model is served through its
/// gateway; the gateway is checked as the executor and the device stays the source. Every fact that is not known makes its check
/// "unknown", and one unknown check is enough for COMPATIBILITY_UNKNOWN: nothing is ever assumed in favour of compatibility.
/// </summary>
public static class ModelDeviceCompatibility
{
    private static readonly string[] StandardDomains = ["ai.onnx", "ai.onnx.ml"];

    public static CompatibilityReport Evaluate(ModelRequirements model, SourceFacts source)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(source);
        var checks = new List<CompatibilityCheck>();
        ExecutorFacts? executor;
        ExecutionPath path;

        switch (source.Device.RunsModels)
        {
            case true:
                executor = source.Device;
                path = ExecutionPath.Direct;
                checks.Add(new("execution", CheckOutcome.Pass, $"{source.Device.Name} runs the Edge AI agent and can execute models itself."));
                break;
            case false when source.Gateway is null:
                executor = null;
                path = ExecutionPath.None;
                checks.Add(new("execution", CheckOutcome.Fail, $"{source.Device.Name} cannot execute models and is not connected to a gateway."));
                break;
            case false:
                executor = source.Gateway;
                path = ExecutionPath.Gateway;
                checks.Add(new("execution", CheckOutcome.Pass, $"{source.Device.Name} cannot execute models; the model would run on its gateway {source.Gateway!.Name}."));
                if (source.Gateway.RunsModels != true)
                {
                    checks.Add(new("gateway_execution", source.Gateway.RunsModels == false ? CheckOutcome.Fail : CheckOutcome.Unknown,
                        source.Gateway.RunsModels == false ? $"The gateway {source.Gateway.Name} cannot execute models." : $"It is not known whether the gateway {source.Gateway.Name} can execute models."));
                }

                checks.Add(source.GatewayLinkActive switch
                {
                    true => new("data_source_connectivity", CheckOutcome.Pass, source.GatewayLinkDetail ?? "The gateway reads this device."),
                    false => new("data_source_connectivity", CheckOutcome.Fail, source.GatewayLinkDetail ?? "The gateway has no working connection to this device."),
                    _ => new("data_source_connectivity", CheckOutcome.Unknown, source.GatewayLinkDetail ?? "The gateway has not yet read this device."),
                });
                break;
            default:
                executor = null;
                path = ExecutionPath.None;
                checks.Add(new("execution", CheckOutcome.Unknown, $"It is not known whether {source.Device.Name} can execute models. Run capability discovery or set its integration mode."));
                break;
        }

        if (executor is not null)
        {
            Executor(model, executor, checks);
        }

        checks.Add(source.InputData switch
        {
            InputDataState.Matches => new("input_data", CheckOutcome.Pass, source.InputDataDetail ?? "The device's data fits the model input."),
            InputDataState.NeedsPreprocessing => new("input_data", CheckOutcome.Warning, source.InputDataDetail ?? "The device's data fits the model input after preprocessing."),
            InputDataState.NoMapping => new("input_data", CheckOutcome.Fail, source.InputDataDetail ?? "No mapping from the device's data to the model input is configured."),
            InputDataState.Mismatch => new("input_data", CheckOutcome.Fail, source.InputDataDetail ?? "The device's data does not fit the model input."),
            _ => new("input_data", CheckOutcome.Unknown, source.InputDataDetail ?? "It has not been checked whether the device's data fits the model input."),
        });

        foreach (var file in model.ExternalFilesMissing)
        {
            checks.Add(new("external_data", CheckOutcome.Fail, $"The model needs the external data file \"{file}\", which is not part of the package."));
        }

        return Decide(checks, path, executor?.DeviceId);
    }

    /// <summary>Adds checks made outside the engine (the origin of a fact, the state of the model file) and decides again by the same rule.</summary>
    public static CompatibilityReport With(CompatibilityReport report, IEnumerable<CompatibilityCheck> more)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(more);
        var executor = report.ExecutionDeviceId;
        return Decide([.. report.Checks, .. more], report.Path, executor);
    }

    private static CompatibilityReport Decide(List<CompatibilityCheck> checks, ExecutionPath path, Guid? executor)
    {
        var result = checks.Any(c => c.Outcome == CheckOutcome.Fail) ? CompatibilityResult.Incompatible
            : checks.Any(c => c.Outcome == CheckOutcome.Unknown) ? CompatibilityResult.CompatibilityUnknown
            : checks.Any(c => c.Outcome == CheckOutcome.Warning) ? CompatibilityResult.CompatibleWithWarning
            : path == ExecutionPath.Gateway ? CompatibilityResult.GatewayExecutionRequired
            : CompatibilityResult.DirectExecutionSupported;
        return new CompatibilityReport(result, path, result == CompatibilityResult.Incompatible ? null : executor, checks);
    }

    private static void Executor(ModelRequirements model, ExecutorFacts device, List<CompatibilityCheck> checks)
    {
        checks.Add(Member("architecture", "architecture", model.Architectures, device.Architecture, device.Name));
        checks.Add(Member("operating_system", "operating system", model.OperatingSystems, device.OperatingSystem, device.Name));

        checks.Add(device.Runtimes is null
            ? new("runtime", CheckOutcome.Unknown, $"The runtimes installed on {device.Name} are not known.")
            : device.Runtimes.Contains(model.Runtime, StringComparer.OrdinalIgnoreCase)
                ? new("runtime", CheckOutcome.Pass, $"{device.Name} has the runtime {model.Runtime}.")
                : new("runtime", CheckOutcome.Fail, $"{device.Name} has no {model.Runtime} runtime."));

        foreach (var (domain, version) in model.Opsets.OrderBy(o => o.Key, StringComparer.Ordinal))
        {
            if (device.MaxOpsets is null || !device.MaxOpsets.TryGetValue(domain, out var supported))
            {
                checks.Add(new("operator_set", CheckOutcome.Unknown, $"The model uses operator set {domain} {version.ToString(CultureInfo.InvariantCulture)}; what the runtime of {device.Name} supports for it is not known."));
            }
            else if (version > supported)
            {
                checks.Add(new("operator_set", CheckOutcome.Fail, string.Create(CultureInfo.InvariantCulture, $"The model needs operator set {domain} {version}; the runtime of {device.Name} supports up to {supported}.")));
            }
            else
            {
                checks.Add(new("operator_set", CheckOutcome.Pass, string.Create(CultureInfo.InvariantCulture, $"Operator set {domain} {version} is supported (up to {supported}).")));
            }
        }

        foreach (var domain in model.OperatorDomains.Where(d => !StandardDomains.Contains(d, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal))
        {
            checks.Add(device.MaxOpsets is not null && device.MaxOpsets.ContainsKey(domain)
                ? new("operators", CheckOutcome.Pass, $"The runtime of {device.Name} has the operators of domain {domain}.")
                : new("operators", CheckOutcome.Unknown, $"The model uses operators of domain {domain}; whether the runtime of {device.Name} has them is not known."));
        }

        if (model.RequiredExecutionProvider is { } provider)
        {
            checks.Add(device.ExecutionProviders is null
                ? new("execution_provider", CheckOutcome.Unknown, $"The model needs {provider}; the execution providers of {device.Name} are not known.")
                : device.ExecutionProviders.Contains(provider, StringComparer.OrdinalIgnoreCase)
                    ? new("execution_provider", CheckOutcome.Pass, $"{device.Name} offers {provider}.")
                    : new("execution_provider", CheckOutcome.Fail, $"The model needs {provider}; {device.Name} offers {(device.ExecutionProviders.Count == 0 ? "none" : string.Join(", ", device.ExecutionProviders))}."));
        }

        if (model.MemoryRequiredMb is not { } needed)
        {
            checks.Add(new("memory", CheckOutcome.Unknown, "The memory the model needs has not been measured or estimated."));
        }
        else if (device.MemoryMb is not { } memory)
        {
            checks.Add(new("memory", CheckOutcome.Unknown, $"The memory of {device.Name} is not known."));
        }
        else
        {
            checks.Add(memory < needed
                ? new("memory", CheckOutcome.Fail, string.Create(CultureInfo.InvariantCulture, $"The model needs about {needed} MB of memory; {device.Name} has {memory} MB."))
                : memory < needed * 2
                    ? new("memory", CheckOutcome.Warning, string.Create(CultureInfo.InvariantCulture, $"The model needs about {needed} MB of the {memory} MB of {device.Name}; little is left for anything else."))
                    : new("memory", CheckOutcome.Pass, string.Create(CultureInfo.InvariantCulture, $"{device.Name} has {memory} MB of memory; the model needs about {needed} MB.")));
        }

        // The package is downloaded and then unpacked next to the version in use, which stays for rollback.
        var storageNeeded = Math.Max(1, model.PackageSizeBytes * 2 / (1024 * 1024));
        checks.Add(device.FreeStorageMb is not { } free
            ? new("storage", CheckOutcome.Unknown, $"The free storage of {device.Name} is not known.")
            : free < storageNeeded
                ? new("storage", CheckOutcome.Fail, string.Create(CultureInfo.InvariantCulture, $"The package needs about {storageNeeded} MB of storage; {device.Name} has {free} MB free."))
                : new("storage", CheckOutcome.Pass, string.Create(CultureInfo.InvariantCulture, $"{device.Name} has {free} MB of storage free; the package needs about {storageNeeded} MB.")));
    }

    private static CompatibilityCheck Member(string check, string label, IReadOnlyList<string> accepted, string? actual, string device)
    {
        if (accepted.Count == 0)
        {
            return new(check, CheckOutcome.Pass, $"The model is not restricted to an {label}.");
        }

        if (string.IsNullOrWhiteSpace(actual))
        {
            return new(check, CheckOutcome.Unknown, $"The {label} of {device} is not known; the model is built for {string.Join(", ", accepted)}.");
        }

        return accepted.Contains(actual, StringComparer.OrdinalIgnoreCase)
            ? new(check, CheckOutcome.Pass, $"{device} has the {label} {actual}.")
            : new(check, CheckOutcome.Fail, $"{device} has the {label} {actual}; the model is built for {string.Join(", ", accepted)}.");
    }
}
