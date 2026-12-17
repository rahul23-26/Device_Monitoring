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

public interface ISigningService
{
    /// <summary>Signs the current package's manifest with the active key and rewrites the package with manifest.sig.</summary>
    Task<ModelVersionDto> SignAsync(Guid modelId, Guid versionId, CancellationToken ct);
}

public sealed class SigningService(IEdgeAiDbContext db, IObjectStorage storage, IPackageSigner signer, IAuditWriter audit, ICurrentActor actor, TimeProvider clock) : ISigningService
{
    public async Task<ModelVersionDto> SignAsync(Guid modelId, Guid versionId, CancellationToken ct)
    {
        var version = await db.ModelVersions
            .Include(v => v.Model)
            .Include(v => v.CompatibleClasses).ThenInclude(c => c.DeviceClass)
            .Include(v => v.Packages).ThenInclude(p => p.Signatures)
            .SingleOrDefaultAsync(v => v.Id == versionId && v.ModelId == modelId, ct) ?? throw new NotFoundException("ModelVersion", versionId);

        ModelVersionLifecycle.EnsureTransition(version.Status, ModelVersionStatus.Signed);
        var package = version.Packages.SingleOrDefault(p => p.IsCurrent) ?? throw new BusinessRuleException("No current package to sign; package the version first.");

        // The signature covers the manifest bytes exactly as stored inside the package (never the jsonb copy).
        byte[] packageBytes;
        using (var stored = await storage.GetAsync(package.PackageObjectKey, ct))
        {
            using var buffer = new MemoryStream();
            await stored.Content.CopyToAsync(buffer, ct);
            packageBytes = buffer.ToArray();
        }

        if (!Sha256Hex.Equals(Sha256Hex.Compute(packageBytes), package.PackageSha256) && package.Signatures.Count == 0)
        {
            await audit.WriteAsync(new AuditEntry("model.sign", "ModelVersion", versionId, AuditOutcome.Failed, new { Reason = "stored package checksum mismatch" }), ct);
            throw new BusinessRuleException("The stored package no longer matches its recorded checksum; re-package the version.");
        }

        using var source = new MemoryStream(packageBytes);
        var (manifestBytes, _) = PackageVerifier.ReadManifest(source);
        if (!Sha256Hex.Equals(Sha256Hex.Compute(manifestBytes), package.ManifestSha256))
        {
            await audit.WriteAsync(new AuditEntry("model.sign", "ModelVersion", versionId, AuditOutcome.Failed, new { Reason = "manifest checksum mismatch" }), ct);
            throw new BusinessRuleException("The package manifest no longer matches its recorded checksum; re-package the version.");
        }

        var keyId = await signer.GetActiveKeyIdAsync(ct);
        var der = await signer.SignAsync(manifestBytes, ct);
        var now = clock.GetUtcNow();
        var info = new SignatureInfo(keyId, SignatureInfo.EcdsaP256Sha256, Convert.ToBase64String(der), now, actor.Name ?? "system");

        source.Position = 0;
        using var signed = new MemoryStream();
        PackageWriter.AddSignature(source, signed, der, info);
        signed.Position = 0;
        await storage.PutAsync(package.PackageObjectKey, signed, "application/zip", ct);
        signed.Position = 0;

        package.PackageSha256 = await Sha256Hex.ComputeAsync(signed, ct);
        package.SizeBytes = signed.Length;
        package.Signatures.Add(new ModelSignature
        {
            Algorithm = SignatureInfo.EcdsaP256Sha256,
            KeyId = keyId,
            SignatureBase64 = info.SignatureBase64,
            SignedBy = actor.RequiredUserId,
            SignedAt = now,
            VerificationStatus = SignatureVerificationStatus.Pending,
        });
        version.Status = ModelVersionStatus.Signed;
        version.UpdatedAt = now;
        await db.SaveChangesAsync(ct);

        await audit.WriteAsync(new AuditEntry("model.sign", "ModelVersion", versionId, AuditOutcome.Success, new { PackageId = package.Id, keyId, package.ManifestSha256, package.PackageSha256 }), ct);
        return ModelService.ToDto(version);
    }
}
