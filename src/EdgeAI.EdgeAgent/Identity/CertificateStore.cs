using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EdgeAI.EdgeAgent.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Identity;

/// <summary>Device identity on disk: ECDSA P-256 private key, issued certificate and CA chain (PEM). Files are owner-only.</summary>
public sealed class CertificateStore(IOptions<AgentOptions> options, ILogger<CertificateStore> logger)
{
    private readonly string _dir = options.Value.IdentityDirectory;

    public string KeyPath => Path.Combine(_dir, "device.key");
    public string CertificatePath => Path.Combine(_dir, "device.crt");
    public string CaChainPath => Path.Combine(_dir, "ca.crt");
    public string DeviceIdPath => Path.Combine(_dir, "device.id");

    public bool HasIdentity => File.Exists(KeyPath) && File.Exists(CertificatePath) && File.Exists(DeviceIdPath);

    /// <summary>Creates (or reuses) the device key and returns a PKCS#10 CSR with CN = device code.</summary>
    public string CreateCsr(string deviceCode)
    {
        Directory.CreateDirectory(_dir);
        using var key = LoadOrCreateKey();
        var request = new CertificateRequest($"CN={deviceCode}, O=EdgeAI Devices", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyAgreement, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.2")], critical: false)); // clientAuth
        return request.CreateSigningRequestPem();
    }

    public void Store(Guid deviceId, string certificatePem, string caChainPem)
    {
        Directory.CreateDirectory(_dir);
        WriteProtected(CertificatePath, certificatePem);
        WriteProtected(CaChainPath, caChainPem);
        WriteProtected(DeviceIdPath, deviceId.ToString());
        logger.LogInformation("Identity stored for device {DeviceId} in {Directory}", deviceId, _dir);
    }

    public Guid LoadDeviceId() => Guid.Parse(File.ReadAllText(DeviceIdPath).Trim());

    /// <summary>Certificate with private key for TLS client authentication (exported/re-imported so the key is usable by SChannel/OpenSSL).</summary>
    public X509Certificate2 LoadClientCertificate()
    {
        var cert = X509Certificate2.CreateFromPemFile(CertificatePath, KeyPath);
        if (OperatingSystem.IsWindows())
        {
            // Windows TLS cannot use an in-memory key; re-import so the key is stored for the lifetime of the certificate object.
            var pfx = cert.Export(X509ContentType.Pkcs12);
            cert.Dispose();
            return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);
        }

        return cert;
    }

    /// <summary>The device certificate (DER) and its private key, for signing requests (<see cref="Platform.RequestSigningHandler"/>). The caller disposes the key.</summary>
    public (byte[] Certificate, ECDsa Key) LoadSigningIdentity()
    {
        using var cert = X509Certificate2.CreateFromPem(File.ReadAllText(CertificatePath));
        var key = ECDsa.Create();
        key.ImportFromPem(File.ReadAllText(KeyPath));
        return (cert.RawData, key);
    }

    public X509Certificate2Collection LoadCaChain()
    {
        var collection = new X509Certificate2Collection();
        if (File.Exists(CaChainPath))
        {
            collection.ImportFromPemFile(CaChainPath);
        }

        return collection;
    }

    public DateTimeOffset? CertificateExpiry()
    {
        if (!File.Exists(CertificatePath))
        {
            return null;
        }

        using var cert = X509Certificate2.CreateFromPem(File.ReadAllText(CertificatePath));
        return new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero);
    }

    private ECDsa LoadOrCreateKey()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (File.Exists(KeyPath))
        {
            key.ImportFromPem(File.ReadAllText(KeyPath));
            return key;
        }

        WriteProtected(KeyPath, key.ExportPkcs8PrivateKeyPem());
        logger.LogInformation("Generated device key {Path}", KeyPath);
        return key;
    }

    private static void WriteProtected(string path, string content)
    {
        File.WriteAllText(path, content);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
