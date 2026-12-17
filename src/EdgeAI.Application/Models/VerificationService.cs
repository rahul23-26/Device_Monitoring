using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Domain.StateMachines;
using EdgeAI.Shared.Packaging;
using EdgeAI.Shared.Security;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Models;

public interface IVerificationService
{
    /// <summary>Verifies signature and file hashes of the current package; records the outcome and advances the version to Verified on success.</summary>
    Task<VerificationResultDto> VerifyAsync(Guid modelId, Guid versionId, CancellationToken ct);
}

public sealed class VerificationService(IEdgeAiDbContext db, IObjectStorage storage, ITrustedSigningKeys trustedKeys, IAuditWriter audit, ICurrentActor actor, TimeProvider clock) : IVerificationService
{
    public async Task<VerificationResultDto> VerifyAsync(Guid modelId, Guid versionId, CancellationToken ct)
    {
        var version = await db.ModelVersions
            .Include(v => v.Packages).ThenInclude(p => p.Signatures)
            .SingleOrDefaultAsync(v => v.Id == versionId && v.ModelId == modelId, ct) ?? throw new NotFoundException("ModelVersion", versionId);

        var package = version.Packages.SingleOrDefault(p => p.IsCurrent) ?? throw new BusinessRuleException("No current package to verify.");
        var signature = package.Signatures.OrderByDescending(s => s.SignedAt).FirstOrDefault() ?? throw new BusinessRuleException("The current package is not signed.");
        if (version.Status is ModelVersionStatus.Revoked)
        {
            throw new BusinessRuleException("The version is revoked.");
        }

        var checks = new List<VerificationCheckDto>();

        byte[] packageBytes;
        using (var stored = await storage.GetAsync(package.PackageObjectKey, ct))
        {
            using var buffer = new MemoryStream();
            await stored.Content.CopyToAsync(buffer, ct);
            packageBytes = buffer.ToArray();
        }

        var storedHash = Sha256Hex.Compute(packageBytes);
        var hashOk = Sha256Hex.Equals(storedHash, package.PackageSha256);
        checks.Add(new VerificationCheckDto("package-sha256", hashOk, hashOk ? "matches registry" : $"stored object {storedHash} differs from registry {package.PackageSha256}"));

        var keys = await trustedKeys.ListAsync(ct);
        using var stream = new MemoryStream(packageBytes);
        var result = PackageVerifier.Verify(stream, keyId => keys.FirstOrDefault(k => k.KeyId == keyId)?.PublicKeyPem);
        checks.AddRange(result.Checks.Select(c => new VerificationCheckDto(c.Name, c.Passed, c.Detail)));

        if (result.Manifest is not null)
        {
            var manifestOk = result.Manifest.PackageId == package.Id;
            checks.Add(new VerificationCheckDto("manifest-package-id", manifestOk, manifestOk ? "matches registry" : $"manifest packageId {result.Manifest.PackageId} is not {package.Id}"));
            var versionOk = result.Manifest.VersionId == version.Id;
            checks.Add(new VerificationCheckDto("manifest-version-id", versionOk, versionOk ? "matches registry" : $"manifest versionId {result.Manifest.VersionId} is not {version.Id}"));
        }

        var keyOk = result.Signature is null || result.Signature.KeyId == signature.KeyId;
        if (!keyOk)
        {
            checks.Add(new VerificationCheckDto("signature-key", false, $"package key {result.Signature!.KeyId} differs from registry {signature.KeyId}"));
        }

        var isValid = hashOk && result.IsValid && checks.All(c => c.Passed);
        var now = clock.GetUtcNow();
        signature.VerificationStatus = isValid ? SignatureVerificationStatus.Verified : SignatureVerificationStatus.Failed;
        signature.VerifiedBy = actor.UserId;
        signature.VerifiedAt = now;
        signature.VerificationDetail = ModelService.Truncate(JsonSerializer.Serialize(checks.Where(c => !c.Passed).Select(c => c.Name + ": " + c.Detail), JsonDefaults.Options), 1024);

        if (isValid && version.Status == ModelVersionStatus.Signed)
        {
            ModelVersionLifecycle.EnsureTransition(version.Status, ModelVersionStatus.Verified);
            version.Status = ModelVersionStatus.Verified;
            version.UpdatedAt = now;
        }
        else if (!isValid && version.Status is ModelVersionStatus.Verified)
        {
            // A package that verified before and fails now has been tampered with after verification: block release.
            ModelVersionLifecycle.EnsureTransition(version.Status, ModelVersionStatus.Packaged);
            version.Status = ModelVersionStatus.Packaged;
            version.UpdatedAt = now;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("model.verify", "ModelVersion", versionId, isValid ? AuditOutcome.Success : AuditOutcome.Failed,
            new { PackageId = package.Id, signature.KeyId, Failed = checks.Where(c => !c.Passed).Select(c => c.Name + ": " + c.Detail) }), ct);
        return new VerificationResultDto(isValid, package.Id, signature.KeyId, checks, version.Status);
    }
}
