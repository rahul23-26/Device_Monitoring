using System.Globalization;
using System.Security.Cryptography;
using EdgeAI.Shared.Agent;

namespace EdgeAI.EdgeAgent.Platform;

/// <summary>
/// Signs every request to the platform with the key of the device certificate (<see cref="DeviceRequestSignature"/>).
/// Where the TLS handshake carries the certificate to the platform, the platform uses that and ignores the signature. Where a
/// proxy ends TLS in front of the platform (one published HTTPS address), the signature is the proof of the device.
/// </summary>
public sealed class RequestSigningHandler(byte[] certificate, ECDsa key, HttpMessageHandler inner, TimeProvider? clock = null) : DelegatingHandler(inner)
{
    private readonly string _certificate = Convert.ToBase64String(certificate);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _signing = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestUri is { IsAbsoluteUri: true } address)
        {
            byte[] body = [];
            if (request.Content is not null)
            {
                await request.Content.LoadIntoBufferAsync(cancellationToken);
                body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            }

            var seconds = _clock.GetUtcNow().ToUnixTimeSeconds();
            var text = DeviceRequestSignature.SignedText(request.Method.Method, address.PathAndQuery, seconds, SHA256.HashData(body));
            byte[] signature;
            lock (_signing)
            {
                signature = key.SignData(text, HashAlgorithmName.SHA256);
            }

            Set(request, DeviceRequestSignature.CertificateHeader, _certificate);
            Set(request, DeviceRequestSignature.TimeHeader, seconds.ToString(CultureInfo.InvariantCulture));
            Set(request, DeviceRequestSignature.SignatureHeader, Convert.ToBase64String(signature));
        }

        return await base.SendAsync(request, cancellationToken);
    }

    private static void Set(HttpRequestMessage request, string name, string value)
    {
        request.Headers.Remove(name); // a request that is sent again gets a new time and signature
        request.Headers.TryAddWithoutValidation(name, value);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            key.Dispose();
        }

        base.Dispose(disposing);
    }
}
