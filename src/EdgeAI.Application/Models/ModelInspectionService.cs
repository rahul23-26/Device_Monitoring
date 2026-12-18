using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Models;

public sealed record ModelTensorDto(int Ordinal, string Name, string ElementType, JsonElement? Shape, string Kind);

public sealed record ModelValidationDto(string Check, string Outcome, string Detail, DateTimeOffset ValidatedAt);

/// <summary>What the file of a model version contains. <see cref="Inspected"/> is false when the file has not been or cannot be read; every other field is then null or empty.</summary>
public sealed record ModelInspectionDto(
    Guid ModelVersionId, string Format, bool Inspected, long? IrVersion, string? ProducerName, string? ProducerVersion, string? Domain, string? GraphName, string? Description,
    JsonElement? Opsets, JsonElement? Operators, int? NodeCount, int? InitializerCount, long? InitializerElements, JsonElement? ExternalFiles, JsonElement? Properties, DateTimeOffset? ExtractedAt,
    IReadOnlyList<ModelTensorDto> Inputs, IReadOnlyList<ModelTensorDto> Outputs, IReadOnlyList<ModelValidationDto> Validation);

public interface IModelInspectionService
{
    Task<ModelInspectionDto> GetAsync(Guid modelId, Guid versionId, CancellationToken ct);

    /// <summary>Reads the stored file again and replaces what was recorded.</summary>
    Task<ModelInspectionDto> InspectAsync(Guid modelId, Guid versionId, CancellationToken ct);

    /// <summary>Inspects a version that has never been inspected. Used by the upload and by checks that need the facts.</summary>
    Task EnsureInspectedAsync(Guid versionId, CancellationToken ct);
}

/// <summary>
/// Reads the uploaded ONNX file itself and records what it contains: nothing is taken from the registration form.
/// Where the form and the file disagree, that is a failed validation, shown to the user.
/// </summary>
public sealed class ModelInspectionService(IEdgeAiDbContext db, IObjectStorage storage, TimeProvider clock) : IModelInspectionService
{
    public const string Pass = "Pass";
    public const string Warning = "Warning";
    public const string Fail = "Fail";
    public const string Unknown = "Unknown";

    public async Task<ModelInspectionDto> GetAsync(Guid modelId, Guid versionId, CancellationToken ct)
    {
        var version = await db.ModelVersions.AsNoTracking().Where(v => v.Id == versionId && v.ModelId == modelId).Select(v => new { v.Id, v.Format }).SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException("ModelVersion", versionId);
        var metadata = await db.ModelMetadata.AsNoTracking().SingleOrDefaultAsync(m => m.ModelVersionId == versionId, ct);
        var inputs = await db.ModelInputs.AsNoTracking().Where(t => t.ModelVersionId == versionId).OrderBy(t => t.Ordinal).ToListAsync(ct);
        var outputs = await db.ModelOutputs.AsNoTracking().Where(t => t.ModelVersionId == versionId).OrderBy(t => t.Ordinal).ToListAsync(ct);
        var validation = await db.ModelValidationResults.AsNoTracking().Where(r => r.ModelVersionId == versionId).OrderBy(r => r.Id).ToListAsync(ct);
        return new ModelInspectionDto(versionId, version.Format.ToString(), metadata is not null, metadata?.IrVersion, metadata?.ProducerName, metadata?.ProducerVersion, metadata?.Domain, metadata?.GraphName, metadata?.Description,
            Json(metadata?.Opsets), Json(metadata?.Operators), metadata?.NodeCount, metadata?.InitializerCount, metadata?.InitializerElements, Json(metadata?.ExternalFiles), Json(metadata?.Properties), metadata?.ExtractedAt,
            [.. inputs.Select(ToDto)], [.. outputs.Select(ToDto)], [.. validation.Select(r => new ModelValidationDto(r.CheckName, r.Outcome, r.Detail, r.ValidatedAt))]);
    }

    public async Task<ModelInspectionDto> InspectAsync(Guid modelId, Guid versionId, CancellationToken ct)
    {
        var version = await db.ModelVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId && v.ModelId == modelId, ct) ?? throw new NotFoundException("ModelVersion", versionId);
        await RunAsync(version, ct);
        return await GetAsync(modelId, versionId, ct);
    }

    public async Task EnsureInspectedAsync(Guid versionId, CancellationToken ct)
    {
        if (await db.ModelValidationResults.AnyAsync(r => r.ModelVersionId == versionId, ct))
        {
            return;
        }

        var version = await db.ModelVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId, ct) ?? throw new NotFoundException("ModelVersion", versionId);
        await RunAsync(version, ct);
    }

    private async Task RunAsync(ModelVersion version, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var results = new List<ModelValidationResult>();
        void Add(string check, string outcome, string detail) =>
            results.Add(new ModelValidationResult { ModelVersionId = version.Id, CheckName = check, Outcome = outcome, Detail = detail.Length > 1000 ? detail[..1000] : detail, ValidatedAt = now });

        OnnxModelInfo? info = null;
        if (version.Format != ModelFormat.Onnx)
        {
            Add("structure", Unknown, $"Only ONNX files are inspected; this version is {version.Format}. Its content is not known to the platform.");
        }
        else
        {
            try
            {
                info = await ReadAsync(version.FileObjectKey, ct);
                Add("structure", Pass, $"The file is a well-formed ONNX model: graph \"{info.GraphName ?? "(unnamed)"}\" with {info.NodeCount} node(s), IR version {info.IrVersion}.");
            }
            catch (OnnxFormatException ex)
            {
                Add("structure", Fail, "The file could not be read as an ONNX model: " + ex.Message);
            }
            catch (Exception ex) when (ex is IOException or FileNotFoundException or InvalidOperationException)
            {
                Add("structure", Unknown, "The stored file could not be opened: " + ex.Message);
            }
        }

        await db.ModelInputs.Where(t => t.ModelVersionId == version.Id).ExecuteDeleteAsync(ct);
        await db.ModelOutputs.Where(t => t.ModelVersionId == version.Id).ExecuteDeleteAsync(ct);
        await db.ModelValidationResults.Where(r => r.ModelVersionId == version.Id).ExecuteDeleteAsync(ct);
        await db.ModelMetadata.Where(m => m.ModelVersionId == version.Id).ExecuteDeleteAsync(ct);

        if (info is not null)
        {
            db.ModelMetadata.Add(new ModelMetadata
            {
                ModelVersionId = version.Id,
                IrVersion = info.IrVersion,
                ProducerName = Cut(info.ProducerName, 128),
                ProducerVersion = Cut(info.ProducerVersion, 64),
                Domain = Cut(info.Domain, 128),
                GraphName = Cut(info.GraphName, 256),
                Description = Cut(info.Description, 2000),
                Opsets = JsonDefaults.Serialize(info.Opsets.Select(o => new { domain = StandardName(o.Domain), version = o.Version })),
                Operators = JsonDefaults.Serialize(info.Operators.Select(o => new { domain = StandardName(o.Domain), type = o.Type, count = o.Count })),
                NodeCount = info.NodeCount,
                InitializerCount = info.InitializerCount,
                InitializerElements = info.InitializerElements,
                ExternalFiles = JsonDefaults.Serialize(info.ExternalFiles),
                Properties = JsonDefaults.Serialize(info.Metadata),
                ExtractedAt = now,
            });
            for (var i = 0; i < info.Inputs.Count; i++)
            {
                var value = info.Inputs[i];
                db.ModelInputs.Add(new ModelInput { ModelVersionId = version.Id, Ordinal = i, Name = Cut(value.Name, 256)!, ElementType = value.ElementType, Kind = value.Kind, Shape = ShapeJson(value) });
            }

            for (var i = 0; i < info.Outputs.Count; i++)
            {
                var value = info.Outputs[i];
                db.ModelOutputs.Add(new ModelOutput { ModelVersionId = version.Id, Ordinal = i, Name = Cut(value.Name, 256)!, ElementType = value.ElementType, Kind = value.Kind, Shape = ShapeJson(value) });
            }

            Validate(info, version, Add);
        }

        db.ModelValidationResults.AddRange(results);
        await db.SaveChangesAsync(ct);
    }

    private static void Validate(OnnxModelInfo info, ModelVersion version, Action<string, string, string> add)
    {
        var standard = info.Opsets.FirstOrDefault(o => StandardName(o.Domain) == OnnxRuntimeSupport.StandardDomain);
        add("operator_set", standard is null ? Fail : Pass, standard is null
            ? "The model imports no standard operator set (ai.onnx); a runtime cannot tell which operators it means."
            : "The model imports " + string.Join(", ", info.Opsets.Select(o => $"{StandardName(o.Domain)} {o.Version}")) + ".");

        var custom = info.Operators.Select(o => StandardName(o.Domain)).Where(d => d is not (OnnxRuntimeSupport.StandardDomain or OnnxRuntimeSupport.MlDomain)).Distinct(StringComparer.Ordinal).ToList();
        add("operators", custom.Count == 0 ? Pass : Warning, custom.Count == 0
            ? $"All {info.Operators.Sum(o => o.Count)} operator(s) are from the standard sets."
            : "The model uses operators outside the standard sets: " + string.Join(", ", custom) + ". A device needs a runtime that has them.");

        add("external_data", info.ExternalFiles.Count == 0 ? Pass : Fail, info.ExternalFiles.Count == 0
            ? "All weights are inside the file."
            : "The model keeps weights in separate file(s) that were not uploaded: " + string.Join(", ", info.ExternalFiles) + ".");

        if (info.Inputs.Count == 0 || info.Outputs.Count == 0)
        {
            add("signature", Fail, $"The graph declares {info.Inputs.Count} input(s) and {info.Outputs.Count} output(s); a model needs at least one of each.");
        }
        else
        {
            var open = info.Inputs.Where(i => i.Shape is null || i.Shape.Skip(1).Any(d => d.Value is null)).Select(i => i.Name).ToList();
            add("input_shapes", open.Count == 0 ? Pass : Warning, open.Count == 0
                ? "Every input declares its shape; only the first (batch) dimension may be open."
                : "These inputs leave dimensions other than the first one open, so the size of the data cannot be checked before it runs: " + string.Join(", ", open) + ".");
        }

        Compare("declared_inputs", "input", SpecParsing.ParseTensorSpecs(version.InputSpec, "inputSpec"), info.Inputs, add);
        Compare("declared_outputs", "output", SpecParsing.ParseTensorSpecs(version.OutputSpec, "outputSpec"), info.Outputs, add);
    }

    /// <summary>
    /// The registration form against the file. The package manifest is built from the form: a wrong name stops the model from loading on a
    /// device, and a wrong input type or size feeds it wrongly, so those fail. A different output type or shape does not stop it and is a warning.
    /// </summary>
    private static void Compare(string check, string label, IReadOnlyList<TensorSpecDto> declared, IReadOnlyList<OnnxValue> actual, Action<string, string, string> add)
    {
        var problems = new List<string>();
        var remarks = new List<string>();
        var details = label == "input" ? problems : remarks;
        foreach (var spec in declared)
        {
            var found = actual.FirstOrDefault(a => a.Name == spec.Name);
            if (found is null)
            {
                problems.Add($"the registration names the {label} \"{spec.Name}\"; the file has {(actual.Count == 0 ? "none" : string.Join(", ", actual.Select(a => $"\"{a.Name}\"")))}");
                continue;
            }

            if (!string.Equals(Dtype(found.ElementType), spec.Dtype, StringComparison.OrdinalIgnoreCase))
            {
                details.Add($"\"{spec.Name}\" is registered as {spec.Dtype}; the file says {Dtype(found.ElementType)}");
            }

            if (found.Shape is { } shape)
            {
                if (shape.Count != spec.Shape.Count)
                {
                    details.Add($"\"{spec.Name}\" is registered with shape [{string.Join(", ", spec.Shape)}]; the file says [{string.Join(", ", shape)}]");
                }
                else if (Enumerable.Range(0, shape.Count).Any(i => shape[i].Value is { } fixedSize && spec.Shape[i] > 0 && fixedSize != spec.Shape[i]))
                {
                    details.Add($"\"{spec.Name}\" is registered with shape [{string.Join(", ", spec.Shape)}]; the file says [{string.Join(", ", shape)}]");
                }
            }
        }

        add(check, problems.Count > 0 ? Fail : remarks.Count > 0 ? Warning : Pass, problems.Count + remarks.Count == 0
            ? $"The registered {label}(s) match the file."
            : "Registration and file differ: " + string.Join("; ", problems.Concat(remarks)) + ".");
    }

    private async Task<OnnxModelInfo> ReadAsync(string objectKey, CancellationToken ct)
    {
        using var stored = await storage.GetAsync(objectKey, ct);
        if (stored.Content.CanSeek)
        {
            return OnnxModelReader.Read(stored.Content);
        }

        // The reader skips over the weights and needs a stream it can move in: an object from remote storage is copied to disk first.
        var path = Path.Combine(Path.GetTempPath(), "edgeai-inspect-" + Guid.NewGuid().ToString("N") + ".onnx");
        try
        {
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.Asynchronous))
            {
                await stored.Content.CopyToAsync(file, ct);
                file.Position = 0;
                return OnnxModelReader.Read(file);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A dimension is written as its number, its symbol, or null when the model gives neither.</summary>
    private static string? ShapeJson(OnnxValue value) => value.Shape is null ? null : JsonSerializer.Serialize(value.Shape.Select(d => d.Value is { } size ? (object?)size : d.Symbol));

    private static ModelTensorDto ToDto(ModelTensor t) => new(t.Ordinal, t.Name, t.ElementType, Json(t.Shape), t.Kind);

    private static JsonElement? Json(string? json)
    {
        if (json is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>ONNX writes the standard operator set as an empty domain.</summary>
    public static string StandardName(string? domain) => string.IsNullOrEmpty(domain) ? OnnxRuntimeSupport.StandardDomain : domain;

    /// <summary>ONNX element type names in the words of the registration form.</summary>
    public static string Dtype(string elementType) => elementType switch
    {
        "float" => "float32",
        "double" => "float64",
        _ => elementType,
    };

    private static string? Cut(string? text, int length) => text is null ? null : text.Length > length ? text[..length] : text;
}
