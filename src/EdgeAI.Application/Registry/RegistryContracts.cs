using EdgeAI.Application.Common;
using EdgeAI.Integration;
using FluentValidation;

namespace EdgeAI.Application.Registry;

public sealed record DeviceTypeDto(Guid Id, Guid CategoryId, string Code, string Name, string DefaultIntegrationMode, string? Description, bool IsActive, int DeviceCount);

public sealed record DeviceCategoryDto(Guid Id, string Code, string Name, string? Description, int SortOrder, bool IsActive, IReadOnlyList<DeviceTypeDto> Types);

public sealed record SaveCategoryRequest(string Code, string Name, string? Description, int SortOrder, bool IsActive = true);

public sealed record SaveDeviceTypeRequest(Guid CategoryId, string Code, string Name, string DefaultIntegrationMode, string? Description, bool IsActive = true);

public sealed record ManufacturerDto(Guid Id, string Name, string? Website, string? Notes, int DeviceCount);

public sealed record SaveManufacturerRequest(string Name, string? Website, string? Notes);

public sealed record ProjectDto(Guid Id, string Code, string Name, string? Customer, string? Description, Guid? OrganisationId, bool IsActive, int DeviceCount, DateTimeOffset CreatedAt);

public sealed record SaveProjectRequest(string Code, string Name, string? Customer, string? Description, Guid? OrganisationId, bool IsActive = true);

public sealed record ProjectDeviceRequest(Guid DeviceId, string? Site, string? Location);

public sealed record ProjectMembershipDto(Guid ProjectId, string ProjectCode, string ProjectName, string? Site, string? Location);

public sealed record RelatedDeviceDto(Guid RelationshipId, Guid DeviceId, string DeviceCode, string Name, string Type, string IntegrationMode, string Status);

public sealed record CapabilityDto(string Name, string Value, string Source, DateTimeOffset RecordedAt);

public sealed record ConnectionDto(string AdapterKey, Guid? GatewayDeviceId, string State, DateTimeOffset? ConnectedSince, DateTimeOffset? LastReadingAt, DateTimeOffset? LastErrorAt, string? LastErrorCode,
    long Reconnects, long ReadErrors, long Timeouts, long SamplingGaps, long ReadingsPublished, long BadReadings, DateTimeOffset UpdatedAt);

/// <summary>A device as the registry knows it. A null field has not been supplied by anybody; it is not an empty value.</summary>
public sealed record RegistryDeviceDto(
    Guid Id, string DeviceCode, string Name, string IntegrationMode, string Status, string Health,
    Guid? CategoryId, string? Category, Guid? DeviceTypeId, string? DeviceType, Guid? ManufacturerId, string? Manufacturer,
    string? ModelNumber, string? SerialNumber, string? FirmwareVersion, string? ConnectionType, string? Location,
    string? OperatingSystem, string DataSource, DateTimeOffset? LastCommunicationAt, DateTimeOffset RegisteredAt,
    Guid? GatewayId, string? GatewayName, int ChildCount);

public sealed record RegistryDeviceDetailDto(
    RegistryDeviceDto Device,
    IReadOnlyList<ProjectMembershipDto> Projects,
    IReadOnlyList<RelatedDeviceDto> Parents,
    IReadOnlyList<RelatedDeviceDto> Children,
    IReadOnlyList<CapabilityDto> Capabilities,
    IReadOnlyList<string> Protocols,
    ConnectionDto? Connection);

public sealed record AddRegistryDeviceRequest(
    string DeviceCode, string Name, Guid DeviceTypeId, string IntegrationMode, Guid? ManufacturerId, string? ModelNumber, string? SerialNumber, string? FirmwareVersion,
    string? ConnectionType, string? Location, Guid? ProjectId, Guid? GatewayDeviceId, IReadOnlyList<string>? Protocols);

public sealed record UpdateDeviceProfileRequest(
    Guid? DeviceTypeId, Guid? ManufacturerId, string? ModelNumber, string? SerialNumber, string? FirmwareVersion, string? ConnectionType, IReadOnlyList<string>? Protocols);

public sealed record AddRelationshipRequest(Guid ParentDeviceId, string Type, string? Notes);

public sealed record SetCapabilityRequest(string Name, string Value, string Source);

public sealed record RegistryQuery : PagingQuery
{
    public Guid? ProjectId { get; init; }
    public Guid? CategoryId { get; init; }
    public Guid? DeviceTypeId { get; init; }
    public string? IntegrationMode { get; init; }
    public Guid? GatewayId { get; init; }
}

public sealed class SaveCategoryRequestValidator : AbstractValidator<SaveCategoryRequest>
{
    public SaveCategoryRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(32).Matches("^[A-Za-z0-9_]+$").WithMessage("Use letters, digits and underscores.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Description).MaximumLength(512);
    }
}

public sealed class SaveDeviceTypeRequestValidator : AbstractValidator<SaveDeviceTypeRequest>
{
    public SaveDeviceTypeRequestValidator()
    {
        RuleFor(x => x.CategoryId).NotEmpty();
        RuleFor(x => x.Code).NotEmpty().MaximumLength(48).Matches("^[A-Za-z0-9_]+$").WithMessage("Use letters, digits and underscores.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.DefaultIntegrationMode).Must(m => IntegrationModes.TryParse(m, out _)).WithMessage("Must be NATIVE_EDGE_AGENT, PROTOCOL_CONNECTED_DEVICE or EXTERNAL_ADAPTER_DEVICE.");
        RuleFor(x => x.Description).MaximumLength(512);
    }
}

public sealed class SaveManufacturerRequestValidator : AbstractValidator<SaveManufacturerRequest>
{
    public SaveManufacturerRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Website).MaximumLength(256);
        RuleFor(x => x.Notes).MaximumLength(512);
    }
}

public sealed class SaveProjectRequestValidator : AbstractValidator<SaveProjectRequest>
{
    public SaveProjectRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(32).Matches("^[A-Za-z0-9-]+$").WithMessage("Use letters, digits and dashes.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Customer).MaximumLength(128);
        RuleFor(x => x.Description).MaximumLength(512);
    }
}

public sealed class AddRegistryDeviceRequestValidator : AbstractValidator<AddRegistryDeviceRequest>
{
    public AddRegistryDeviceRequestValidator()
    {
        RuleFor(x => x.DeviceCode).NotEmpty().MaximumLength(64).Matches("^[A-Za-z0-9._-]+$").WithMessage("Use letters, digits, dots, dashes and underscores.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.DeviceTypeId).NotEmpty();
        RuleFor(x => x.IntegrationMode).Must(m => m is IntegrationModes.ProtocolConnectedDevice or IntegrationModes.ExternalAdapterDevice)
            .WithMessage("Devices that run the agent register themselves with an access key. Here only PROTOCOL_CONNECTED_DEVICE and EXTERNAL_ADAPTER_DEVICE are entered.");
        RuleFor(x => x.ModelNumber).MaximumLength(128);
        RuleFor(x => x.SerialNumber).MaximumLength(128);
        RuleFor(x => x.FirmwareVersion).MaximumLength(64);
        RuleFor(x => x.ConnectionType).MaximumLength(48);
        RuleFor(x => x.Location).MaximumLength(256);
        RuleForEach(x => x.Protocols).NotEmpty().MaximumLength(48);
    }
}

public sealed class UpdateDeviceProfileRequestValidator : AbstractValidator<UpdateDeviceProfileRequest>
{
    public UpdateDeviceProfileRequestValidator()
    {
        RuleFor(x => x.ModelNumber).MaximumLength(128);
        RuleFor(x => x.SerialNumber).MaximumLength(128);
        RuleFor(x => x.FirmwareVersion).MaximumLength(64);
        RuleFor(x => x.ConnectionType).MaximumLength(48);
        RuleForEach(x => x.Protocols).NotEmpty().MaximumLength(48);
    }
}

public sealed class SetCapabilityRequestValidator : AbstractValidator<SetCapabilityRequest>
{
    public SetCapabilityRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(64).Matches("^[a-z0-9_.:-]+$").WithMessage("Use lower-case letters, digits and _ . : -");
        RuleFor(x => x.Value).NotEmpty().MaximumLength(1024);
        RuleFor(x => x.Source).Must(s => s is "Manufacturer" or "Administrator" or "Unverified")
            .WithMessage("Must be Manufacturer, Administrator or Unverified. Discovered values are written by discovery only.");
    }
}

/// <summary>Names of the capabilities the platform itself reads. Others can be stored freely; they are shown, not interpreted.</summary>
public static class CapabilityNames
{
    public const string LocalAiExecution = "local_ai_execution";
    public const string GatewayRequired = "gateway_required";
    public const string Architecture = "architecture";
    public const string CpuModel = "cpu_model";
    public const string CpuCount = "cpu_count";
    public const string MemoryMb = "memory_mb";
    public const string StorageMb = "storage_mb";
    public const string StorageFreeMb = "storage_free_mb";
    public const string OperatingSystem = "operating_system";
    public const string Runtimes = "runtimes";
    public const string OnnxRuntimeVersion = "onnxruntime_version";
    public const string ExecutionProviders = "execution_providers";
    public const string Accelerators = "hardware_accelerators";
    /// <summary>Followed by the operator set domain, e.g. "max_opset:ai.onnx".</summary>
    public const string MaxOpsetPrefix = "max_opset:";
    public const string SensorTypes = "sensor_types";
    public const string DataFormats = "data_formats";
    public const string SamplingRateHz = "sampling_rate_hz";
    public const string DeviceApis = "device_apis";
    /// <summary>The metric names one read of the device delivered, as found by discovery.</summary>
    public const string Metrics = "metrics";
}
