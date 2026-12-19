using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Encodings.Web;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Devices;
using EdgeAI.Domain.Enums;
using EdgeAI.Infrastructure.Security;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace EdgeAI.API.Authentication;

/// <summary>Section "DeviceAuth".</summary>
public sealed class DeviceAuthOptions
{
    public const string SectionName = "DeviceAuth";

    /// <summary>
    /// Header carrying the client certificate (base64 DER, or URL-encoded PEM) when TLS terminates at a gateway
    /// (Kong, ingress). Leave empty when Kestrel terminates TLS itself. The gateway MUST strip this header from
    /// inbound requests, otherwise any client could impersonate a device.
    /// </summary>
    public string? ForwardedCertificateHeader { get; set; }

    /// <summary>
    /// Accepts a device that signs its requests instead of presenting its certificate in the TLS handshake
    /// (<see cref="DeviceRequestSignature"/>). For an installation behind one HTTPS address whose proxy ends TLS and forwards
    /// no client certificate, so devices outside the server can connect at all. Off by default: with a device port of its
    /// own (7443) the TLS handshake is the proof.
    /// </summary>
    public bool SignedRequests { get; set; }
}

public static class DevicePolicies
{
    public const string Device = "device";
}

/// <summary>Marks an endpoint as device-only: authenticated by client certificate, never by a user token.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class AuthorizeDeviceAttribute : AuthorizeAttribute
{
    public AuthorizeDeviceAttribute()
    {
        AuthenticationSchemes = AuthSchemes.DeviceCertificate;
        Policy = DevicePolicies.Device;
    }
}

public sealed class DeviceCertificateOptions : AuthenticationSchemeOptions
{
}

/// <summary>
/// mTLS device identity: the presented client certificate must chain to the platform device CA, be within its
/// validity period, and match an Active row in device_certificates by SHA-256 thumbprint. Revoked certificates are
/// refused with 403 (the device must re-enrol), everything else with 401.
/// </summary>
public sealed class DeviceCertificateAuthHandler(
    IOptionsMonitor<DeviceCertificateOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    ICertificateAuthority ca,
    IDeviceCertificateService certificates,
    IOptions<DeviceAuthOptions> deviceAuth,
    TimeProvider clock) : AuthenticationHandler<DeviceCertificateOptions>(options, loggerFactory, encoder)
{
    private const string RevokedItem = "edgeai.device_cert.revoked";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var now = clock.GetUtcNow();
        var cert = Context.Connection.ClientCertificate;
        if (cert is null && deviceAuth.Value.SignedRequests)
        {
            var (signedBy, refusal) = await SignedDeviceRequest.ReadAsync(Request, now, Context.RequestAborted);
            if (refusal is not null)
            {
                Logger.LogWarning("Signed device request {Method} {Path} refused: {Reason}", Request.Method, Request.Path, refusal);
                return AuthenticateResult.Fail(refusal);
            }

            if (signedBy is not null)
            {
                Response.RegisterForDispose(signedBy);
                cert = signedBy;
            }
        }

        if (cert is null)
        {
            return AuthenticateResult.NoResult();
        }

        if (now < cert.NotBefore.ToUniversalTime() || now > cert.NotAfter.ToUniversalTime())
        {
            return AuthenticateResult.Fail("The client certificate is outside its validity period.");
        }

        var issuers = await ca.GetTrustedIssuersAsync(Context.RequestAborted);
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(issuers.ToArray());
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // revocation is the database's job
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(LocalCertificateAuthority.ClientAuthOid));
        chain.ChainPolicy.VerificationTimeIgnored = false;
        chain.ChainPolicy.VerificationTime = now.UtcDateTime;
        if (!chain.Build(cert))
        {
            var reasons = string.Join("; ", chain.ChainStatus.Select(s => s.StatusInformation.Trim()));
            Logger.LogWarning("Client certificate {Thumbprint} rejected: {Reasons}", cert.Thumbprint, reasons);
            return AuthenticateResult.Fail("The client certificate does not chain to the device CA.");
        }

        var thumbprint = Convert.ToHexStringLower(cert.GetCertHash(HashAlgorithmName.SHA256));
        var identity = await certificates.FindByThumbprintAsync(thumbprint, Context.RequestAborted);
        if (identity is null)
        {
            return AuthenticateResult.Fail("The client certificate is not registered.");
        }

        if (identity.Status != CertificateStatus.Active)
        {
            Context.Items[RevokedItem] = true;
            return AuthenticateResult.Fail("The client certificate has been revoked.");
        }

        var claims = new List<Claim>
        {
            new(ClaimNames.Subject, identity.DeviceId.ToString()),
            new(ClaimNames.TokenType, ClaimNames.DeviceTokenType),
            new(ClaimNames.DeviceId, identity.DeviceId.ToString()),
            new(ClaimNames.DeviceCode, identity.DeviceCode),
            new("cert_id", identity.CertificateId.ToString()),
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name, ClaimNames.DeviceCode, ClaimNames.Role));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (Context.Items.ContainsKey(RevokedItem))
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }

        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "ClientCertificate";
        return Task.CompletedTask;
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }
}

/// <summary>
/// Reads the certificate of a device that signed its request (<see cref="DeviceRequestSignature"/>) and checks the signature.
/// The certificate itself is checked by the caller like one from a TLS handshake: issued by the device CA, valid, registered,
/// not revoked. Without the private key nobody can produce the signature, so the certificate header alone is worth nothing.
/// </summary>
public static class SignedDeviceRequest
{
    /// <summary>The certificate when the request is signed correctly; a refusal when it is signed wrongly; neither when it is not signed.</summary>
    public static async Task<(X509Certificate2? Certificate, string? Refusal)> ReadAsync(HttpRequest request, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var headers = request.Headers;
        if (!headers.TryGetValue(DeviceRequestSignature.CertificateHeader, out var certificateValue)
            || !headers.TryGetValue(DeviceRequestSignature.SignatureHeader, out var signatureValue)
            || !headers.TryGetValue(DeviceRequestSignature.TimeHeader, out var timeValue))
        {
            return (null, null);
        }

        if (!long.TryParse(timeValue.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return (null, "The time of the signed request is not a number.");
        }

        if (Math.Abs(now.ToUnixTimeSeconds() - seconds) > DeviceRequestSignature.ValidSeconds)
        {
            return (null, "The signed request is more than five minutes old or ahead: check the clock of the device.");
        }

        X509Certificate2 certificate;
        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(signatureValue.ToString());
            certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(certificateValue.ToString()));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return (null, "The certificate or the signature of the signed request cannot be read.");
        }

        // The body is part of what was signed. It is read here and handed on unchanged.
        request.EnableBuffering();
        var bodyHash = await SHA256.HashDataAsync(request.Body, ct);
        request.Body.Position = 0;
        var target = request.HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(target))
        {
            target = request.PathBase.Add(request.Path).ToUriComponent() + request.QueryString.ToUriComponent();
        }

        using var key = certificate.GetECDsaPublicKey();
        if (key is null || !key.VerifyData(DeviceRequestSignature.SignedText(request.Method, target, seconds, bodyHash), signature, HashAlgorithmName.SHA256))
        {
            certificate.Dispose();
            return (null, "The signature of the request does not belong to the certificate it names.");
        }

        return (certificate, null);
    }
}

/// <summary>
/// Populates <see cref="ConnectionInfo.ClientCertificate"/> from a gateway header when DeviceAuth:ForwardedCertificateHeader
/// is configured and the connection itself carried no certificate. Accepts base64 DER or URL-encoded PEM.
/// </summary>
public sealed class ForwardedClientCertificateMiddleware(RequestDelegate next, IOptions<DeviceAuthOptions> options, ILogger<ForwardedClientCertificateMiddleware> logger)
{
    private readonly string? _header = string.IsNullOrWhiteSpace(options.Value.ForwardedCertificateHeader) ? null : options.Value.ForwardedCertificateHeader.Trim();

    public async Task InvokeAsync(HttpContext context)
    {
        if (_header is not null && context.Connection.ClientCertificate is null && context.Request.Headers.TryGetValue(_header, out var values))
        {
            var raw = values.ToString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    context.Connection.ClientCertificate = Parse(raw);
                }
                catch (Exception ex) when (ex is FormatException or CryptographicException)
                {
                    logger.LogDebug(ex, "Ignoring unparsable forwarded client certificate header");
                }
            }
        }

        await next(context);
    }

    public static X509Certificate2 Parse(string raw)
    {
        var value = raw.Trim();
        if (value.Contains('%', StringComparison.Ordinal))
        {
            value = Uri.UnescapeDataString(value);
        }

        if (value.Contains("-----BEGIN", StringComparison.Ordinal))
        {
            return X509Certificate2.CreateFromPem(value);
        }

        return X509CertificateLoader.LoadCertificate(Convert.FromBase64String(value));
    }
}
