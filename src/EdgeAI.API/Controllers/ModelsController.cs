using EdgeAI.API.Authentication;
using EdgeAI.API.Filters;
using EdgeAI.Application.Common;
using EdgeAI.Application.Models;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Constants;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;

namespace EdgeAI.API.Controllers;

/// <summary>Multipart form for a new model version: the model file plus metadata fields (specs as JSON strings).</summary>
public sealed class UploadModelVersionForm
{
    public required IFormFile File { get; set; }
    public required string Version { get; set; }
    public ModelFormat? Format { get; set; }
    /// <summary>JSON array of {name, dtype, shape[]}.</summary>
    public required string InputSpec { get; set; }
    public required string OutputSpec { get; set; }
    public required List<Guid> TargetDeviceClassIds { get; set; }
    /// <summary>Optional JSON object feature -> {mean, std, min, max, histogramEdges[], histogramCounts[]}.</summary>
    public string? BaselineStats { get; set; }
    public string? ReleaseNotes { get; set; }
}

public sealed record RevokeVersionRequest(string Reason);

[ApiController]
[Route("api/models")]
[Produces("application/json")]
public sealed class ModelsController(IModelService models, IPackagingService packaging, ISigningService signing, IVerificationService verification, IValidator<CreateModelVersionRequest> uploadValidator) : ControllerBase
{
    // ------------------------------------------------------------------ models

    [HttpGet]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<PagedResult<ModelDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<ModelDto>>> List([FromQuery] ModelListQuery query, CancellationToken ct) => Ok(await models.ListAsync(query, ct));

    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<ModelDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ModelDto>> Get(Guid id, CancellationToken ct) => Ok(await models.GetAsync(id, ct));

    [HttpPost]
    [RequirePermission(PermissionCodes.ModelsManage)]
    [ProducesResponseType<ModelDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ModelDto>> Create([FromBody] CreateModelRequest request, CancellationToken ct)
    {
        var created = await models.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [RequirePermission(PermissionCodes.ModelsManage)]
    [ProducesResponseType<ModelDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ModelDto>> Update(Guid id, [FromBody] UpdateModelRequest request, CancellationToken ct) => Ok(await models.UpdateAsync(id, request, ct));

    // ---------------------------------------------------------------- versions

    [HttpGet("{id:guid}/versions")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<IReadOnlyList<ModelVersionDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ModelVersionDto>>> ListVersions(Guid id, CancellationToken ct) => Ok(await models.ListVersionsAsync(id, ct));

    [HttpGet("{id:guid}/versions/{versionId:guid}")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<ModelVersionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ModelVersionDto>> GetVersion(Guid id, Guid versionId, CancellationToken ct) => Ok(await models.GetVersionAsync(id, versionId, ct));

    /// <summary>Uploads a model file (ONNX or TFLite) with its metadata. The file is validated by size, extension and content before it is stored.</summary>
    [HttpPost("{id:guid}/versions")]
    [RequirePermission(PermissionCodes.ModelsManage)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(1024L * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 1024L * 1024 * 1024)]
    [ProducesResponseType<ModelVersionDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ModelVersionDto>> UploadVersion(Guid id, [FromForm] UploadModelVersionForm form, CancellationToken ct)
    {
        var request = new CreateModelVersionRequest(form.Version, form.Format, form.InputSpec, form.OutputSpec, form.TargetDeviceClassIds, form.BaselineStats, form.ReleaseNotes);
        // The form is mapped by hand, so the request validator runs here instead of in the action filter.
        await uploadValidator.ValidateAndThrowAsync(request, ct);
        var file = new UploadedFile(form.File.FileName, form.File.Length, form.File.OpenReadStream);
        var created = await models.UploadVersionAsync(id, request, file, ct);
        return CreatedAtAction(nameof(GetVersion), new { id, versionId = created.Id }, created);
    }

    [HttpPut("{id:guid}/versions/{versionId:guid}")]
    [RequirePermission(PermissionCodes.ModelsManage)]
    [ProducesResponseType<ModelVersionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ModelVersionDto>> UpdateVersion(Guid id, Guid versionId, [FromBody] UpdateModelVersionRequest request, CancellationToken ct) =>
        Ok(await models.UpdateVersionAsync(id, versionId, request, ct));

    /// <summary>Builds the manifest and the .edgepkg archive for the version (Uploaded/Packaged/Signed/Verified -> Packaged).</summary>
    [HttpPost("{id:guid}/versions/{versionId:guid}/package")]
    [RequirePermission(PermissionCodes.ModelsManage)]
    [ProducesResponseType<ModelVersionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ModelVersionDto>> Package(Guid id, Guid versionId, CancellationToken ct) => Ok(await packaging.PackageAsync(id, versionId, ct));

    /// <summary>Signs the current package manifest with the active ECDSA P-256 key (Packaged -> Signed).</summary>
    [HttpPost("{id:guid}/sign")]
    [RequirePermission(PermissionCodes.ModelsSign)]
    [ProducesResponseType<ModelVersionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ModelVersionDto>> Sign(Guid id, [FromBody] VersionIdRequest request, CancellationToken ct) => Ok(await signing.SignAsync(id, request.VersionId, ct));

    /// <summary>Verifies the signature and every file hash of the current package and records the result (Signed -> Verified on success).</summary>
    [HttpPost("{id:guid}/verify")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<VerificationResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<VerificationResultDto>> Verify(Guid id, [FromBody] VersionIdRequest request, CancellationToken ct) => Ok(await verification.VerifyAsync(id, request.VersionId, ct));

    [HttpPost("{id:guid}/versions/{versionId:guid}/release")]
    [RequirePermission(PermissionCodes.ModelsManage)]
    [ProducesResponseType<ModelVersionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ModelVersionDto>> Release(Guid id, Guid versionId, CancellationToken ct) => Ok(await models.ReleaseAsync(id, versionId, ct));

    [HttpPost("{id:guid}/versions/{versionId:guid}/deprecate")]
    [RequirePermission(PermissionCodes.ModelsManage)]
    [ProducesResponseType<ModelVersionDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ModelVersionDto>> Deprecate(Guid id, Guid versionId, CancellationToken ct) => Ok(await models.DeprecateAsync(id, versionId, ct));

    [HttpPost("{id:guid}/versions/{versionId:guid}/revoke")]
    [RequirePermission(PermissionCodes.ModelsSign)]
    [ProducesResponseType<ModelVersionDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ModelVersionDto>> Revoke(Guid id, Guid versionId, [FromBody] RevokeVersionRequest request, CancellationToken ct) =>
        Ok(await models.RevokeAsync(id, versionId, request.Reason, ct));

    [HttpGet("{id:guid}/versions/{versionId:guid}/manifest")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(object))]
    public async Task<IActionResult> Manifest(Guid id, Guid versionId, CancellationToken ct) => Content(await models.GetManifestJsonAsync(id, versionId, ct), "application/json");

    /// <summary>Time-limited download link: a presigned object-storage URL, or this API's own streaming endpoint when storage cannot presign.</summary>
    [HttpGet("{id:guid}/versions/{versionId:guid}/download")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<DownloadLinkDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DownloadLinkDto>> Download(Guid id, Guid versionId, CancellationToken ct) =>
        Ok(await models.GetDownloadLinkAsync(id, versionId, _ => new Uri(Url.ActionLink(nameof(DownloadContent), values: new { id, versionId })!), ct));

    [HttpGet("{id:guid}/versions/{versionId:guid}/download/content")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> DownloadContent(Guid id, Guid versionId, CancellationToken ct)
    {
        var package = await models.OpenPackageAsync(id, versionId, ct);
        return File(package.Content, "application/zip", $"{versionId}.edgepkg");
    }

    [HttpGet("{id:guid}/versions/{versionId:guid}/compatibility")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<CompatibilityDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<CompatibilityDto>> Compatibility(Guid id, Guid versionId, CancellationToken ct) => Ok(await models.GetCompatibilityAsync(id, versionId, ct));
}

[ApiController]
[Route("api/system/signing-keys")]
[Produces("application/json")]
public sealed class SigningKeysController(ISigningKeyService keys) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.SystemManage)]
    [ProducesResponseType<IReadOnlyList<SigningKeyDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SigningKeyDto>>> List(CancellationToken ct) => Ok(await keys.ListAsync(ct));

    [HttpPost("rotate")]
    [RequirePermission(PermissionCodes.SystemManage)]
    [ProducesResponseType<SigningKeyDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<SigningKeyDto>> Rotate(CancellationToken ct) => Ok(await keys.RotateAsync(ct));
}
