using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Domain.Rules;
using EdgeAI.Domain.StateMachines;
using EdgeAI.Shared.Constants;
using EdgeAI.Shared.Security;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Models;

public interface IModelService
{
    Task<PagedResult<ModelDto>> ListAsync(ModelListQuery query, CancellationToken ct);
    Task<ModelDto> GetAsync(Guid id, CancellationToken ct);
    Task<ModelDto> CreateAsync(CreateModelRequest request, CancellationToken ct);
    Task<ModelDto> UpdateAsync(Guid id, UpdateModelRequest request, CancellationToken ct);

    Task<IReadOnlyList<ModelVersionDto>> ListVersionsAsync(Guid modelId, CancellationToken ct);
    Task<ModelVersionDto> GetVersionAsync(Guid modelId, Guid versionId, CancellationToken ct);
    Task<ModelVersionDto> UploadVersionAsync(Guid modelId, CreateModelVersionRequest request, UploadedFile file, CancellationToken ct);
    Task<ModelVersionDto> UpdateVersionAsync(Guid modelId, Guid versionId, UpdateModelVersionRequest request, CancellationToken ct);
    Task<ModelVersionDto> ReleaseAsync(Guid modelId, Guid versionId, CancellationToken ct);
    Task<ModelVersionDto> DeprecateAsync(Guid modelId, Guid versionId, CancellationToken ct);
    Task<ModelVersionDto> RevokeAsync(Guid modelId, Guid versionId, string reason, CancellationToken ct);
    Task<string> GetManifestJsonAsync(Guid modelId, Guid versionId, CancellationToken ct);
    Task<DownloadLinkDto> GetDownloadLinkAsync(Guid modelId, Guid versionId, Func<Guid, Uri> apiStreamUrl, CancellationToken ct);
    Task<StoredObject> OpenPackageAsync(Guid modelId, Guid versionId, CancellationToken ct);
    Task<CompatibilityDto> GetCompatibilityAsync(Guid modelId, Guid versionId, CancellationToken ct);
}

public sealed class ModelService(IEdgeAiDbContext db, IObjectStorage storage, ISystemConfigReader config, IAuditWriter audit, ICurrentActor actor, IModelInspectionService inspection, TimeProvider clock) : IModelService
{
    private static readonly IReadOnlyDictionary<string, System.Linq.Expressions.Expression<Func<Model, object>>> Sortable =
        new Dictionary<string, System.Linq.Expressions.Expression<Func<Model, object>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = m => m.Name,
            ["taskType"] = m => m.TaskType,
            ["status"] = m => m.Status,
            ["createdAt"] = m => m.CreatedAt,
            ["updatedAt"] = m => m.UpdatedAt,
        };

    private static readonly System.Linq.Expressions.Expression<Func<Model, ModelDto>> ModelProjection = m => new ModelDto(
        m.Id, m.Name, m.Description, m.TaskType, m.Status, m.Versions.Count,
        m.Versions.OrderByDescending(v => v.CreatedAt).Select(v => v.Version).FirstOrDefault(),
        m.CreatedAt, m.UpdatedAt);

    // ---------------------------------------------------------------- models

    public async Task<PagedResult<ModelDto>> ListAsync(ModelListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = db.Models.AsNoTracking();
        if (query.Status is { } status) q = q.Where(m => m.Status == status);
        if (!string.IsNullOrWhiteSpace(query.TaskType)) q = q.Where(m => m.TaskType == query.TaskType);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.ToUpperInvariant();
            q = q.Where(m => m.Name.ToUpper().Contains(s) || (m.Description != null && m.Description.ToUpper().Contains(s)));
        }

        return await q.ApplySort(query, Sortable, x => x.OrderBy(m => m.Name)).Select(ModelProjection).ToPagedResultAsync(query, ct);
    }

    public async Task<ModelDto> GetAsync(Guid id, CancellationToken ct) =>
        await db.Models.AsNoTracking().Where(m => m.Id == id).Select(ModelProjection).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Model", id);

    public async Task<ModelDto> CreateAsync(CreateModelRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await db.Models.AnyAsync(m => m.Name == request.Name, ct))
        {
            throw new ConflictException($"A model named '{request.Name}' already exists.");
        }

        var now = clock.GetUtcNow();
        var model = new Model { Name = request.Name, Description = request.Description, TaskType = request.TaskType, CreatedBy = actor.RequiredUserId, CreatedAt = now, UpdatedAt = now };
        db.Models.Add(model);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("model.create", "Model", model.Id, AuditOutcome.Success, new { model.Name, model.TaskType }), ct);
        return await GetAsync(model.Id, ct);
    }

    public async Task<ModelDto> UpdateAsync(Guid id, UpdateModelRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = await db.Models.SingleOrDefaultAsync(m => m.Id == id, ct) ?? throw new NotFoundException("Model", id);
        model.Description = request.Description;
        model.Status = request.Status;
        model.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("model.update", "Model", id, AuditOutcome.Success, new { request.Status }), ct);
        return await GetAsync(id, ct);
    }

    // -------------------------------------------------------------- versions

    public async Task<IReadOnlyList<ModelVersionDto>> ListVersionsAsync(Guid modelId, CancellationToken ct)
    {
        await EnsureModelAsync(modelId, ct);
        var versions = await VersionQuery().Where(v => v.ModelId == modelId).OrderByDescending(v => v.CreatedAt).ToListAsync(ct);
        return versions.Select(ToDto).ToList();
    }

    public async Task<ModelVersionDto> GetVersionAsync(Guid modelId, Guid versionId, CancellationToken ct) =>
        ToDto(await LoadVersionAsync(modelId, versionId, tracking: false, ct));

    public async Task<ModelVersionDto> UploadVersionAsync(Guid modelId, CreateModelVersionRequest request, UploadedFile file, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(file);

        var model = await db.Models.SingleOrDefaultAsync(m => m.Id == modelId, ct) ?? throw new NotFoundException("Model", modelId);
        if (model.Status != ModelStatus.Active)
        {
            throw new BusinessRuleException("Versions cannot be added to an archived model.");
        }

        if (await db.ModelVersions.AnyAsync(v => v.ModelId == modelId && v.Version == request.Version, ct))
        {
            throw new ConflictException($"Version '{request.Version}' already exists for this model.");
        }

        var inputs = SpecParsing.ParseTensorSpecs(request.InputSpec, "inputSpec");
        var outputs = SpecParsing.ParseTensorSpecs(request.OutputSpec, "outputSpec");
        var baseline = SpecParsing.ParseBaseline(request.BaselineStats);
        var classes = await ResolveClassesAsync(request.TargetDeviceClassIds, ct);

        // ---- file validation: size, extension, content (magic bytes / structure)
        var maxMb = await config.GetIntAsync(SystemConfigKeys.UploadMaxModelSizeMb, 512, ct);
        if (file.Length <= 0 || file.Length > maxMb * 1024L * 1024L)
        {
            throw new ValidationException([new ValidationFailure("file", $"File must be between 1 byte and {maxMb} MB.")]);
        }

        var allowedJson = await config.GetStringAsync(SystemConfigKeys.UploadAllowedExtensions, "[\"onnx\",\"tflite\"]", ct);
        var allowed = System.Text.Json.JsonSerializer.Deserialize<string[]>(allowedJson) ?? ["onnx", "tflite"];
        var extension = Path.GetExtension(file.FileName).TrimStart('.').ToLowerInvariant();
        if (!allowed.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            throw new ValidationException([new ValidationFailure("file", $"Extension '.{extension}' is not accepted. Allowed: {string.Join(", ", allowed.Select(a => "." + a))}.")]);
        }

        var declared = request.Format ?? (extension == "tflite" ? ModelFormat.Tflite : ModelFormat.Onnx);
        var objectKey = $"models/{modelId}/{Guid.CreateVersion7()}.{extension}";
        string checksum;
        await using (var source = file.OpenRead())
        {
            var header = new byte[(int)Math.Min(ModelFileInspector.HeaderBytesToRead, file.Length)];
            var read = await source.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
            var inspection = ModelFileInspector.Inspect(header.AsSpan(0, read), file.Length, declared);
            if (!inspection.IsValid)
            {
                throw new ValidationException([new ValidationFailure("file", inspection.Detail)]);
            }

            if (ExtensionFor(inspection.Format!.Value) != extension)
            {
                throw new ValidationException([new ValidationFailure("file", $"File content is {inspection.Format} but the extension is .{extension}.")]);
            }

            // Hash and store in one pass over the stream (header bytes already consumed are replayed).
            await using var replay = new ConcatStream(header.AsMemory(0, read), source);
            await using var hashing = new HashingReadStream(replay);
            await storage.PutAsync(objectKey, hashing, "application/octet-stream", ct);
            checksum = hashing.Sha256Hex;
            if (hashing.BytesRead != file.Length)
            {
                await storage.DeleteAsync(objectKey, ct);
                throw new ValidationException([new ValidationFailure("file", $"Declared length {file.Length} does not match the uploaded content ({hashing.BytesRead} bytes).")]);
            }
        }

        var duplicate = await db.ModelVersions.AsNoTracking().Where(v => v.ChecksumSha256 == checksum).Select(v => new { v.ModelId, v.Version }).FirstOrDefaultAsync(ct);
        if (duplicate is not null)
        {
            await storage.DeleteAsync(objectKey, ct);
            throw new ConflictException($"An identical file is already registered as version '{duplicate.Version}' of model {duplicate.ModelId}.");
        }

        var now = clock.GetUtcNow();
        var version = new ModelVersion
        {
            ModelId = modelId,
            Version = request.Version,
            Format = declared,
            InputSpec = SpecParsing.Normalize(inputs),
            OutputSpec = SpecParsing.Normalize(outputs),
            BaselineStats = baseline is null ? null : SpecParsing.Normalize(baseline),
            FileObjectKey = objectKey,
            OriginalFileName = Path.GetFileName(file.FileName),
            FileSizeBytes = file.Length,
            ChecksumSha256 = checksum,
            ReleaseNotes = request.ReleaseNotes,
            CreatedBy = actor.RequiredUserId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        foreach (var c in classes)
        {
            version.CompatibleClasses.Add(new DeviceModelCompatibility { DeviceClassId = c.Id });
        }

        db.ModelVersions.Add(version);
        model.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("model.version.upload", "ModelVersion", version.Id, AuditOutcome.Success,
            new { modelId, request.Version, Format = declared, file.Length, Sha256 = checksum, Classes = classes.Select(c => c.Code) }), ct);
        // The file is read once more for what it really contains: operator sets, inputs, outputs, and whether the form above matches it.
        await inspection.EnsureInspectedAsync(version.Id, ct);
        return await GetVersionAsync(modelId, version.Id, ct);
    }

    public async Task<ModelVersionDto> UpdateVersionAsync(Guid modelId, Guid versionId, UpdateModelVersionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var version = await LoadVersionAsync(modelId, versionId, tracking: true, ct);
        if (!ModelVersionLifecycle.IsEditable(version.Status))
        {
            throw new BusinessRuleException($"Version is {version.Status}; specifications can only change before release.");
        }

        var inputs = SpecParsing.ParseTensorSpecs(request.InputSpec, "inputSpec");
        var outputs = SpecParsing.ParseTensorSpecs(request.OutputSpec, "outputSpec");
        var baseline = SpecParsing.ParseBaseline(request.BaselineStats);
        var classes = await ResolveClassesAsync(request.TargetDeviceClassIds, ct);

        version.InputSpec = SpecParsing.Normalize(inputs);
        version.OutputSpec = SpecParsing.Normalize(outputs);
        version.BaselineStats = baseline is null ? null : SpecParsing.Normalize(baseline);
        version.ReleaseNotes = request.ReleaseNotes;
        version.UpdatedAt = clock.GetUtcNow();
        version.CompatibleClasses.Clear();
        foreach (var c in classes)
        {
            version.CompatibleClasses.Add(new DeviceModelCompatibility { ModelVersionId = version.Id, DeviceClassId = c.Id });
        }

        // The manifest embeds specs and classes, so an existing package no longer describes the version: back to Uploaded.
        if (version.Status != ModelVersionStatus.Uploaded)
        {
            ModelVersionLifecycle.EnsureTransition(version.Status, ModelVersionStatus.Uploaded);
            version.Status = ModelVersionStatus.Uploaded;
            foreach (var p in version.Packages.Where(p => p.IsCurrent))
            {
                p.IsCurrent = false;
            }
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("model.version.update", "ModelVersion", versionId, AuditOutcome.Success, new { Classes = classes.Select(c => c.Code), RepackagingRequired = true }), ct);
        return await GetVersionAsync(modelId, versionId, ct);
    }

    public async Task<ModelVersionDto> ReleaseAsync(Guid modelId, Guid versionId, CancellationToken ct)
    {
        var version = await LoadVersionAsync(modelId, versionId, tracking: true, ct);
        ModelVersionLifecycle.EnsureTransition(version.Status, ModelVersionStatus.Released);
        var current = version.Packages.SingleOrDefault(p => p.IsCurrent) ?? throw new BusinessRuleException("No current package.");
        if (!current.Signatures.Any(s => s.VerificationStatus == SignatureVerificationStatus.Verified))
        {
            throw new BusinessRuleException("The current package has no verified signature.");
        }

        if (await config.GetBoolAsync(SystemConfigKeys.EvaluationRequiredForRelease, false, ct)
            && !await db.ModelEvaluations.Where(e => e.ModelVersionId == versionId).OrderByDescending(e => e.CreatedAt).Select(e => e.Passed).FirstOrDefaultAsync(ct))
        {
            throw new BusinessRuleException("evaluation_required", "The version needs a passed evaluation before it can be released.");
        }

        var now = clock.GetUtcNow();
        version.Status = ModelVersionStatus.Released;
        version.ReleasedAt = now;
        version.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("model.version.release", "ModelVersion", versionId, AuditOutcome.Success, new { version.Version, PackageId = current.Id }), ct);
        return await GetVersionAsync(modelId, versionId, ct);
    }

    public async Task<ModelVersionDto> DeprecateAsync(Guid modelId, Guid versionId, CancellationToken ct)
    {
        var version = await LoadVersionAsync(modelId, versionId, tracking: true, ct);
        ModelVersionLifecycle.EnsureTransition(version.Status, ModelVersionStatus.Deprecated);
        version.Status = ModelVersionStatus.Deprecated;
        version.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("model.version.deprecate", "ModelVersion", versionId, AuditOutcome.Success, new { version.Version }), ct);
        return await GetVersionAsync(modelId, versionId, ct);
    }

    public async Task<ModelVersionDto> RevokeAsync(Guid modelId, Guid versionId, string reason, CancellationToken ct)
    {
        var version = await LoadVersionAsync(modelId, versionId, tracking: true, ct);
        ModelVersionLifecycle.EnsureTransition(version.Status, ModelVersionStatus.Revoked);
        version.Status = ModelVersionStatus.Revoked;
        version.UpdatedAt = clock.GetUtcNow();
        foreach (var s in version.Packages.SelectMany(p => p.Signatures))
        {
            s.VerificationStatus = SignatureVerificationStatus.Failed;
            s.VerificationDetail = Truncate("Revoked: " + reason, 1024);
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("model.version.revoke", "ModelVersion", versionId, AuditOutcome.Success, new { version.Version, reason }), ct);
        return await GetVersionAsync(modelId, versionId, ct);
    }

    public async Task<string> GetManifestJsonAsync(Guid modelId, Guid versionId, CancellationToken ct)
    {
        var package = await db.ModelPackages.AsNoTracking()
            .Where(p => p.ModelVersionId == versionId && p.ModelVersion.ModelId == modelId && p.IsCurrent)
            .Select(p => p.Manifest).SingleOrDefaultAsync(ct);
        return package ?? throw new NotFoundException("Current package for model version", versionId);
    }

    public async Task<DownloadLinkDto> GetDownloadLinkAsync(Guid modelId, Guid versionId, Func<Guid, Uri> apiStreamUrl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(apiStreamUrl);
        var package = await CurrentPackageAsync(modelId, versionId, ct);
        var ttl = TimeSpan.FromSeconds(await config.GetIntAsync(SystemConfigKeys.PackageDownloadUrlTtlSeconds, 300, ct));
        var presigned = await storage.TryGetPresignedDownloadUrlAsync(package.PackageObjectKey, ttl, ct);
        return new DownloadLinkDto(presigned ?? apiStreamUrl(package.Id), clock.GetUtcNow() + ttl, package.PackageSha256, package.SizeBytes, package.Id);
    }

    public async Task<StoredObject> OpenPackageAsync(Guid modelId, Guid versionId, CancellationToken ct)
    {
        var package = await CurrentPackageAsync(modelId, versionId, ct);
        return await storage.GetAsync(package.PackageObjectKey, ct);
    }

    public async Task<CompatibilityDto> GetCompatibilityAsync(Guid modelId, Guid versionId, CancellationToken ct)
    {
        var version = await LoadVersionAsync(modelId, versionId, tracking: false, ct);
        var targeted = version.CompatibleClasses.Select(c => c.DeviceClassId).ToList();
        var classes = await db.DeviceClasses.AsNoTracking().OrderBy(c => c.Code).ToListAsync(ct);
        var deviceCounts = await db.Devices.AsNoTracking().GroupBy(d => d.DeviceClassId).Select(g => new { ClassId = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.ClassId, x => x.Count, ct);

        var classRows = classes.Select(c =>
        {
            var verdict = CompatibilityRule.Evaluate(version, c, targeted);
            return new DeviceClassCompatibilityDto(c.Id, c.Code, c.Name, targeted.Contains(c.Id), verdict.IsCompatible, verdict.Reason, deviceCounts.GetValueOrDefault(c.Id));
        }).ToList();
        var compatibleClassIds = classRows.Where(r => r.IsCompatible).Select(r => r.Id).ToHashSet();

        var groups = await db.DeviceGroups.AsNoTracking().OrderBy(g => g.Name)
            .Select(g => new { g.Id, g.Name, ClassIds = g.DeviceMappings.Select(m => m.Device.DeviceClassId).ToList() })
            .ToListAsync(ct);
        var groupRows = groups.Select(g => new GroupCompatibilityDto(g.Id, g.Name, g.ClassIds.Count, g.ClassIds.Count(compatibleClassIds.Contains))).ToList();
        return new CompatibilityDto(classRows, groupRows);
    }

    // --------------------------------------------------------------- helpers

    private IQueryable<ModelVersion> VersionQuery() => db.ModelVersions
        .Include(v => v.Model)
        .Include(v => v.CompatibleClasses).ThenInclude(c => c.DeviceClass)
        .Include(v => v.Packages).ThenInclude(p => p.Signatures);

    private async Task<ModelVersion> LoadVersionAsync(Guid modelId, Guid versionId, bool tracking, CancellationToken ct)
    {
        var q = tracking ? VersionQuery() : VersionQuery().AsNoTracking();
        return await q.SingleOrDefaultAsync(v => v.Id == versionId && v.ModelId == modelId, ct) ?? throw new NotFoundException("ModelVersion", versionId);
    }

    private async Task<ModelPackage> CurrentPackageAsync(Guid modelId, Guid versionId, CancellationToken ct) =>
        await db.ModelPackages.AsNoTracking().SingleOrDefaultAsync(p => p.ModelVersionId == versionId && p.ModelVersion.ModelId == modelId && p.IsCurrent, ct)
        ?? throw new NotFoundException("Current package for model version", versionId);

    private async Task EnsureModelAsync(Guid modelId, CancellationToken ct)
    {
        if (!await db.Models.AnyAsync(m => m.Id == modelId, ct))
        {
            throw new NotFoundException("Model", modelId);
        }
    }

    private async Task<List<DeviceClass>> ResolveClassesAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToList();
        var classes = await db.DeviceClasses.AsNoTracking().Where(c => distinct.Contains(c.Id)).ToListAsync(ct);
        if (classes.Count != distinct.Count)
        {
            var missing = distinct.Except(classes.Select(c => c.Id));
            throw new ValidationException([new ValidationFailure("targetDeviceClassIds", "Unknown device class id(s): " + string.Join(", ", missing))]);
        }

        return classes;
    }

    internal static ModelVersionDto ToDto(ModelVersion v)
    {
        var current = v.Packages.SingleOrDefault(p => p.IsCurrent);
        var signature = current?.Signatures.OrderByDescending(s => s.SignedAt).FirstOrDefault();
        return new ModelVersionDto(
            v.Id, v.ModelId, v.Model.Name, v.Version, v.Format, v.Status,
            SpecParsing.ReadTensorSpecs(v.InputSpec), SpecParsing.ReadTensorSpecs(v.OutputSpec), v.BaselineStats is not null,
            v.OriginalFileName, v.FileSizeBytes, v.ChecksumSha256, v.ReleaseNotes,
            v.CompatibleClasses.OrderBy(c => c.DeviceClass.Code).Select(c => new DeviceClassRefDto(c.DeviceClassId, c.DeviceClass.Code, c.DeviceClass.Name)).ToList(),
            current is null ? null : new PackageSummaryDto(current.Id, current.ManifestSha256, current.PackageSha256, current.SizeBytes, current.IsCurrent, current.CreatedAt),
            signature is null ? null : new SignatureDto(signature.Id, signature.Algorithm, signature.KeyId, signature.SignedAt, signature.VerificationStatus, signature.VerifiedAt, signature.VerificationDetail),
            v.CreatedAt, v.UpdatedAt, v.ReleasedAt);
    }

    internal static string ExtensionFor(ModelFormat format) => format == ModelFormat.Tflite ? "tflite" : "onnx";

    internal static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
