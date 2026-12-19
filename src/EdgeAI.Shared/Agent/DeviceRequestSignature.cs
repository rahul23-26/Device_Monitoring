using System.Globalization;
using System.Text;

namespace EdgeAI.Shared.Agent;

/// <summary>
/// How a device proves its identity when no TLS client certificate can reach the platform: the installation is published
/// through one HTTPS address whose proxy ends the TLS connection (a deployment portal). The device sends its certificate and
/// signs every request with the private key of that certificate. The platform checks the signature, and then the certificate
/// exactly as it checks one from a TLS handshake.
/// </summary>
public static class DeviceRequestSignature
{
    /// <summary>The device certificate, DER in base64.</summary>
    public const string CertificateHeader = "X-EdgeAI-Device-Certificate";
    /// <summary>When the device signed the request: seconds since 1970 (UTC).</summary>
    public const string TimeHeader = "X-EdgeAI-Device-Time";
    /// <summary>ECDSA signature with SHA-256 over <see cref="SignedText"/>, in base64.</summary>
    public const string SignatureHeader = "X-EdgeAI-Device-Signature";
    /// <summary>A signed request is accepted this long before and after its time; a captured request is of no use later.</summary>
    public const int ValidSeconds = 300;

    /// <summary>What is signed: the method, the path with its query as sent, the time and the SHA-256 of the body.</summary>
    public static byte[] SignedText(string method, string pathAndQuery, long unixSeconds, ReadOnlySpan<byte> bodySha256) =>
        Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"EDGEAI-DEVICE-V1\n{method.ToUpperInvariant()}\n{pathAndQuery}\n{unixSeconds}\n{Convert.ToHexStringLower(bodySha256)}"));
}
