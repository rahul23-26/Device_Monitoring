using EdgeAI.API.Authentication;
using EdgeAI.Application.Common;
using EdgeAI.Application.Models;
using EdgeAI.Application.Registry;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Mvc;

namespace EdgeAI.API.Controllers;

/// <summary>Device categories, device types and manufacturers. They are rows an administrator maintains; no screen or rule names one in code.</summary>
[ApiController]
[Route("api/registry")]
[Produces("application/json")]
public sealed class DeviceTaxonomyController(IRegistryService registry) : ControllerBase
{
    [HttpGet("categories")]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<IReadOnlyList<DeviceCategoryDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DeviceCategoryDto>>> Categories(CancellationToken ct) => Ok(await registry.CategoriesAsync(ct));

    [HttpPost("categories")]
    [RequirePermission(PermissionCodes.SystemManage)]
    [ProducesResponseType<DeviceCategoryDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DeviceCategoryDto>> CreateCategory([FromBody] SaveCategoryRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await registry.SaveCategoryAsync(null, request, ct));

    [HttpPut("categories/{id:guid}")]
    [RequirePermission(PermissionCodes.SystemManage)]
    [ProducesResponseType<DeviceCategoryDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DeviceCategoryDto>> UpdateCategory(Guid id, [FromBody] SaveCategoryRequest request, CancellationToken ct) => Ok(await registry.SaveCategoryAsync(id, request, ct));

    [HttpPost("device-types")]
    [RequirePermission(PermissionCodes.SystemManage)]
    [ProducesResponseType<DeviceTypeDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DeviceTypeDto>> CreateType([FromBody] SaveDeviceTypeRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await registry.SaveTypeAsync(null, request, ct));

    [HttpPut("device-types/{id:guid}")]
    [RequirePermission(PermissionCodes.SystemManage)]
    [ProducesResponseType<DeviceTypeDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DeviceTypeDto>> UpdateType(Guid id, [FromBody] SaveDeviceTypeRequest request, CancellationToken ct) => Ok(await registry.SaveTypeAsync(id, request, ct));

    [HttpGet("manufacturers")]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<IReadOnlyList<ManufacturerDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ManufacturerDto>>> Manufacturers(CancellationToken ct) => Ok(await registry.ManufacturersAsync(ct));

    [HttpPost("manufacturers")]
    [RequirePermission(PermissionCodes.SystemManage)]
    [ProducesResponseType<ManufacturerDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ManufacturerDto>> CreateManufacturer([FromBody] SaveManufacturerRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await registry.SaveManufacturerAsync(null, request, ct));

    [HttpPut("manufacturers/{id:guid}")]
    [RequirePermission(PermissionCodes.SystemManage)]
    [ProducesResponseType<ManufacturerDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ManufacturerDto>> UpdateManufacturer(Guid id, [FromBody] SaveManufacturerRequest request, CancellationToken ct) => Ok(await registry.SaveManufacturerAsync(id, request, ct));
}

/// <summary>Customer projects and the devices in them. A device can be in several projects.</summary>
[ApiController]
[Route("api/projects")]
[Produces("application/json")]
public sealed class ProjectsController(IRegistryService registry) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<IReadOnlyList<ProjectDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ProjectDto>>> List(CancellationToken ct) => Ok(await registry.ProjectsAsync(ct));

    [HttpPost]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<ProjectDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ProjectDto>> Create([FromBody] SaveProjectRequest request, CancellationToken ct) => StatusCode(StatusCodes.Status201Created, await registry.SaveProjectAsync(null, request, ct));

    [HttpPut("{id:guid}")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<ProjectDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ProjectDto>> Update(Guid id, [FromBody] SaveProjectRequest request, CancellationToken ct) => Ok(await registry.SaveProjectAsync(id, request, ct));

    [HttpPost("{id:guid}/devices")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> AddDevice(Guid id, [FromBody] ProjectDeviceRequest request, CancellationToken ct)
    {
        await registry.AddToProjectAsync(id, request, ct);
        return NoContent();
    }

    [HttpDelete("{id:guid}/devices/{deviceId:guid}")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveDevice(Guid id, Guid deviceId, CancellationToken ct)
    {
        await registry.RemoveFromProjectAsync(id, deviceId, ct);
        return NoContent();
    }
}

/// <summary>
/// The universal device registry: every device whatever its kind, with how it is reached (agent, protocol, external adapter),
/// what is known about it and from where, its gateway and parts, its adapter and its data.
/// </summary>
[ApiController]
[Route("api/registry/devices")]
[Produces("application/json")]
public sealed class RegistryDevicesController(IRegistryService registry, IIntegrationService integration, IDeviceDataService data) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<PagedResult<RegistryDeviceDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<RegistryDeviceDto>>> List([FromQuery] RegistryQuery query, CancellationToken ct) => Ok(await registry.DevicesAsync(query, ct));

    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<RegistryDeviceDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RegistryDeviceDetailDto>> Get(Guid id, CancellationToken ct) => Ok(await registry.DeviceAsync(id, ct));

    /// <summary>Registers a device that cannot run the agent (a PLC, a sensor, a POS terminal). Devices with the agent enrol themselves.</summary>
    [HttpPost]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<RegistryDeviceDetailDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RegistryDeviceDetailDto>> Register([FromBody] AddRegistryDeviceRequest request, CancellationToken ct)
    {
        var created = await registry.RegisterAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Device.Id }, created);
    }

    [HttpPut("{id:guid}/profile")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<RegistryDeviceDetailDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<RegistryDeviceDetailDto>> UpdateProfile(Guid id, [FromBody] UpdateDeviceProfileRequest request, CancellationToken ct) => Ok(await registry.UpdateProfileAsync(id, request, ct));

    // ------------------------------------------------------------------ gateway and parts

    [HttpPost("{id:guid}/relationships")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<RegistryDeviceDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RegistryDeviceDetailDto>> AddRelationship(Guid id, [FromBody] AddRelationshipRequest request, CancellationToken ct) => Ok(await registry.AddRelationshipAsync(id, request, ct));

    [HttpDelete("{id:guid}/relationships/{relationshipId:guid}")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveRelationship(Guid id, Guid relationshipId, CancellationToken ct)
    {
        await registry.RemoveRelationshipAsync(id, relationshipId, ct);
        return NoContent();
    }

    // ------------------------------------------------------------------ capabilities

    /// <summary>Enters a capability by hand. The source says whether it is the manufacturer's statement, the administrator's, or not verified.</summary>
    [HttpPut("{id:guid}/capabilities")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<RegistryDeviceDetailDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<RegistryDeviceDetailDto>> SetCapability(Guid id, [FromBody] SetCapabilityRequest request, CancellationToken ct) => Ok(await registry.SetCapabilityAsync(id, request, ct));

    [HttpDelete("{id:guid}/capabilities/{name}")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveCapability(Guid id, string name, CancellationToken ct)
    {
        await registry.RemoveCapabilityAsync(id, name, ct);
        return NoContent();
    }

    /// <summary>Asks the device, or reads what its agent reported, and stores the answers as discovered. Notes say what could not be found out.</summary>
    [HttpPost("{id:guid}/discover")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<DiscoveryResultDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DiscoveryResultDto>> Discover(Guid id, CancellationToken ct) => Ok(await integration.DiscoverAsync(id, ct));

    // ------------------------------------------------------------------ adapter

    [HttpGet("{id:guid}/adapter")]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<AdapterConfigurationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult<AdapterConfigurationDto>> Adapter(Guid id, CancellationToken ct) =>
        await integration.ConfigurationAsync(id, ct) is { } configuration ? Ok(configuration) : NoContent();

    [HttpPut("{id:guid}/adapter")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<AdapterConfigurationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AdapterConfigurationDto>> SaveAdapter(Guid id, [FromBody] SaveAdapterConfigurationRequest request, CancellationToken ct) => Ok(await integration.SaveConfigurationAsync(id, request, ct));

    [HttpDelete("{id:guid}/adapter")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveAdapter(Guid id, CancellationToken ct)
    {
        await integration.DeleteConfigurationAsync(id, ct);
        return NoContent();
    }

    /// <summary>Connects once with the stored or the given settings and returns what one read delivers. Nothing is stored.</summary>
    [HttpPost("{id:guid}/adapter/test")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<ConnectionTestDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ConnectionTestDto>> TestAdapter(Guid id, [FromBody] TestConnectionRequest request, CancellationToken ct) => Ok(await integration.TestAsync(id, request, ct));

    // ------------------------------------------------------------------ mapping to model inputs

    [HttpGet("{id:guid}/mappings")]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<IReadOnlyList<InputMappingDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<InputMappingDto>>> Mappings(Guid id, CancellationToken ct) => Ok(await integration.MappingsAsync(id, ct));

    [HttpPut("{id:guid}/mappings")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<InputMappingDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<InputMappingDto>> SaveMapping(Guid id, [FromBody] SaveInputMappingRequest request, CancellationToken ct) => Ok(await integration.SaveMappingAsync(id, request, ct));

    [HttpDelete("{id:guid}/mappings/{mappingId:guid}")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveMapping(Guid id, Guid mappingId, CancellationToken ct)
    {
        await integration.DeleteMappingAsync(id, mappingId, ct);
        return NoContent();
    }

    // ------------------------------------------------------------------ data and health

    /// <summary>Health in the terms of this kind of device. What it cannot report is listed as not available, never returned as zero.</summary>
    [HttpGet("{id:guid}/health")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    [ProducesResponseType<DeviceHealthViewDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DeviceHealthViewDto>> Health(Guid id, CancellationToken ct) => Ok(await data.HealthAsync(id, ct));

    [HttpGet("{id:guid}/readings/latest")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    [ProducesResponseType<IReadOnlyList<ReadingDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ReadingDto>>> LatestReadings(Guid id, CancellationToken ct) => Ok(await data.LatestReadingsAsync(id, ct));

    [HttpGet("{id:guid}/readings")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    [ProducesResponseType<IReadOnlyList<ReadingDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ReadingDto>>> Readings(Guid id, [FromQuery] ReadingQuery query, CancellationToken ct) => Ok(await data.ReadingsAsync(id, query, ct));
}

/// <summary>The adapters this platform has, and the integrations it names but does not include.</summary>
[ApiController]
[Route("api/integration")]
[Produces("application/json")]
public sealed class IntegrationController(IIntegrationService integration) : ControllerBase
{
    [HttpGet("adapters")]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<AdapterCatalogueDto>(StatusCodes.Status200OK)]
    public ActionResult<AdapterCatalogueDto> Adapters() => Ok(integration.Catalogue());

    /// <summary>Checks adapter settings without contacting a device.</summary>
    [HttpPost("validate")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<SettingsValidationDto>(StatusCodes.Status200OK)]
    public ActionResult<SettingsValidationDto> Validate([FromBody] ValidateSettingsRequest request) => Ok(integration.Validate(request));
}

/// <summary>What the file of a model version contains, read from the file.</summary>
[ApiController]
[Route("api/models/{modelId:guid}/versions/{versionId:guid}")]
[Produces("application/json")]
public sealed class ModelInspectionController(IModelInspectionService inspection) : ControllerBase
{
    [HttpGet("inspection")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<ModelInspectionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ModelInspectionDto>> Get(Guid modelId, Guid versionId, CancellationToken ct) => Ok(await inspection.GetAsync(modelId, versionId, ct));

    /// <summary>Reads the stored file again, for versions uploaded before inspection existed.</summary>
    [HttpPost("inspect")]
    [RequirePermission(PermissionCodes.ModelsManage)]
    [ProducesResponseType<ModelInspectionDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ModelInspectionDto>> Inspect(Guid modelId, Guid versionId, CancellationToken ct) => Ok(await inspection.InspectAsync(modelId, versionId, ct));
}

/// <summary>Can this model version serve this device, where would it run, and why.</summary>
[ApiController]
[Route("api/compatibility")]
[Produces("application/json")]
public sealed class CompatibilityController(ICompatibilityService compatibility) : ControllerBase
{
    /// <summary>Results of earlier checks, for a model version or a device.</summary>
    [HttpGet]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<IReadOnlyList<DeviceCompatibilityDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DeviceCompatibilityDto>>> Stored([FromQuery] Guid? versionId, [FromQuery] Guid? deviceId, CancellationToken ct) => Ok(await compatibility.StoredAsync(versionId, deviceId, ct));

    [HttpPost("{versionId:guid}/devices/{deviceId:guid}")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<DeviceCompatibilityDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeviceCompatibilityDto>> Evaluate(Guid versionId, Guid deviceId, CancellationToken ct) => Ok(await compatibility.EvaluateAsync(versionId, deviceId, ct));

    /// <summary>Checks a model version against named devices, a device group or a project (at most 200 devices).</summary>
    [HttpPost("{versionId:guid}")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<IReadOnlyList<DeviceCompatibilityDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DeviceCompatibilityDto>>> EvaluateMany(Guid versionId, [FromBody] EvaluateCompatibilityRequest request, CancellationToken ct) => Ok(await compatibility.EvaluateManyAsync(versionId, request, ct));
}

/// <summary>Errors of devices, runtimes and adapters in one form, each with the original words of the device or library.</summary>
[ApiController]
[Route("api/errors")]
[Produces("application/json")]
public sealed class ErrorsController(IDeviceDataService data) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    [ProducesResponseType<PagedResult<PlatformErrorDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<PlatformErrorDto>>> List([FromQuery] ErrorQuery query, CancellationToken ct) => Ok(await data.ErrorsAsync(query, ct));

    [HttpGet("summary")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    [ProducesResponseType<ErrorSummaryDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ErrorSummaryDto>> Summary([FromQuery] Guid? projectId, CancellationToken ct) => Ok(await data.ErrorSummaryAsync(projectId, ct));

    /// <param name="kind">"device" or "adapter".</param>
    [HttpPut("{kind}/{id:guid}/resolution")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<PlatformErrorDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PlatformErrorDto>> SetResolution(string kind, Guid id, [FromBody] SetResolutionRequest request, CancellationToken ct) => Ok(await data.SetResolutionAsync(kind, id, request, ct));
}
