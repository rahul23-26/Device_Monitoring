using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Domain.StateMachines;
using EdgeAI.Shared.Manifest;
using EdgeAI.Shared.Packaging;
using EdgeAI.Shared.Security;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Models;

public interface IPackagingService
{
    /// <summary>Builds manifest.json and the .edgepkg for a version, stores it and makes it the current package.</summary>
    Task<ModelVersionDto> PackageAsync(Guid modelId, Guid versionId, CancellationToken ct);
}

public sealed class PackagingService(IEdgeAiDbContext db, IObjectStorage storage, IAuditWriter audit, ICurrentActor actor, TimeProvider clock) : IPackagingService
{
    public const int DefaultHealthCheckLatencyMs = 2000;

    public async Task<ModelVersionDto> PackageAsync(Guid modelId, Guid versionId, CancellationToken ct)
    {
        var version = await db.ModelVersions
            .Include(v => v.Model)
            .Include(v => v.CompatibleClasses).ThenInclude(c => c.DeviceClass)
            .Include(v => v.Packages).ThenInclude(p => p.Signatures)
            .SingleOrDefaultAsync(v => v.Id == versionId && v.ModelId == modelId, ct) ?? throw new NotFoundException("ModelVersion", versionId);

        ModelVersionLifecycle.EnsureTransition(version.Status, ModelVersionStatus.Packaged);
        if (version.CompatibleClasses.Count == 0)
        {
            throw new BusinessRuleException("At least one target device class is required before packaging.");
        }

        // ---- model file: re-hash from storage so the manifest never trusts a stale checksum
        byte[] modelBytes;
        using (var stored = await storage.GetAsync(version.FileObjectKey, ct))
        {
            using var buffer = new MemoryStream();
            await stored.Content.CopyToAsync(buffer, ct);
            modelBytes = buffer.ToArray();
        }

        var modelHash = Sha256Hex.Compute(modelBytes);
        if (!Sha256Hex.Equals(modelHash, version.ChecksumSha256))
        {
            await audit.WriteAsync(new AuditEntry("model.package", "ModelVersion", versionId, AuditOutcome.Failed, new { Reason = "stored file checksum mismatch", Expected = version.ChecksumSha256, Actual = modelHash }), ct);
            throw new BusinessRuleException("The stored model file no longer matches its recorded checksum; re-upload the version.");
        }

        var inputs = SpecParsing.ReadTensorSpecs(version.InputSpec);
        var outputs = SpecParsing.ReadTensorSpecs(version.OutputSpec);
        var modelPath = $"{PackageManifest.ModelDirectory}/model.{ModelService.ExtensionFor(version.Format)}";
        var healthInput = BuildHealthInput(inputs);

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [modelPath] = modelBytes,
            [PackageManifest.HealthInputFileName] = healthInput,
        };

        var packageId = Guid.CreateVersion7();
        var now = clock.GetUtcNow();
        var manifest = new PackageManifest(
            PackageManifest.CurrentSchemaVersion,
            packageId,
            version.ModelId,
            version.Model.Name,
            version.Id,
            version.Version,
            version.Format.ToString().ToUpperInvariant(),
            files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => new ManifestFile(f.Key, Sha256Hex.Compute(f.Value), f.Value.LongLength)).ToList(),
            inputs.Select(t => new TensorSpec(t.Name, t.Dtype, t.Shape)).ToList(),
            outputs.Select(t => new TensorSpec(t.Name, t.Dtype, t.Shape)).ToList(),
            version.CompatibleClasses.Select(c => c.DeviceClass.Code).OrderBy(c => c, StringComparer.Ordinal).ToList(),
            new RuntimeRequirements(version.Format == ModelFormat.Onnx ? "1.17" : null, version.Format == ModelFormat.Tflite ? "2.15" : null, 2),
            new HealthCheckSpec(PackageManifest.HealthInputFileName, outputs[0].Shape.Select(d => d == -1 ? 1 : d).ToList(), DefaultHealthCheckLatencyMs),
            SpecParsing.ReadBaseline(version.BaselineStats),
            now,
            actor.Name ?? "system",
            version.AnomalyThreshold);

        var manifestBytes = ManifestSerializer.Serialize(manifest);
        using var package = new MemoryStream();
        PackageWriter.Write(package, manifestBytes, files);
        package.Position = 0;
        var packageHash = await Sha256Hex.ComputeAsync(package, ct);
        package.Position = 0;

        var objectKey = $"packages/{version.ModelId}/{version.Id}/{packageId}.edgepkg";
        await storage.PutAsync(objectKey, package, "application/zip", ct);

        foreach (var previous in version.Packages.Where(p => p.IsCurrent))
        {
            previous.IsCurrent = false;
        }

        version.Packages.Add(new ModelPackage
        {
            Id = packageId,
            PackageObjectKey = objectKey,
            Manifest = System.Text.Encoding.UTF8.GetString(manifestBytes),
            ManifestSha256 = Sha256Hex.Compute(manifestBytes),
            PackageSha256 = packageHash,
            SizeBytes = package.Length,
            IsCurrent = true,
            CreatedBy = actor.RequiredUserId,
            CreatedAt = now,
        });
        version.Status = ModelVersionStatus.Packaged;
        version.UpdatedAt = now;
        await db.SaveChangesAsync(ct);

        await audit.WriteAsync(new AuditEntry("model.package", "ModelVersion", versionId, AuditOutcome.Success, new { packageId, objectKey, packageHash, SizeBytes = package.Length, Files = files.Keys }), ct);
        return ModelService.ToDto(version);
    }

    /// <summary>Deterministic sample input (batch 1, zeros) per input tensor so the agent's post-install health check needs no external data.</summary>
    private static byte[] BuildHealthInput(IReadOnlyList<TensorSpecDto> inputs)
    {
        var sample = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var t in inputs)
        {
            var shape = t.Shape.Select(d => d == -1 ? 1 : d).ToList();
            var count = shape.Aggregate(1L, (a, b) => a * b);
            sample[t.Name] = new { dtype = t.Dtype, shape, data = new double[Math.Min(count, 65536)] };
        }

        return JsonSerializer.SerializeToUtf8Bytes(sample, JsonDefaults.Options);
    }
}
