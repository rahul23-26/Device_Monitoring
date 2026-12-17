using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EdgeAI.Application.Abstractions;
using EdgeAI.Domain.Exceptions;
using Microsoft.Extensions.Options;
using VaultSharp;
using VaultSharp.V1.AuthMethods;
using VaultSharp.V1.AuthMethods.AppRole;
using VaultSharp.V1.AuthMethods.Token;
using VaultSharp.V1.SecretsEngines.PKI;

namespace EdgeAI.Infrastructure.Security;

/// <summary>
/// Device CA backed by Vault PKI (mount Ca:VaultPki:Mount, role Ca:VaultPki:Role). The CSR is signed by Vault; the CA
/// private key never leaves it. Not exercised on a machine without Vault; the local CA covers the dev profile.
/// </summary>
public sealed class VaultPkiCertificateAuthority : ICertificateAuthority, IDisposable
{
    private readonly VaultPkiOptions _options;
    private readonly Lazy<IVaultClient> _client;
    private readonly SemaphoreSlim _chainLock = new(1, 1);
    private IReadOnlyList<X509Certificate2>? _issuers;
    private string? _chainPem;

    public VaultPkiCertificateAuthority(IOptions<CaOptions> options)
    {
        _options = options.Value.VaultPki;
        _client = new Lazy<IVaultClient>(CreateClient);
    }

    public async Task<IssuedCertificate> IssueFromCsrAsync(string csrPem, string expectedCommonName, TimeSpan ttl, CancellationToken ct)
    {
        CertificateRequest request;
        try
        {
            request = CertificateRequest.LoadSigningRequestPem(csrPem, HashAlgorithmName.SHA256, CertificateRequestLoadOptions.Default);
        }
        catch (CryptographicException ex)
        {
            throw new BusinessRuleException("invalid_csr", "The certificate request could not be parsed or its signature is invalid: " + ex.Message);
        }

        var cn = LocalCertificateAuthority.GetCommonName(request.SubjectName);
        if (!string.Equals(cn, expectedCommonName, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("csr_subject_mismatch", $"The CSR common name '{cn}' does not match the device code '{expectedCommonName}'.");
        }

        var signed = await _client.Value.V1.Secrets.PKI.SignCertificateAsync(
            _options.Role,
            new SignCertificatesRequestOptions
            {
                CommonName = expectedCommonName,
                Csr = csrPem,
                TimeToLive = ((int)Math.Ceiling(ttl.TotalHours)).ToString(CultureInfo.InvariantCulture) + "h",
                CertificateFormat = CertificateFormat.pem,
            },
            _options.Mount);

        var pem = signed.Data.CertificateContent;
        using var cert = X509Certificate2.CreateFromPem(pem);
        var chain = JoinChain(signed.Data.CAChainContent);
        if (string.IsNullOrWhiteSpace(chain))
        {
            chain = signed.Data.IssuingCACertificateContent ?? await GetCaChainPemAsync(ct);
        }

        return new IssuedCertificate(
            pem,
            chain,
            cert.SerialNumber.ToLowerInvariant(),
            Convert.ToHexStringLower(cert.GetCertHash(HashAlgorithmName.SHA256)),
            cert.Subject,
            new DateTimeOffset(cert.NotBefore.ToUniversalTime(), TimeSpan.Zero),
            new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero));
    }

    public async Task<string> GetCaChainPemAsync(CancellationToken ct)
    {
        await EnsureChainAsync(ct);
        return _chainPem!;
    }

    public async Task<IReadOnlyList<X509Certificate2>> GetTrustedIssuersAsync(CancellationToken ct)
    {
        await EnsureChainAsync(ct);
        return _issuers!;
    }

    private async Task EnsureChainAsync(CancellationToken ct)
    {
        if (_issuers is not null)
        {
            return;
        }

        await _chainLock.WaitAsync(ct);
        try
        {
            if (_issuers is not null)
            {
                return;
            }

            var raw = await _client.Value.V1.Secrets.PKI.ReadCACertificateAsync(CertificateFormat.pem, _options.Mount);
            var pem = raw.CertificateContent;
            var collection = new X509Certificate2Collection();
            collection.ImportFromPem(pem);
            _issuers = collection.Cast<X509Certificate2>().ToList();
            _chainPem = pem;
        }
        finally
        {
            _chainLock.Release();
        }
    }

    private static string JoinChain(object? chain) => chain switch
    {
        null => string.Empty,
        string s => s,
        IEnumerable<string> list => string.Join('\n', list),
        _ => string.Empty,
    };

    public void Dispose()
    {
        _chainLock.Dispose();
        if (_issuers is not null)
        {
            foreach (var cert in _issuers)
            {
                cert.Dispose();
            }
        }
    }

    private IVaultClient CreateClient()
    {
        IAuthMethodInfo auth;
        if (!string.IsNullOrEmpty(_options.Token))
        {
            auth = new TokenAuthMethodInfo(_options.Token);
        }
        else
        {
            var secretId = _options.SecretId;
            if (string.IsNullOrEmpty(secretId) && !string.IsNullOrEmpty(_options.SecretIdFile) && File.Exists(_options.SecretIdFile))
            {
                secretId = File.ReadAllText(_options.SecretIdFile).Trim();
            }

            if (string.IsNullOrEmpty(_options.RoleId) || string.IsNullOrEmpty(secretId))
            {
                throw new InvalidOperationException("Ca:VaultPki needs Token or RoleId + SecretId/SecretIdFile.");
            }

            auth = new AppRoleAuthMethodInfo(_options.RoleId, secretId);
        }

        return new VaultClient(new VaultClientSettings(_options.Address, auth));
    }
}
