using System.Text.Json;
using EdgeAI.API.Authentication;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Application.Telemetry;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace EdgeAI.API.Controllers;

/// <summary>Device uploads (mTLS) and the aggregated views behind the dashboard and telemetry screens (user JWT).</summary>
[ApiController]
[Route("api/telemetry")]
[Produces("application/json")]
public sealed class TelemetryController(ITelemetryIngestService ingest, ITelemetryQueryService queries, IMemoryCache cache, IServiceScopeFactory scopes) : ControllerBase
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

    /// <summary>Stores a batch of inference windows. Safe to repeat: ids already stored are acknowledged again.</summary>
    [HttpPost("inference")]
    [AuthorizeDevice]
    [ProducesResponseType<TelemetryAck>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TelemetryAck>> Inference([FromBody] InferenceTelemetryBatch batch, CancellationToken ct) => Accepted(await ingest.IngestInferenceAsync(batch, ct));

    /// <summary>Stores a batch of resource samples (CPU, memory, disk, network, buffer).</summary>
    [HttpPost("device")]
    [AuthorizeDevice]
    [ProducesResponseType<TelemetryAck>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TelemetryAck>> Device([FromBody] DeviceTelemetryBatch batch, CancellationToken ct) => Accepted(await ingest.IngestDeviceAsync(batch, ct));

    /// <summary>The 12 dashboard KPIs, transfer savings, device health and the trend for 1h, 24h or 7d. source=real leaves out generated and unlabelled data.</summary>
    [HttpGet("dashboard")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    public async Task<ActionResult<DashboardDto>> Dashboard([FromQuery] string range = "1h", [FromQuery] string source = "all", CancellationToken ct = default) => Ok(await DashboardAsync(queries, range, source, ct));

    /// <summary>Server-sent events: the dashboard, refreshed every five seconds.</summary>
    [HttpGet("stream")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    [Produces("text/event-stream")]
    public async Task Stream([FromQuery] string range = "1h", [FromQuery] string source = "all", CancellationToken ct = default)
    {
        var first = await DashboardAsync(queries, range, source, ct); // an invalid range fails before the stream starts
        Response.Headers.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";
        try
        {
            await WriteAsync(first, ct);
            using var timer = new PeriodicTimer(RefreshInterval);
            while (await timer.WaitForNextTickAsync(ct))
            {
                // A fresh scope per refresh: the request's own database connection is not held for the life of the stream.
                using var scope = scopes.CreateScope();
                await WriteAsync(await DashboardAsync(scope.ServiceProvider.GetRequiredService<ITelemetryQueryService>(), range, source, ct), ct);
            }
        }
        catch (OperationCanceledException)
        {
            // client disconnected
        }
    }

    [HttpGet("devices/{id:guid}")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    public async Task<ActionResult<DeviceTelemetryDto>> ForDevice(Guid id, [FromQuery] TelemetryRangeQuery query, CancellationToken ct) => Ok(await queries.DeviceAsync(id, query, ct));

    /// <summary>All versions of a model: totals, per-version comparison and trend.</summary>
    [HttpGet("models/{id:guid}")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    public async Task<ActionResult<ModelTelemetryDto>> ForModel(Guid id, [FromQuery] TelemetryRangeQuery query, CancellationToken ct) => Ok(await queries.ModelAsync(id, query, ct));

    [HttpGet("models/{id:guid}/versions/{versionId:guid}")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    public async Task<ActionResult<VersionTelemetryDto>> ForVersion(Guid id, Guid versionId, [FromQuery] TelemetryRangeQuery query, CancellationToken ct) => Ok(await queries.VersionAsync(id, versionId, query, ct));

    /// <summary>Failures grouped by error code, device and model version.</summary>
    [HttpGet("errors")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    public async Task<ActionResult<ErrorAnalysisDto>> Errors([FromQuery] TelemetryRangeQuery query, CancellationToken ct) => Ok(await queries.ErrorsAsync(query, ct));

    /// <summary>Raw sensor bytes against uploaded bytes, for the fleet and per device.</summary>
    [HttpGet("transfer-savings")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    public async Task<ActionResult<TransferSavingsReportDto>> TransferSavings([FromQuery] TelemetryRangeQuery query, CancellationToken ct) => Ok(await queries.TransferSavingsAsync(query, ct));

    /// <summary>Cached briefly, so many open dashboards cost one set of queries.</summary>
    private async Task<DashboardDto> DashboardAsync(ITelemetryQueryService service, string range, string source, CancellationToken ct)
    {
        var realOnly = source switch
        {
            "all" => false,
            "real" => true,
            _ => throw new FluentValidation.ValidationException([new FluentValidation.Results.ValidationFailure("source", "Use all or real.")]),
        };
        var span = range switch
        {
            "1h" => TimeSpan.FromHours(1),
            "24h" => TimeSpan.FromHours(24),
            "7d" => TimeSpan.FromDays(7),
            _ => throw new FluentValidation.ValidationException([new FluentValidation.Results.ValidationFailure("range", "Use 1h, 24h or 7d.")]),
        };
        return (await cache.GetOrCreateAsync($"dashboard:{HttpContext.RequestServices.GetRequiredService<ICurrentActor>().OrganisationId}:{range}:{source}", entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(3);
            return service.DashboardAsync(span, realOnly, ct);
        }))!;
    }

    private async Task WriteAsync(DashboardDto dashboard, CancellationToken ct)
    {
        await Response.WriteAsync($"event: dashboard\ndata: {JsonSerializer.Serialize(dashboard, JsonDefaults.Options)}\n\n", ct);
        await Response.Body.FlushAsync(ct);
    }
}

[ApiController]
[Route("api/drift")]
[Produces("application/json")]
public sealed class DriftController(IDriftQueryService drift) : ControllerBase
{
    /// <summary>Latest fleet-level drift per model version and input feature.</summary>
    [HttpGet]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    public async Task<ActionResult<IReadOnlyList<DriftMetricDto>>> Overview(CancellationToken ct) => Ok(await drift.OverviewAsync(ct));

    [HttpGet("models/{id:guid}")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    public async Task<ActionResult<IReadOnlyList<DriftMetricDto>>> ForModel(Guid id, [FromQuery] DriftQuery query, CancellationToken ct) => Ok(await drift.ModelAsync(id, query, ct));

    /// <summary>Inputs currently at Warning or Critical, for the fleet and for single devices.</summary>
    [HttpGet("alerts")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    public async Task<ActionResult<IReadOnlyList<DriftMetricDto>>> Alerts(CancellationToken ct) => Ok(await drift.AlertsAsync(ct));
}

public sealed record DeviceCaDto(string ChainPem, string Subject, DateTimeOffset NotAfter, int ActiveCertificates, int RevokedCertificates);

[ApiController]
[Route("api/system/ca")]
[Produces("application/json")]
public sealed class DeviceCaController(ICertificateAuthority authority, IEdgeAiDbContext db) : ControllerBase
{
    /// <summary>Public chain of the device CA and how many certificates it has issued.</summary>
    [HttpGet]
    [RequirePermission(PermissionCodes.SystemManage)]
    public async Task<ActionResult<DeviceCaDto>> Get(CancellationToken ct)
    {
        var issuer = (await authority.GetTrustedIssuersAsync(ct))[0];
        var counts = await db.DeviceCertificates.AsNoTracking().GroupBy(c => c.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return Ok(new DeviceCaDto(await authority.GetCaChainPemAsync(ct), issuer.Subject, issuer.NotAfter.ToUniversalTime(),
            counts.GetValueOrDefault(CertificateStatus.Active), counts.GetValueOrDefault(CertificateStatus.Revoked)));
    }
}
