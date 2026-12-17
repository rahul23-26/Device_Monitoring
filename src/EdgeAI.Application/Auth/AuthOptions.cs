namespace EdgeAI.Application.Auth;

public sealed class AuthOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "edgeai";
    public string Audience { get; set; } = "edgeai-console";
    /// <summary>HS256 key, at least 32 bytes. Comes from Vault / environment; never from appsettings.</summary>
    public string SigningKey { get; set; } = string.Empty;
    /// <summary>Development only: generate a random key at start-up when SigningKey is empty.</summary>
    public bool DevelopmentEphemeralKey { get; set; }
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenHours { get; set; } = 8;
    public int LockoutThreshold { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;
}
