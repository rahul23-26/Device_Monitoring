
using System.Threading.RateLimiting;
using EdgeAI.API;
using EdgeAI.API.Authentication;
using EdgeAI.API.Controllers;
using EdgeAI.API.Filters;
using EdgeAI.API.Middleware;
using EdgeAI.API.Workers;
using EdgeAI.Application;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Auth;
using EdgeAI.Application.Telemetry;
using EdgeAI.Infrastructure;
using EdgeAI.Infrastructure.Bootstrap;
using EdgeAI.Infrastructure.Persistence;
using EdgeAI.Infrastructure.Secrets;
using EdgeAI.Infrastructure.Security;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using OpenTelemetry.Metrics;
using Scalar.AspNetCore;
using Serilog;
using Serilog.Formatting.Compact;

var builder = WebApplication.CreateBuilder(args);

// ---- Configuration: appsettings (no secrets) < environment < container secrets < settings folder (assistant only) < Vault KV (when configured)
builder.Configuration.AddEnvironmentVariables("EDGEAI_");
builder.Configuration.AddKeyPerFile(builder.Configuration["SecretsDirectory"] ?? "/run/secrets", optional: true); // file Jwt__SigningKey -> Jwt:SigningKey
builder.Configuration.AddSettingsDirectory(builder.Configuration[SettingsDirectory.ConfigurationKey]); // file Assistant__ApiKey, put there after the installation
builder.Configuration.AddVaultKvIfConfigured();

// ---- Logging: structured JSON in production, readable console in development
builder.Host.UseSerilog((context, services, logger) =>
{
    logger.ReadFrom.Configuration(context.Configuration)
        .Enrich.FromLogContext()
        .Enrich.WithMachineName()
        .Enrich.WithProperty("Application", "EdgeAI.API");
    if (context.HostingEnvironment.IsDevelopment())
    {
        logger.WriteTo.Console();
    }
    else
    {
        logger.WriteTo.Console(new CompactJsonFormatter());
    }
});

// ---- Layers
builder.Services.AddInfrastructure();
builder.Services.AddApplication();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentActor, CurrentActor>();

// ---- Kestrel: accept client certificates at the TLS layer; the DeviceCertificate scheme validates them (chain, validity, registry).
builder.WebHost.ConfigureKestrel(k => k.ConfigureHttpsDefaults(h =>
{
    h.ClientCertificateMode = ClientCertificateMode.AllowCertificate;
    h.ClientCertificateValidation = (_, _, _) => true;
}));

// ---- Authentication: user JWT for the console, device client certificates (mTLS) for agents. Options resolve lazily so Vault/test configuration applies.
builder.Services.AddOptions<DeviceAuthOptions>().BindConfiguration(DeviceAuthOptions.SectionName);
builder.Services.AddOptions<EdgeAI.Application.Devices.AgentEndpointOptions>().BindConfiguration(EdgeAI.Application.Devices.AgentEndpointOptions.SectionName);
builder.Services.AddAuthentication(AuthSchemes.UserJwt)
    .AddJwtBearer(AuthSchemes.UserJwt)
    .AddScheme<DeviceCertificateOptions, DeviceCertificateAuthHandler>(AuthSchemes.DeviceCertificate, _ => { });
builder.Services.AddOptions<JwtBearerOptions>(AuthSchemes.UserJwt).Configure<IOptions<AuthOptions>>((o, auth) =>
{
    o.MapInboundClaims = false;
    // EventSource cannot set headers: the SSE stream accepts the access token as a query parameter (only on /stream paths).
    o.Events = new JwtBearerEvents
    {
        OnMessageReceived = ctx =>
        {
            if (ctx.Request.Path.Value?.EndsWith("/stream", StringComparison.OrdinalIgnoreCase) == true && ctx.Request.Query.TryGetValue("access_token", out var token) && !string.IsNullOrEmpty(token))
            {
                ctx.Token = token;
            }

            return Task.CompletedTask;
        },
    };
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = auth.Value.Issuer,
        ValidAudience = auth.Value.Audience,
        IssuerSigningKey = JwtTokenService.CreateKey(auth.Value.SigningKey),
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateIssuerSigningKey = true,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(30),
        NameClaimType = ClaimNames.Username,
        RoleClaimType = ClaimNames.Role,
    };
});

builder.Services.AddAuthorization(o =>
{
    // Deny by default: every endpoint needs an explicit [AllowAnonymous], [Authorize] or [RequirePermission].
    o.FallbackPolicy = new AuthorizationPolicyBuilder(AuthSchemes.UserJwt).RequireAuthenticatedUser().Build();
    // Device-only endpoints: a principal built from a client certificate, never a user token.
    o.AddPolicy(DevicePolicies.Device, p => p.AddAuthenticationSchemes(AuthSchemes.DeviceCertificate).RequireAuthenticatedUser().RequireClaim(ClaimNames.TokenType, ClaimNames.DeviceTokenType));
});
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
builder.Services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();

// ---- Rate limiting: brute-force protection on login, a generous per-client ceiling elsewhere
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(RateLimitPolicies.Login, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimiting:LoginPerMinute", 5), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    // Renewal needs a random 256-bit token, not a password to guess. With the sign-in limit a few page reloads would end a session.
    o.AddPolicy(RateLimitPolicies.Refresh, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimiting:RefreshPerMinute", 120), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.AddPolicy(RateLimitPolicies.Enrollment, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimiting:EnrollmentPerMinute", 10), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.AddPolicy(RateLimitPolicies.Assistant, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirst(ClaimNames.Subject)?.Value ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimiting:AssistantPerMinute", 12), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => RateLimitPartition.GetSlidingWindowLimiter(
        ctx.User.FindFirst(ClaimNames.Subject)?.Value ?? ctx.Connection.ClientCertificate?.Thumbprint ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new SlidingWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimiting:GlobalPerMinute", 600), Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0 }));
});

// ---- MVC, validation, audit, errors
builder.Services.AddControllers(o =>
{
    o.Filters.Add<ValidationActionFilter>();
    o.Filters.Add<AuditActionFilter>();
}).AddJsonOptions(o =>
{
    o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
    o.JsonSerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
});
builder.Services.Configure<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>(o => o.SuppressModelStateInvalidFilter = false);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();

// ---- OpenAPI + Scalar UI
// The contract generator reads these options, not the controller ones: without the converter it describes enums as numbers.
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddOpenApi("v1", o =>
{
    o.AddDocumentTransformer((doc, _, _) =>
    {
        doc.Info.Title = "Universal Edge AI Deployment Framework API";
        doc.Info.Version = "v1";
        doc.Components ??= new OpenApiComponents();
        doc.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        doc.Components.SecuritySchemes["bearer"] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT" };
        doc.Components.SecuritySchemes["mtls"] = new OpenApiSecurityScheme { Type = SecuritySchemeType.MutualTLS, Description = "Device client certificate issued at enrolment." };
        return Task.CompletedTask;
    });
});

// ---- Health, CORS, proxies
builder.Services.AddHealthChecks().AddDbContextCheck<EdgeAiDbContext>("postgresql", tags: ["ready"]);
var corsOrigins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod().WithExposedHeaders(CorrelationIdMiddleware.HeaderName)));
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Only the gateway may state the client address and scheme. Without an entry, only a proxy on this machine is trusted.
    foreach (var network in builder.Configuration.GetSection("ForwardedHeaders:TrustedNetworks").Get<string[]>() ?? [])
    {
        o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    }
});

// ---- Background workers
builder.Services.AddHostedService<PresenceMonitor>();
builder.Services.AddHostedService<RolloutWorker>();
builder.Services.AddHostedService<MonitoringWorker>();
builder.Services.AddHostedService<PlatformWorker>();
builder.Services.AddHostedService<TrainingWorker>();
builder.Services.AddSingleton<EdgeAI.Application.Registry.IAdapterSecrets, ConfigurationAdapterSecrets>();
builder.Services.AddSingleton<AdapterHost>();
builder.Services.AddHostedService<AdapterHostWorker>();

// ---- Metrics for Prometheus: HTTP, runtime and fleet/inference figures
builder.Services.AddOpenTelemetry().WithMetrics(m => m
    .AddAspNetCoreInstrumentation()
    .AddRuntimeInstrumentation()
    .AddMeter(PlatformMetrics.MeterName)
    .AddPrometheusExporter());

var app = builder.Build();

await DatabaseInitializer.InitializeAsync(app.Services, app.Configuration);

app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    // Https:Redirect=false is for a host whose published port is plain HTTP by contract (docker-compose.prod.yml): there is
    // no HTTPS address to send a browser to, and the redirect would point at the device port.
    if (app.Configuration.GetValue("Https:Redirect", true))
    {
        // Probes and Prometheus call from the internal network without TLS.
        app.UseWhen(c => !c.Request.Path.StartsWithSegments("/health") && !c.Request.Path.StartsWithSegments("/metrics"), b => b.UseHttpsRedirection());
    }
}

app.UseAgentDownloads();
app.UseConsole();
app.UseSerilogRequestLogging();
app.UseCors();
app.UseMiddleware<ForwardedClientCertificateMiddleware>();
app.UseAuthentication();
// After authentication, so each user and each device certificate has its own allowance even behind one shared address.
app.UseRateLimiter();
app.UseAuthorization();

app.MapControllers();
// Scraped from the internal network. Metrics:Port limits it to a separate listener; the gateway never routes /metrics.
var metrics = app.MapPrometheusScrapingEndpoint("/metrics").AllowAnonymous().DisableRateLimiting();
if (app.Configuration.GetValue<int?>("Metrics:Port") is { } metricsPort)
{
    metrics.RequireHost($"*:{metricsPort}");
}

app.MapOpenApi("/openapi/{documentName}.json").AllowAnonymous();
app.MapScalarApiReference("/swagger", o => o.WithTitle("EdgeAI API")).AllowAnonymous();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();

await app.RunAsync();

/// <summary>Exposed for WebApplicationFactory in API tests.</summary>
public partial class Program;
