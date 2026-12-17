using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Domain.Enums;

namespace EdgeAI.Application.Models;

public interface ISigningKeyService
{
    Task<IReadOnlyList<SigningKeyDto>> ListAsync(CancellationToken ct);
    Task<SigningKeyDto> RotateAsync(CancellationToken ct);
}

public sealed class SigningKeyService(IPackageSigner signer, ITrustedSigningKeys keys, IAuditWriter audit) : ISigningKeyService
{
    public async Task<IReadOnlyList<SigningKeyDto>> ListAsync(CancellationToken ct) =>
        (await keys.ListAsync(ct)).Select(k => new SigningKeyDto(k.KeyId, k.PublicKeyPem, k.IsActive, k.CreatedAt)).ToList();

    public async Task<SigningKeyDto> RotateAsync(CancellationToken ct)
    {
        var key = await signer.RotateAsync(ct);
        await audit.WriteAsync(new AuditEntry("signing.key.rotate", "SigningKey", null, AuditOutcome.Success, new { key.KeyId }), ct);
        return new SigningKeyDto(key.KeyId, key.PublicKeyPem, key.IsActive, key.CreatedAt);
    }
}
