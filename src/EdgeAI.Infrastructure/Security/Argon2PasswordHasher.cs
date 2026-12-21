using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using EdgeAI.Application.Abstractions;
using Konscious.Security.Cryptography;

namespace EdgeAI.Infrastructure.Security;

/// <summary>
/// Argon2id with the minimum configuration of the OWASP Password Storage Cheat Sheet (m=19 MiB, t=2, p=1). Encoded in the
/// standard PHC string format, so the parameters travel with each hash: a hash made with other parameters still verifies,
/// and <see cref="NeedsRehash"/> says when it should be stored again with the current ones.
/// </summary>
/// <remarks>
/// A hash holds its whole memory cost while it runs. With the earlier parameters (m=64 MiB, t=3), five sign-ins at once took
/// a backend limited to 512 MB (a deploy portal's container) to 97% of its memory, close to being stopped by the kernel:
/// sign-in then ended in 502. So at most <see cref="MaxConcurrent"/> hashes run at the same time; the others wait their turn.
/// </remarks>
public sealed class Argon2PasswordHasher : IPasswordHasher
{
    private const int SaltBytes = 16;
    private const int HashBytes = 32;
    private const int MemoryKb = 19456;
    private const int Iterations = 2;
    private const int Parallelism = 1;
    private const int MaxConcurrent = 2;

    private static readonly SemaphoreSlim Gate = new(MaxConcurrent, MaxConcurrent);

    public string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Compute(password, salt, MemoryKb, Iterations, Parallelism);
        return $"$argon2id$v=19$m={MemoryKb},t={Iterations},p={Parallelism}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public bool Verify(string password, string encodedHash)
    {
        if (string.IsNullOrEmpty(password) || !TryParse(encodedHash, out var parameters, out var salt, out var expected))
        {
            return false;
        }

        var actual = Compute(password, salt, parameters.MemoryKb, parameters.Iterations, parameters.Parallelism);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    public bool NeedsRehash(string encodedHash) =>
        !TryParse(encodedHash, out var parameters, out _, out _)
        || parameters != (MemoryKb, Iterations, Parallelism);

    private static bool TryParse(string encodedHash, out (int MemoryKb, int Iterations, int Parallelism) parameters, out byte[] salt, out byte[] expected)
    {
        parameters = default;
        salt = expected = [];
        string[] parts = string.IsNullOrEmpty(encodedHash) ? [] : encodedHash.Split('$', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5 || parts[0] != "argon2id")
        {
            return false;
        }

        var values = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pair in parts[2].Split(','))
        {
            var nameAndValue = pair.Split('=');
            if (nameAndValue.Length != 2 || !int.TryParse(nameAndValue[1], NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                return false;
            }

            values[nameAndValue[0]] = value;
        }

        if (!values.TryGetValue("m", out var memoryKb) || !values.TryGetValue("t", out var iterations) || !values.TryGetValue("p", out var parallelism))
        {
            return false;
        }

        try
        {
            salt = Convert.FromBase64String(parts[3]);
            expected = Convert.FromBase64String(parts[4]);
        }
        catch (FormatException)
        {
            return false;
        }

        parameters = (memoryKb, iterations, parallelism);
        return true;
    }

    private static byte[] Compute(string password, byte[] salt, int memoryKb, int iterations, int parallelism)
    {
        Gate.Wait();
        try
        {
            using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
            {
                Salt = salt,
                MemorySize = memoryKb,
                Iterations = iterations,
                DegreeOfParallelism = parallelism,
            };
            return argon.GetBytes(HashBytes);
        }
        finally
        {
            Gate.Release();
        }
    }
}
