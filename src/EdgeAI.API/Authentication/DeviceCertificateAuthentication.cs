using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Encodings.Web;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Devices;
using EdgeAI.Domain.Enums;
using EdgeAI.Infrastructure.Security;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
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
    /// Addresses of gateways allowed to set <see cref="ForwardedCertificateHeader"/>. The same machine is always allowed;
    /// from any other address the header is ignored, so a port reachable on the network cannot be used to pose as a device.
    /// </summary>
    public string[]? TrustedProxies { get; set; }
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
    TimeProvider clock) : AuthenticationHandler<DeviceCertificateOptions>(options, loggerFactory, encoder)
{
    private const string RevokedItem = "edgeai.device_cert.revoked";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var cert = Context.Connection.ClientCertificate;
        if (cert is null)
        {
            return AuthenticateResult.NoResult();
        }

        var now = clock.GetUtcNow();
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
/// Populates <see cref="ConnectionInfo.ClientCertificate"/> from a gateway header when DeviceAuth:ForwardedCertificateHeader
/// is configured and the connection itself carried no certificate. Accepts base64 DER or URL-encoded PEM.
/// </summary>
public sealed class ForwardedClientCertificateMiddleware(RequestDelegate next, IOptions<DeviceAuthOptions> options, ILogger<ForwardedClientCertificateMiddleware> logger)
{
    private readonly string? _header = string.IsNullOrWhiteSpace(options.Value.ForwardedCertificateHeader) ? null : options.Value.ForwardedCertificateHeader.Trim();

    private readonly HashSet<System.Net.IPAddress> _trustedProxies = (options.Value.TrustedProxies ?? [])
        .Select(p => System.Net.IPAddress.TryParse(p, out var ip) ? ip : null)
        .OfType<System.Net.IPAddress>()
        .Select(ip => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip)
        .ToHashSet();

    public async Task InvokeAsync(HttpContext context)
    {
        if (_header is not null && context.Request.Headers.ContainsKey(_header) && !FromTrustedProxy(context.Connection.RemoteIpAddress))
        {
            // A certificate is public: anyone who has seen one could send it in this header. Only a gateway may set it.
            logger.LogWarning("Ignoring forwarded client certificate header from untrusted address {Address}", context.Connection.RemoteIpAddress);
        }
        else if (_header is not null && context.Connection.ClientCertificate is null && context.Request.Headers.TryGetValue(_header, out var values))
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

    /// <summary>The same machine (a local gateway, or the in-process test server, which has no address) or a configured gateway.</summary>
    private bool FromTrustedProxy(System.Net.IPAddress? remote)
    {
        if (remote is null || System.Net.IPAddress.IsLoopback(remote))
        {
            return true;
        }

        return _trustedProxies.Contains(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote);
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
