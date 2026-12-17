using EdgeAI.Domain.Entities;

namespace EdgeAI.Application.Abstractions;

public sealed record IssuedAccessToken(string Token, DateTimeOffset ExpiresAt);

public interface ITokenService
{
    IssuedAccessToken CreateAccessToken(User user, IReadOnlyCollection<string> roles, IReadOnlyCollection<string> permissions);

    /// <summary>Cryptographically random opaque refresh token (base64url, 32 bytes).</summary>
    string CreateRefreshToken();

    /// <summary>SHA-256 hex of an opaque token; only the hash is persisted.</summary>
    string HashToken(string token);
}
