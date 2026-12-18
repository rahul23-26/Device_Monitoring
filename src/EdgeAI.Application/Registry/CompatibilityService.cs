using System.Globalization;
using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Application.Models;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Domain.Rules;
using EdgeAI.Integration;
using EdgeAI.Shared.Agent;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Registry;

public sealed record CompatibilityCheckDto(string Check, string Outcome, string Reason);

/// <param name="Result">DIRECT_EXECUTION_SUPPORTED, GATEWAY_EXECUTION_REQUIRED, COMPATIBLE_WITH_WARNING, INCOMPATIBLE or COMPATIBILITY_UNKNOWN.</param>
/// <param name="ExecutionDeviceId">The device that would run the model: the device itself or its gateway. Null when none can.</param>
public sealed record DeviceCompatibilityDto(
    Guid ModelVersionId, string ModelName, string ModelVersion, Guid DeviceId, string DeviceCode, string DeviceName, string IntegrationMode, string Result, string ExecutionPath,
    Guid? ExecutionDeviceId, string? ExecutionDeviceName, IReadOnlyList<CompatibilityCheckDto> Checks, DateTimeOffset EvaluatedAt);

public sealed record EvaluateCompatibilityRequest(IReadOnlyList<Guid>? DeviceIds, Guid? GroupId, Guid? ProjectId);

public interface ICompatibilityService
{
    Task<DeviceCompatibilityDto> EvaluateAsync(Guid versionId, Guid deviceId, CancellationToken ct);
    Task<IReadOnlyList<DeviceCompatibilityDto>> EvaluateManyAsync(Guid versionId, EvaluateCompatibilityRequest request, CancellationToken ct);
    Task<IReadOnlyList<DeviceCompatibilityDto>> StoredAsync(Guid? versionId, Guid? deviceId, CancellationToken ct);
}

/// <summary>
/// Collects what is known about a model version and a device and hands it to <see cref="ModelDeviceCompatibility"/>.
/// It supplies facts only: a value nobody reported stays null, and the engine then answers "unknown".
/// </summary>
public sealed class CompatibilityService(IEdgeAiDbContext db, IModelInspectionService inspection, ICurrentActor actor, TimeProvider clock) : ICompatibilityService
{
    public const int MaxDevicesPerRequest = 200;

    /// <summary>Which check a capability feeds, to say where a value was left out or comes from a data sheet.</summary>
    private static readonly Dictionary<string, string> CheckOfCapability = new(StringComparer.Ordinal)
    {
        [CapabilityNames.LocalAiExecution] = "execution",
        [CapabilityNames.Architecture] = "architecture",
        [CapabilityNames.OperatingSystem] = "operating_system",
        [CapabilityNames.Runtimes] = "runtime",
        [CapabilityNames.OnnxRuntimeVersion] = "operator_set",
        [CapabilityNames.ExecutionProviders] = "execution_provider",
        [CapabilityNames.MemoryMb] = "memory",
        [CapabilityNames.StorageFreeMb] = "storage",
    };

    public async Task<DeviceCompatibilityDto> EvaluateAsync(Guid versionId, Guid deviceId, CancellationToken ct)
    {
        var model = await LoadModelAsync(versionId, ct);
        return await EvaluateOneAsync(model, deviceId, ct);
    }

    public async Task<IReadOnlyList<DeviceCompatibilityDto>> EvaluateManyAsync(Guid versionId, EvaluateCompatibilityRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var devices = db.Devices.AsNoTracking();
        if (request.DeviceIds is { Count: > 0 } ids)
        {
            devices = devices.Where(d => ids.Contains(d.Id));
        }
        else if (request.GroupId is { } group)
        {
            devices = devices.Where(d => d.GroupMappings.Any(m => m.GroupId == group));
        }
        else if (request.ProjectId is { } project)
        {
            devices = devices.Where(d => db.ProjectDevices.Any(m => m.ProjectId == project && m.DeviceId == d.Id));
        }
        else
        {
            throw new BusinessRuleException("compatibility_scope_missing", "Name the devices, a device group or a project to check.");
        }

        var selected = await devices.OrderBy(d => d.Name).Select(d => d.Id).Take(MaxDevicesPerRequest + 1).ToListAsync(ct);
        if (selected.Count > MaxDevicesPerRequest)
        {
            throw new BusinessRuleException("compatibility_scope_too_large", $"At most {MaxDevicesPerRequest} devices are checked in one request.");
        }

        var model = await LoadModelAsync(versionId, ct);
        var results = new List<DeviceCompatibilityDto>(selected.Count);
        foreach (var id in selected)
        {
            results.Add(await EvaluateOneAsync(model, id, ct));
        }

        return results;
    }

    public async Task<IReadOnlyList<DeviceCompatibilityDto>> StoredAsync(Guid? versionId, Guid? deviceId, CancellationToken ct)
    {
        if (versionId is null && deviceId is null)
        {
            throw new BusinessRuleException("compatibility_filter_missing", "Name a model version or a device.");
        }

        var rows = await db.ModelDeviceCompatibilityResults.AsNoTracking()
            .Where(r => (versionId == null || r.ModelVersionId == versionId) && (deviceId == null || r.DeviceId == deviceId))
            .OrderByDescending(r => r.EvaluatedAt).Take(500)
            .Select(r => new
            {
                r.ModelVersionId, ModelName = r.ModelVersion.Model.Name, r.ModelVersion.Version, r.DeviceId, r.Device.DeviceCode, DeviceName = r.Device.Name, r.Device.IntegrationMode,
                r.Result, r.ExecutionPath, r.ExecutionDeviceId, ExecutionDeviceName = db.Devices.Where(d => d.Id == r.ExecutionDeviceId).Select(d => d.Name).FirstOrDefault(), r.Checks, r.EvaluatedAt,
            }).ToListAsync(ct);
        return [.. rows.Select(r => new DeviceCompatibilityDto(r.ModelVersionId, r.ModelName, r.Version, r.DeviceId, r.DeviceCode, r.DeviceName, RegistryService.ModeCode(r.IntegrationMode), r.Result, r.ExecutionPath,
            r.ExecutionDeviceId, r.ExecutionDeviceName, JsonSerializer.Deserialize<List<CompatibilityCheckDto>>(r.Checks, JsonDefaults.Options) ?? [], r.EvaluatedAt))];
    }

    // ------------------------------------------------------------------ the model

    private sealed record LoadedModel(
        Guid VersionId, Guid ModelId, string ModelName, string Version, ModelRequirements Requirements, IReadOnlyList<ModelInputContract> Inputs, IReadOnlyList<CompatibilityCheck> Checks);

    private async Task<LoadedModel> LoadModelAsync(Guid versionId, CancellationToken ct)
    {
        var version = await db.ModelVersions.AsNoTracking().Where(v => v.Id == versionId)
            .Select(v => new { v.Id, v.ModelId, ModelName = v.Model.Name, v.Version, v.Format, v.FileSizeBytes, v.InputSpec, Architectures = v.CompatibleClasses.Select(c => c.DeviceClass.Architecture).ToList() })
            .SingleOrDefaultAsync(ct) ?? throw new NotFoundException("ModelVersion", versionId);
        await inspection.EnsureInspectedAsync(versionId, ct);
        var metadata = await db.ModelMetadata.AsNoTracking().SingleOrDefaultAsync(m => m.ModelVersionId == versionId, ct);
        var validation = await db.ModelValidationResults.AsNoTracking().Where(r => r.ModelVersionId == versionId).OrderBy(r => r.Id).ToListAsync(ct);
        var checks = new List<CompatibilityCheck>();
        var opsets = new Dictionary<string, long>(StringComparer.Ordinal);
        var domains = new List<string>();
        var external = new List<string>();
        var inputs = new List<ModelInputContract>();

        if (metadata is null)
        {
            var structure = validation.FirstOrDefault(r => r.CheckName == "structure");
            checks.Add(new CompatibilityCheck("model_file", structure?.Outcome == ModelInspectionService.Fail ? CheckOutcome.Fail : CheckOutcome.Unknown,
                structure?.Detail ?? "The content of the model file is not known to the platform."));
            foreach (var spec in SpecParsing.ParseTensorSpecs(version.InputSpec, "inputSpec"))
            {
                inputs.Add(new ModelInputContract(spec.Name, spec.Dtype, [.. spec.Shape.Select(d => d > 0 ? (long?)d : null)]));
            }
        }
        else
        {
            using (var document = JsonDocument.Parse(metadata.Opsets))
            {
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    opsets[item.GetProperty("domain").GetString()!] = item.GetProperty("version").GetInt64();
                }
            }

            using (var document = JsonDocument.Parse(metadata.Operators))
            {
                domains.AddRange(document.RootElement.EnumerateArray().Select(o => o.GetProperty("domain").GetString()!).Distinct(StringComparer.Ordinal));
            }

            external.AddRange(JsonSerializer.Deserialize<List<string>>(metadata.ExternalFiles, JsonDefaults.Options) ?? []);
            foreach (var input in await db.ModelInputs.AsNoTracking().Where(t => t.ModelVersionId == versionId).OrderBy(t => t.Ordinal).ToListAsync(ct))
            {
                inputs.Add(new ModelInputContract(input.Name, input.ElementType, Shape(input.Shape)));
            }

            // What the file check found wrong stops the model on any device; missing weight files are reported by the engine itself.
            foreach (var failed in validation.Where(r => r.Outcome == ModelInspectionService.Fail && r.CheckName != "external_data"))
            {
                checks.Add(new CompatibilityCheck("model_validation", CheckOutcome.Fail, failed.Detail));
            }

            foreach (var remark in validation.Where(r => r.Outcome == ModelInspectionService.Warning && r.CheckName.StartsWith("declared_", StringComparison.Ordinal)))
            {
                checks.Add(new CompatibilityCheck("model_validation", CheckOutcome.Warning, remark.Detail));
            }
        }

        // An estimate, and named as one: the weights are loaded once, the runtime keeps working buffers of about the same size, plus its own footprint.
        var megabytes = version.FileSizeBytes / (1024d * 1024d);
        var memory = (long)Math.Ceiling(megabytes * 2) + 50;
        var requirements = new ModelRequirements(
            version.Format == ModelFormat.Onnx ? "onnxruntime" : "tflite", opsets, domains, version.FileSizeBytes, memory,
            [.. version.Architectures.Where(a => !string.IsNullOrWhiteSpace(a)).Select(AgentFacts.Architecture).Distinct(StringComparer.Ordinal)], [], null, external);
        return new LoadedModel(version.Id, version.ModelId, version.ModelName, version.Version, requirements, inputs, checks);
    }

    private static List<long?> Shape(string? json)
    {
        var shape = new List<long?>();
        if (json is null)
        {
            return shape;
        }

        using var document = JsonDocument.Parse(json);
        foreach (var dimension in document.RootElement.EnumerateArray())
        {
            shape.Add(dimension.ValueKind == JsonValueKind.Number ? dimension.GetInt64() : null);
        }

        return shape;
    }

    // ------------------------------------------------------------------ one device

    private sealed record DeviceRow(
        Guid Id, string DeviceCode, string Name, DeviceIntegrationMode Mode, string HardwareInfo, string? OsVersion, string Configuration, string ClassArchitecture, IList<ModelFormat> ClassFormats, bool ClassPython);

    private async Task<DeviceRow> LoadDeviceAsync(Guid id, CancellationToken ct) =>
        await db.Devices.AsNoTracking().Where(d => d.Id == id)
            .Select(d => new DeviceRow(d.Id, d.DeviceCode, d.Name, d.IntegrationMode, d.HardwareInfo, d.OsVersion, d.Configuration, d.DeviceClass.Architecture, d.DeviceClass.SupportedFormats, d.DeviceClass.SupportsLocalPythonRuntime))
            .SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Device", id);

    private async Task<DeviceCompatibilityDto> EvaluateOneAsync(LoadedModel model, Guid deviceId, CancellationToken ct)
    {
        var device = await LoadDeviceAsync(deviceId, ct);
        var used = new List<(string Device, DeviceCapability Capability)>();
        var ignored = new List<(string Device, DeviceCapability Capability)>();
        var extra = new List<CompatibilityCheck>(model.Checks);
        var deviceFacts = await FactsAsync(device, model.Requirements, used, ignored, extra, ct);

        DeviceRow? gateway = null;
        ExecutorFacts? gatewayFacts = null;
        bool? linkActive = null;
        string? linkDetail = null;
        var gatewayId = await db.DeviceRelationships.AsNoTracking().Where(r => r.ChildDeviceId == deviceId && r.Type == DeviceRelationshipType.Gateway).Select(r => (Guid?)r.ParentDeviceId).FirstOrDefaultAsync(ct);
        if (deviceFacts.RunsModels != true && gatewayId is { } parent)
        {
            gateway = await LoadDeviceAsync(parent, ct);
            gatewayFacts = await FactsAsync(gateway, model.Requirements, used, ignored, extra, ct);
            var connection = await db.DeviceConnections.AsNoTracking().Where(c => c.DeviceId == deviceId).Select(c => new { c.GatewayDeviceId, c.State, c.LastReadingAt }).SingleOrDefaultAsync(ct);
            if (connection is null)
            {
                linkDetail = $"Nothing has read {device.Name} yet: no adapter is running for it.";
            }
            else if (connection.GatewayDeviceId != parent)
            {
                linkActive = false;
                linkDetail = $"The readings of {device.Name} are collected by the platform, not by the gateway {gateway.Name}. The model on the gateway would have no data: the agent does not host device adapters in this release.";
            }
            else
            {
                linkActive = string.Equals(connection.State, nameof(ConnectionState.Connected), StringComparison.Ordinal);
                linkDetail = linkActive == true ? $"The gateway {gateway.Name} reads {device.Name}." : $"The gateway {gateway.Name} is not connected to {device.Name} (state: {connection.State}).";
            }
        }

        var (inputState, inputDetail) = deviceFacts.RunsModels == true
            ? await DirectInputAsync(device, model, ct)
            : deviceFacts.RunsModels == false ? await MappedInputAsync(device, model, ct) : (InputDataState.Unknown, null);

        var report = ModelDeviceCompatibility.Evaluate(model.Requirements, new SourceFacts(deviceFacts, inputState, inputDetail, gatewayFacts, linkActive, linkDetail));

        // Where a fact came from, said only where that fact decided something.
        foreach (var (owner, capability) in ignored.DistinctBy(i => i.Capability.Id))
        {
            if (CheckOf(capability.Name) is { } check && report.Checks.Any(c => c.Check == check && c.Outcome == CheckOutcome.Unknown))
            {
                extra.Add(new CompatibilityCheck("capability_source", CheckOutcome.Unknown,
                    $"{owner}: {capability.Name} = {capability.Value} is recorded as unverified and was not used. Confirm it as administrator or run discovery."));
            }
        }

        foreach (var (owner, capability) in used.Where(u => u.Capability.Source == CapabilitySource.Manufacturer).DistinctBy(u => u.Capability.Id))
        {
            if (CheckOf(capability.Name) is { } check && report.Checks.Any(c => c.Check == check && c.Outcome is CheckOutcome.Pass or CheckOutcome.Warning))
            {
                extra.Add(new CompatibilityCheck("capability_source", CheckOutcome.Warning,
                    $"{owner}: {capability.Name} = {capability.Value} comes from the manufacturer's data, not from the device itself."));
            }
        }

        report = ModelDeviceCompatibility.With(report, extra);
        var now = clock.GetUtcNow();
        var checks = report.Checks.Select(c => new CompatibilityCheckDto(c.Check, c.Outcome.ToString(), c.Reason)).ToList();
        var path = report.Path.ToString();
        var stored = await db.ModelDeviceCompatibilityResults.SingleOrDefaultAsync(r => r.ModelVersionId == model.VersionId && r.DeviceId == deviceId, ct);
        if (stored is null)
        {
            stored = new ModelDeviceCompatibilityResult { ModelVersionId = model.VersionId, DeviceId = deviceId, Result = report.Code, ExecutionPath = path };
            db.ModelDeviceCompatibilityResults.Add(stored);
        }

        stored.Result = report.Code;
        stored.ExecutionPath = path;
        stored.ExecutionDeviceId = report.ExecutionDeviceId;
        stored.Checks = JsonDefaults.Serialize(checks);
        stored.EvaluatedAt = now;
        stored.EvaluatedBy = actor.UserId;
        await db.SaveChangesAsync(ct);

        var executorName = report.ExecutionDeviceId == device.Id ? device.Name : report.ExecutionDeviceId == gateway?.Id ? gateway?.Name : null;
        return new DeviceCompatibilityDto(model.VersionId, model.ModelName, model.Version, device.Id, device.DeviceCode, device.Name, RegistryService.ModeCode(device.Mode), report.Code, path,
            report.ExecutionDeviceId, executorName, checks, now);
    }

    private static string? CheckOf(string capability) =>
        CheckOfCapability.TryGetValue(capability, out var check) ? check : capability.StartsWith(CapabilityNames.MaxOpsetPrefix, StringComparison.Ordinal) ? "operator_set" : null;

    /// <summary>The facts of one device as the engine wants them. Discovered and administrator values are used, manufacturer values are used and named, unverified ones are left out.</summary>
    private async Task<ExecutorFacts> FactsAsync(DeviceRow device, ModelRequirements model, List<(string, DeviceCapability)> used, List<(string, DeviceCapability)> ignored, List<CompatibilityCheck> extra, CancellationToken ct)
    {
        var rows = await db.DeviceCapabilities.AsNoTracking().Where(c => c.DeviceId == device.Id).ToListAsync(ct);
        string? Value(string name)
        {
            var row = rows.FirstOrDefault(c => c.Name == name);
            if (row is null)
            {
                return null;
            }

            if (row.Source == CapabilitySource.Unverified)
            {
                ignored.Add((device.Name, row));
                return null;
            }

            used.Add((device.Name, row));
            return row.Value;
        }

        // A device the agent enrolled reported its hardware then; that is used where no capability row exists yet.
        var reported = new Dictionary<string, string>(StringComparer.Ordinal);
        if (device.Mode == DeviceIntegrationMode.NativeEdgeAgent)
        {
            HardwareInfo? hardware = null;
            try
            {
                using var document = JsonDocument.Parse(device.HardwareInfo);
                if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.EnumerateObject().Any())
                {
                    hardware = document.RootElement.Deserialize<HardwareInfo>(JsonDefaults.Options);
                }
            }
            catch (JsonException)
            {
                // No hardware facts: the checks that need them answer "not known".
            }

            reported = AgentFacts.FromHardware(hardware, device.OsVersion);
        }

        string? Fact(string name) => Value(name) ?? reported.GetValueOrDefault(name);

        bool? runs = Fact(CapabilityNames.LocalAiExecution) is { } flag && bool.TryParse(flag, out var parsed) ? parsed : device.Mode == DeviceIntegrationMode.NativeEdgeAgent ? true : null;
        IReadOnlyList<string>? runtimes = List(Value(CapabilityNames.Runtimes));
        if (runtimes is null && device.Mode == DeviceIntegrationMode.NativeEdgeAgent)
        {
            // The device class is the administrator's statement of what the agent on this hardware carries.
            var fromClass = new List<string>();
            if (device.ClassFormats.Contains(ModelFormat.Onnx))
            {
                fromClass.Add("onnxruntime");
            }

            if (device.ClassFormats.Contains(ModelFormat.Tflite) && device.ClassPython)
            {
                fromClass.Add("tflite");
            }

            runtimes = fromClass.Count > 0 ? fromClass : null;
        }

        Dictionary<string, long>? opsets = null;
        foreach (var row in rows.Where(c => c.Name.StartsWith(CapabilityNames.MaxOpsetPrefix, StringComparison.Ordinal)))
        {
            if (Value(row.Name) is { } text && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var highest))
            {
                (opsets ??= new Dictionary<string, long>(StringComparer.Ordinal))[row.Name[CapabilityNames.MaxOpsetPrefix.Length..]] = highest;
            }
        }

        if (opsets is null && Value(CapabilityNames.OnnxRuntimeVersion) is { } runtimeVersion)
        {
            if (OnnxRuntimeSupport.For(runtimeVersion) is { } support)
            {
                opsets = new Dictionary<string, long>(StringComparer.Ordinal);
                foreach (var (domain, highest) in new[] { (OnnxRuntimeSupport.StandardDomain, support.AiOnnx), (OnnxRuntimeSupport.MlDomain, support.AiOnnxMl) })
                {
                    // A release newer than the published table is known to run what the table's newest release runs; above that nothing is known.
                    if (support.Exact || !model.Opsets.TryGetValue(domain, out var needed) || needed <= highest)
                    {
                        opsets[domain] = highest;
                    }
                }

                extra.Add(new CompatibilityCheck("operator_set_basis", CheckOutcome.Pass, $"{device.Name}: {support.Basis}"));
            }
            else
            {
                extra.Add(new CompatibilityCheck("operator_set_basis", CheckOutcome.Unknown, $"{device.Name} reports ONNX Runtime {runtimeVersion}, which is not in the platform's table of runtime releases."));
            }
        }

        long? freeStorage = Number(Value(CapabilityNames.StorageFreeMb));
        if (device.Mode == DeviceIntegrationMode.NativeEdgeAgent)
        {
            var latest = await db.DeviceLatestTelemetry.AsNoTracking().Where(t => t.DeviceId == device.Id).Select(t => new { t.DiskTotalMb, t.DiskUsedMb }).SingleOrDefaultAsync(ct);
            if (latest is { DiskTotalMb: > 0 })
            {
                freeStorage = Math.Max(0, latest.DiskTotalMb - latest.DiskUsedMb);
            }
        }

        return new ExecutorFacts(device.Id, device.Name, runs, Fact(CapabilityNames.Architecture) is { } architecture ? AgentFacts.Architecture(architecture) : device.Mode == DeviceIntegrationMode.NativeEdgeAgent ? AgentFacts.Architecture(device.ClassArchitecture) : null,
            Fact(CapabilityNames.OperatingSystem), runtimes, opsets, List(Value(CapabilityNames.ExecutionProviders)), Number(Fact(CapabilityNames.MemoryMb)), freeStorage);
    }

    private static List<string>? List(string? value) => value is null ? null : [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static long? Number(string? value) => value is not null && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? (long)number : null;

    // ------------------------------------------------------------------ does the device's data fit the model

    /// <summary>A device that runs the model itself feeds it from its own sensor source. What the platform has seen of that decides.</summary>
    private async Task<(InputDataState, string?)> DirectInputAsync(DeviceRow device, LoadedModel model, CancellationToken ct)
    {
        var evidence = await db.InferenceTelemetry.AsNoTracking().Where(t => t.DeviceId == device.Id && t.ModelVersionId == model.VersionId && t.SuccessCount > 0)
            .GroupBy(t => 1).Select(g => new { Count = g.Sum(t => (long)t.SuccessCount), Last = g.Max(t => t.WindowEnd) }).SingleOrDefaultAsync(ct);
        if (evidence is not null)
        {
            return (InputDataState.Matches, string.Create(CultureInfo.InvariantCulture, $"{device.Name} has already run this version on its own data: {evidence.Count} successful inferences, the last at {evidence.Last:u}."));
        }

        var source = DeviceMappingSource(device.Configuration);
        if (model.Inputs.Count == 0)
        {
            return (InputDataState.Unknown, "The inputs of the model are not known.");
        }

        if (source != SensorSources.System)
        {
            return (InputDataState.Unknown, $"{device.Name} feeds its model from the \"{source ?? "not configured"}\" source. The platform does not know which values that source delivers and has not seen the device run this version.");
        }

        var input = model.Inputs[0];
        var sample = input.Shape.Count == 0 ? [] : input.Shape.Skip(input.Shape.Count > 1 ? 1 : 0).ToList();
        if (model.Inputs.Count > 1 || sample.Count == 0 || sample.Any(d => d is null))
        {
            return (InputDataState.Unknown, $"{device.Name} reads {SensorSources.SystemFeatureCount} metrics of its own machine per sample; the model's input size is open or it has several inputs, so the fit cannot be checked before it runs.");
        }

        var expected = sample.Aggregate(1L, (total, d) => total * d!.Value);
        return expected == SensorSources.SystemFeatureCount
            ? (InputDataState.Matches, $"{device.Name} reads {SensorSources.SystemFeatureCount} metrics of its own machine per sample, and the model input \"{input.Name}\" takes {expected} values.")
            : (InputDataState.Mismatch, $"{device.Name} reads {SensorSources.SystemFeatureCount} metrics of its own machine per sample; the model input \"{input.Name}\" takes {expected} values.");
    }

    private static string? DeviceMappingSource(string configuration)
    {
        try
        {
            using var document = JsonDocument.Parse(configuration);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("sensorSource", out var source) && source.ValueKind == JsonValueKind.String
                ? source.GetString()
                : SensorSources.System; // the agent's default when nothing else was configured
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A device read through an adapter needs a mapping from its metrics to the model input, and the metrics must really arrive.</summary>
    private async Task<(InputDataState, string?)> MappedInputAsync(DeviceRow device, LoadedModel model, CancellationToken ct)
    {
        var mappings = await db.DeviceInputMappings.AsNoTracking().Where(m => m.DeviceId == device.Id && m.ModelId == model.ModelId).ToListAsync(ct);
        if (mappings.Count == 0)
        {
            return (InputDataState.NoMapping, $"No mapping from the metrics of {device.Name} to the inputs of {model.ModelName} is configured.");
        }

        if (model.Inputs.Count == 0)
        {
            return (InputDataState.Unknown, "The inputs of the model are not known, so the mapping cannot be checked.");
        }

        var now = clock.GetUtcNow();
        var readings = await ReadingStore.LatestAsync(db, device.Id, ct);
        var envelopes = readings.Select(ReadingStore.ToEnvelope).ToList();
        var structural = new List<string>();
        var missing = new List<string>();
        var waiting = new List<string>();
        var preprocessing = false;
        foreach (var input in model.Inputs)
        {
            var row = mappings.FirstOrDefault(m => m.ModelInput == input.Name);
            if (row is null)
            {
                structural.Add($"the model input \"{input.Name}\" has no mapping");
                continue;
            }

            var mapping = ReadingStore.ToMapping(row);
            structural.AddRange(InputMapper.Check(mapping, input).Select(p => p.Message));
            preprocessing |= mapping.Fields.Any(f => f.Scale != 1 || f.Offset != 0);
            foreach (var problem in InputMapper.Map(mapping, envelopes, now).Problems)
            {
                (problem.Code is "metric_missing" or "unit_mismatch" or "value_not_numeric" ? missing : waiting).Add($"{problem.Metric}: {problem.Message}");
            }
        }

        if (structural.Count > 0 || missing.Count > 0)
        {
            return (InputDataState.Mismatch, "The mapping does not fit: " + string.Join(" ", structural.Concat(missing).Take(6)));
        }

        if (waiting.Count > 0)
        {
            return (InputDataState.Unknown, "The mapping is complete, but usable values are not arriving now: " + string.Join(" ", waiting.Take(6)));
        }

        return preprocessing
            ? (InputDataState.NeedsPreprocessing, $"Every model input is filled from current readings of {device.Name}, after the scaling the mapping defines.")
            : (InputDataState.Matches, $"Every model input is filled from current readings of {device.Name}.");
    }
}
