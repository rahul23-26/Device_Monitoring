using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Identity;

namespace EdgeAI.EdgeAgent.Platform;

/// <summary>
/// Decides whether the platform's TLS certificate is genuine. A certificate the operating system trusts is accepted;
/// otherwise it must chain to the configured or enrolled private CA, carry the right host name and be issued for
/// servers. Without the last two checks any enrolled device could pose as the platform.
/// </summary>
public static class ServerTrust
{
    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";

    public static X509Certificate2Collection LoadPrivateCas(AgentOptions options, CertificateStore store)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(store);
        var cas = store.LoadCaChain();
        if (!string.IsNullOrEmpty(options.CaCertificateFile) && File.Exists(options.CaCertificateFile))
        {
            cas.ImportFromPemFile(options.CaCertificateFile);
        }

        return cas;
    }

    public static bool IsTrusted(X509Certificate? certificate, X509Chain? presented, SslPolicyErrors errors, X509Certificate2Collection privateCas)
    {
        ArgumentNullException.ThrowIfNull(privateCas);
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (certificate is null || privateCas.Count == 0 || errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
        {
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(privateCas);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(ServerAuthentication));
        foreach (var element in presented?.ChainElements ?? Enumerable.Empty<X509ChainElement>())
        {
            chain.ChainPolicy.ExtraStore.Add(element.Certificate);
        }

        using var leaf = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        return chain.Build(leaf);
    }
}
