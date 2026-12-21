namespace EdgeAI.Application.Abstractions;

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string encodedHash);

    /// <summary>
    /// True when <paramref name="encodedHash"/> was made with other parameters than <see cref="Hash"/> uses now. After the
    /// password verified, store it again with <see cref="Hash"/>.
    /// </summary>
    bool NeedsRehash(string encodedHash);
}
