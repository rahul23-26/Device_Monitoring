using System.Security.Cryptography;

namespace EdgeAI.Shared.Security;

public static class Sha256Hex
{
    public static string Compute(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static async Task<string> ComputeAsync(Stream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
    }

    public static bool Equals(string a, string b) =>
        a.Length == b.Length && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(a), Convert.FromHexString(b));
}
