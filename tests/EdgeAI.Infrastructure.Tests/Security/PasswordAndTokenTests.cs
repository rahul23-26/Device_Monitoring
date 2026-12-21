using System.Security.Cryptography;
using System.Text;
using EdgeAI.Application.Auth;
using EdgeAI.Domain.Entities;
using EdgeAI.Infrastructure.Security;
using EdgeAI.Shared.Constants;
using Konscious.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace EdgeAI.Infrastructure.Tests.Security;

public class Argon2PasswordHasherTests
{
    private readonly Argon2PasswordHasher _hasher = new();

    [Fact]
    public void Hash_is_phc_encoded_salted_and_verifies()
    {
        var h1 = _hasher.Hash("Correct Horse Battery 42");
        var h2 = _hasher.Hash("Correct Horse Battery 42");
        Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", h1, StringComparison.Ordinal);
        Assert.NotEqual(h1, h2);
        Assert.True(_hasher.Verify("Correct Horse Battery 42", h1));
        Assert.True(_hasher.Verify("Correct Horse Battery 42", h2));
        Assert.False(_hasher.NeedsRehash(h1));
    }

    [Fact]
    public void Hash_with_the_earlier_parameters_still_verifies_and_needs_rehash()
    {
        // Stored before m=19 MiB, t=2: users of an existing database (and of the demo snapshot) keep signing in.
        var earlier = EarlierHash("Correct Horse Battery 42");

        Assert.True(_hasher.Verify("Correct Horse Battery 42", earlier));
        Assert.False(_hasher.Verify("wrong password", earlier));
        Assert.True(_hasher.NeedsRehash(earlier));
    }

    [Fact]
    public async Task Many_hashes_at_once_all_complete_and_verify()
    {
        // At most two run at the same time; the others wait for their turn, none is lost.
        var hashes = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() => (i, hash: _hasher.Hash($"password-{i}")))));

        Assert.All(hashes, h => Assert.True(_hasher.Verify($"password-{h.i}", h.hash)));
    }

    [Theory]
    [InlineData("wrong password")]
    [InlineData("")]
    public void Wrong_password_fails(string attempt)
    {
        var hash = _hasher.Hash("Correct Horse Battery 42");
        Assert.False(_hasher.Verify(attempt, hash));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-hash")]
    [InlineData("$argon2id$v=19$m=65536,t=3,p=1$bad$bad")]
    [InlineData("$argon2id$v=19$m=x,t=3,p=1$AAAA$AAAA")]
    [InlineData("$argon2id$v=19$t=3,p=1$AAAA$AAAA")]
    [InlineData("$argon2id$v=19$m,t=3,p=1$AAAA$AAAA")]
    [InlineData("$bcrypt$x$y$z$w")]
    public void Malformed_hash_fails_closed(string hash)
    {
        Assert.False(_hasher.Verify("anything", hash));
        Assert.True(_hasher.NeedsRehash(hash));
    }

    /// <summary>A hash as <see cref="Argon2PasswordHasher"/> stored it before 21 Dec 2026 (m=64 MiB, t=3, p=1).</summary>
    private static string EarlierHash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password)) { Salt = salt, MemorySize = 65536, Iterations = 3, DegreeOfParallelism = 1 };
        return $"$argon2id$v=19$m=65536,t=3,p=1${Convert.ToBase64String(salt)}${Convert.ToBase64String(argon.GetBytes(32))}";
    }
}

public class JwtTokenServiceTests
{
    private static readonly AuthOptions Options = new()
    {
        Issuer = "edgeai-test", Audience = "console-test", SigningKey = new string('k', 48), AccessTokenMinutes = 15,
    };

    private static JwtTokenService Create(FakeTimeProvider clock) => new(Microsoft.Extensions.Options.Options.Create(Options), clock);

    [Fact]
    public async Task Access_token_carries_identity_roles_permissions_and_expiry()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var svc = Create(clock);
        var user = new User { Id = Guid.CreateVersion7(), Username = "alice", Email = "a@x", PasswordHash = "x", FullName = "Alice" };

        var issued = svc.CreateAccessToken(user, ["FleetOperator"], ["devices.read", "deployments.manage"]);

        Assert.Equal(clock.GetUtcNow().AddMinutes(15), issued.ExpiresAt);
        var handler = new JsonWebTokenHandler();
        var result = await handler.ValidateTokenAsync(issued.Token, new TokenValidationParameters
        {
            ValidIssuer = Options.Issuer, ValidAudience = Options.Audience, IssuerSigningKey = JwtTokenService.CreateKey(Options.SigningKey),
            ValidateLifetime = false,
        });
        Assert.True(result.IsValid);
        var claims = result.ClaimsIdentity.Claims.ToList();
        Assert.Contains(claims, c => c.Type == ClaimNames.Subject && c.Value == user.Id.ToString());
        Assert.Contains(claims, c => c.Type == ClaimNames.Username && c.Value == "alice");
        Assert.Contains(claims, c => c.Type == ClaimNames.TokenType && c.Value == ClaimNames.UserTokenType);
        Assert.Contains(claims, c => c.Type == ClaimNames.Role && c.Value == "FleetOperator");
        Assert.Equal(2, claims.Count(c => c.Type == ClaimNames.Permission));
    }

    [Fact]
    public async Task Token_signed_with_other_key_is_rejected()
    {
        var svc = Create(new FakeTimeProvider());
        var user = new User { Username = "bob", Email = "b@x", PasswordHash = "x", FullName = "Bob" };
        var issued = svc.CreateAccessToken(user, [], []);
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(issued.Token, new TokenValidationParameters
        {
            ValidIssuer = Options.Issuer, ValidAudience = Options.Audience, IssuerSigningKey = JwtTokenService.CreateKey(new string('z', 48)),
        });
        Assert.False(result.IsValid);
    }

    [Fact]
    public void Refresh_tokens_are_random_and_hashed_deterministically()
    {
        var svc = Create(new FakeTimeProvider());
        var a = svc.CreateRefreshToken();
        var b = svc.CreateRefreshToken();
        Assert.NotEqual(a, b);
        Assert.True(a.Length >= 40);
        Assert.Equal(svc.HashToken(a), svc.HashToken(a));
        Assert.NotEqual(svc.HashToken(a), svc.HashToken(b));
        Assert.Equal(64, svc.HashToken(a).Length);
    }

    [Fact]
    public void Short_signing_key_is_rejected()
    {
        Assert.Throws<InvalidOperationException>(() => JwtTokenService.CreateKey("too-short"));
    }
}
