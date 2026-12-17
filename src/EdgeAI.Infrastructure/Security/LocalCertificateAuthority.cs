using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EdgeAI.Application.Abstractions;
using EdgeAI.Domain.Exceptions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.Infrastructure.Security;

public sealed class CaOptions
{
    public const string SectionName = "Ca";

    /// <summary>"Local" (dev/tests) or "VaultPki" (full profile).</summary>
    public string Provider { get; set; } = "Local";
    public LocalCaOptions Local { get; set; } = new();
    public VaultPkiOptions VaultPki { get; set; } = new();
}

public sealed class LocalCaOptions
{
    /// <summary>CA certificate and PKCS#8 private key as PEM (from Vault KV), or...</summary>
    public string? CertificatePem { get; set; }
    public string? PrivateKeyPem { get; set; }
    /// <summary>...a directory holding ca.crt / ca.key, generated on first use when <see cref="GenerateIfMissing"/> is set.</summary>
    public string? KeyDirectory { get; set; }
    public bool GenerateIfMissing { get; set; } = true;
    public string SubjectName { get; set; } = "CN=EdgeAI Device CA, O=EdgeAI";
    public int ValidityYears { get; set; } = 10;
    /// <summary>Development only: an in-memory CA that disappears on restart (every device must re-enrol).</summary>
    public bool DevelopmentEphemeralCa { get; set; }
}

public sealed class VaultPkiOptions
{
    public string Address { get; set; } = string.Empty;
    /// <summary>PKI mount; the system configuration key ca.issuer_ref carries the same value for operators.</summary>
    public string Mount { get; set; } = "pki/edgeai-devices";
    public string Role { get; set; } = "edgeai-device";
    public string? Token { get; set; }
    public string? RoleId { get; set; }
    public string? SecretId { get; set; }
    public string? SecretIdFile { get; set; }
}

/// <summary>
/// ECDSA P-256 device CA held in process. Issues client certificates from CSRs whose CN equals the device code.
/// Used by the dev profile and tests; the full profile uses <see cref="VaultPkiCertificateAuthority"/>.
/// </summary>
public sealed class LocalCertificateAuthority : ICertificateAuthority, IDisposable
{
    public const string ClientAuthOid = "1.3.6.1.5.5.7.3.2";

    private readonly LocalCaOptions _options;
    private readonly IHostEnvironment _environment;
    private readonly TimeProvider _clock;
    private readonly ILogger<LocalCertificateAuthority> _logger;
    private readonly Lazy<X509Certificate2> _ca;

    public LocalCertificateAuthority(IOptions<CaOptions> options, IHostEnvironment environment, TimeProvider clock, ILogger<LocalCertificateAuthority> logger)
    {
        _options = options.Value.Local;
        _environment = environment;
        _clock = clock;
        _logger = logger;
        _ca = new Lazy<X509Certificate2>(Load);
    }

    public Task<IssuedCertificate> IssueFromCsrAsync(string csrPem, string expectedCommonName, TimeSpan ttl, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(csrPem);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedCommonName);
        var ca = _ca.Value;
        using var caKey = ca.GetECDsaPrivateKey() ?? throw new InvalidOperationException("The local CA certificate has no ECDSA private key.");
        var issued = Issue(csrPem, expectedCommonName, ttl, ca, caKey, _clock.GetUtcNow());
        return Task.FromResult(issued);
    }

    public Task<string> GetCaChainPemAsync(CancellationToken ct) => Task.FromResult(_ca.Value.ExportCertificatePem());

    public Task<IReadOnlyList<X509Certificate2>> GetTrustedIssuersAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<X509Certificate2>>([X509CertificateLoader.LoadCertificate(_ca.Value.RawData)]);

    /// <summary>Pure issuing logic, shared with tests and the ephemeral CA.</summary>
    public static IssuedCertificate Issue(string csrPem, string expectedCommonName, TimeSpan ttl, X509Certificate2 ca, ECDsa caKey, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(ca);
        ArgumentNullException.ThrowIfNull(caKey);
        CertificateRequest request;
        try
        {
            // Default options verify the CSR's self-signature and drop any extensions the requester asked for.
            request = CertificateRequest.LoadSigningRequestPem(csrPem, HashAlgorithmName.SHA256, CertificateRequestLoadOptions.Default);
        }
        catch (CryptographicException ex)
        {
            throw new BusinessRuleException("invalid_csr", "The certificate request could not be parsed or its signature is invalid: " + ex.Message);
        }

        var cn = GetCommonName(request.SubjectName);
        if (!string.Equals(cn, expectedCommonName, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("csr_subject_mismatch", $"The CSR common name '{cn}' does not match the device code '{expectedCommonName}'.");
        }

        var ecKey = request.PublicKey.GetECDsaPublicKey();
        var rsaKey = ecKey is null ? request.PublicKey.GetRSAPublicKey() : null;
        if (ecKey is null && (rsaKey is null || rsaKey.KeySize < 2048))
        {
            throw new BusinessRuleException("weak_key", "Device keys must be ECDSA or RSA with at least 2048 bits.");
        }

        ecKey?.Dispose();
        rsaKey?.Dispose();

        var notBefore = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() - 300);
        var notAfter = DateTimeOffset.FromUnixTimeSeconds((now + ttl).ToUnixTimeSeconds());
        var caNotAfter = new DateTimeOffset(ca.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        if (notAfter > caNotAfter)
        {
            notAfter = caNotAfter;
        }

        request.CertificateExtensions.Clear();
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyAgreement, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ClientAuthOid)], false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri("urn:edgeai:device:" + Uri.EscapeDataString(expectedCommonName)));
        request.CertificateExtensions.Add(san.Build(false));

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] = (byte)((serial[0] & 0x3F) | 0x40); // positive, non-zero, 128-bit

        var generator = X509SignatureGenerator.CreateForECDsa(caKey);
        using var cert = request.Create(ca.SubjectName, generator, notBefore, notAfter, serial);
        return new IssuedCertificate(
            cert.ExportCertificatePem(),
            ca.ExportCertificatePem(),
            Convert.ToHexStringLower(serial),
            Convert.ToHexStringLower(cert.GetCertHash(HashAlgorithmName.SHA256)),
            cert.Subject,
            notBefore,
            notAfter);
    }

    public static string? GetCommonName(X500DistinguishedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var rdn in name.EnumerateRelativeDistinguishedNames())
        {
            if (rdn.HasMultipleElements)
            {
                continue;
            }

            if (rdn.GetSingleElementType().Value == "2.5.4.3")
            {
                return rdn.GetSingleElementValue();
            }
        }

        return null;
    }

    /// <summary>Creates a self-signed ECDSA P-256 CA certificate (with private key) valid for the given number of years.</summary>
    public static X509Certificate2 CreateCa(string subjectName, int validityYears, DateTimeOffset now)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(new X500DistinguishedName(subjectName), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(validityYears));
    }

    private X509Certificate2 Load()
    {
        if (!string.IsNullOrWhiteSpace(_options.CertificatePem) && !string.IsNullOrWhiteSpace(_options.PrivateKeyPem))
        {
            return X509Certificate2.CreateFromPem(_options.CertificatePem, _options.PrivateKeyPem);
        }

        if (!string.IsNullOrWhiteSpace(_options.KeyDirectory))
        {
            var crt = Path.Combine(_options.KeyDirectory, "ca.crt");
            var key = Path.Combine(_options.KeyDirectory, "ca.key");
            if (File.Exists(crt) && File.Exists(key))
            {
                return X509Certificate2.CreateFromPemFile(crt, key);
            }

            if (!_options.GenerateIfMissing)
            {
                throw new InvalidOperationException($"Ca:Local:KeyDirectory '{_options.KeyDirectory}' holds no ca.crt/ca.key and GenerateIfMissing is false.");
            }

            Directory.CreateDirectory(_options.KeyDirectory);
            var ca = CreateCa(_options.SubjectName, _options.ValidityYears, _clock.GetUtcNow());
            using (var caKey = ca.GetECDsaPrivateKey()!)
            {
                File.WriteAllText(key, caKey.ExportPkcs8PrivateKeyPem());
            }

            File.WriteAllText(crt, ca.ExportCertificatePem());
            _logger.LogWarning("Generated a new device CA at {Directory}; back it up, every device certificate chains to it", _options.KeyDirectory);
            return ca;
        }

        if (_environment.IsDevelopment() && _options.DevelopmentEphemeralCa)
        {
            _logger.LogWarning("Using an EPHEMERAL in-memory device CA (Ca:Local:DevelopmentEphemeralCa). Devices must re-enrol after every restart.");
            return CreateCa(_options.SubjectName, 1, _clock.GetUtcNow());
        }

        throw new InvalidOperationException("Ca:Local needs CertificatePem + PrivateKeyPem (from Vault) or a KeyDirectory.");
    }

    public void Dispose()
    {
        if (_ca.IsValueCreated)
        {
            _ca.Value.Dispose();
        }
    }
}
