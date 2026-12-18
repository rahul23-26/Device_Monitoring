using System.Text.Json;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Agent;
using FluentValidation;

namespace EdgeAI.Application.Devices;

// ------------------------------------------------------------------------------------------------ classes / groups

public sealed record DeviceClassDto(Guid Id, string Code, string Name, string Architecture, IReadOnlyList<ModelFormat> SupportedFormats, int MinMemoryMb, bool SupportsLocalPythonRuntime, string? Description, int DeviceCount);

public sealed record DeviceGroupRefDto(Guid Id, string Name);

public sealed record DeviceGroupDto(
    Guid Id,
    string Name,
    string? Description,
    int DeviceCount,
    IReadOnlyDictionary<string, int> StatusBreakdown,
    IReadOnlyDictionary<string, int> HealthBreakdown,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record CreateDeviceGroupRequest(string Name, string? Description);
public sealed record UpdateDeviceGroupRequest(string Name, string? Description);
public sealed record AddGroupDevicesRequest(IReadOnlyList<Guid> DeviceIds);

public sealed class CreateDeviceGroupRequestValidator : AbstractValidator<CreateDeviceGroupRequest>
{
    public CreateDeviceGroupRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Description).MaximumLength(512);
    }
}

public sealed class UpdateDeviceGroupRequestValidator : AbstractValidator<UpdateDeviceGroupRequest>
{
    public UpdateDeviceGroupRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Description).MaximumLength(512);
    }
}

public sealed class AddGroupDevicesRequestValidator : AbstractValidator<AddGroupDevicesRequest>
{
    public AddGroupDevicesRequestValidator() => RuleFor(x => x.DeviceIds).NotEmpty().Must(ids => ids.Count <= 1000).WithMessage("At most 1000 devices per request.");
}

// ------------------------------------------------------------------------------------------------ enrollment tokens

public enum EnrollmentTokenState
{
    Active,
    Used,
    Expired,
    Revoked,
}

/// <summary>DeviceCode: the key registers only this device code (set when an administrator created the device first).</summary>
public sealed record CreateEnrollmentTokenRequest(Guid DeviceClassId, Guid? DeviceGroupId, string? Description, int TtlHours = 24, string? DeviceCode = null);

public sealed record EnrollmentTokenDto(
    Guid Id,
    Guid DeviceClassId,
    string DeviceClassCode,
    Guid? DeviceGroupId,
    string? DeviceGroupName,
    string? Description,
    EnrollmentTokenState State,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? UsedAt,
    Guid? UsedByDeviceId,
    DateTimeOffset? RevokedAt,
    Guid CreatedBy,
    DateTimeOffset CreatedAt);

/// <summary>Returned once at creation: the plain token is never stored, only its SHA-256.</summary>
public sealed record EnrollmentTokenCreatedDto(Guid Id, string Token, DateTimeOffset ExpiresAt, EnrollmentTokenDto Details);

public sealed record EnrollmentTokenListQuery : PagingQuery
{
    public EnrollmentTokenState? State { get; init; }
}

public sealed class CreateEnrollmentTokenRequestValidator : AbstractValidator<CreateEnrollmentTokenRequest>
{
    public CreateEnrollmentTokenRequestValidator()
    {
        RuleFor(x => x.DeviceClassId).NotEmpty();
        RuleFor(x => x.Description).MaximumLength(256);
        RuleFor(x => x.TtlHours).InclusiveBetween(1, 24 * 30);
        RuleFor(x => x.DeviceCode).MaximumLength(64).Matches("^[A-Za-z0-9][A-Za-z0-9._-]*$").When(x => x.DeviceCode is not null);
    }
}

public sealed class RegisterDeviceRequestValidator : AbstractValidator<RegisterDeviceRequest>
{
    public RegisterDeviceRequestValidator()
    {
        RuleFor(x => x.EnrollmentToken).NotEmpty().MaximumLength(256);
        RuleFor(x => x.DeviceCode).NotEmpty().MaximumLength(64).Matches("^[A-Za-z0-9][A-Za-z0-9._-]*$").WithMessage("Device code may contain letters, digits, '.', '_' and '-'.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.DeviceClassCode).NotEmpty().MaximumLength(32);
        RuleFor(x => x.CsrPem).NotEmpty().MaximumLength(16 * 1024).Must(p => p.Contains("-----BEGIN CERTIFICATE REQUEST-----", StringComparison.Ordinal)).WithMessage("csrPem must be a PEM certificate request.");
        RuleFor(x => x.AgentVersion).NotEmpty().MaximumLength(32);
        RuleFor(x => x.OsVersion).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Hardware).NotNull();
        RuleFor(x => x.Hardware.Architecture).NotEmpty().MaximumLength(32).When(x => x.Hardware is not null);
        RuleFor(x => x.Hostname).MaximumLength(253);
    }
}

// ------------------------------------------------------------------------------------------------ devices

public sealed record DeviceListQuery : PagingQuery
{
    public Guid? GroupId { get; init; }
    public Guid? ClassId { get; init; }
    public string? Location { get; init; }
    public DeviceStatus? Status { get; init; }
    public DeviceHealth? Health { get; init; }
    public DeviceDataSource? DataSource { get; init; }
    public Guid? ModelVersionId { get; init; }
    public string? Project { get; init; }
}

public sealed record DeviceSummaryDto(
    Guid Id,
    string DeviceCode,
    string Name,
    Guid DeviceClassId,
    string DeviceClassCode,
    string? Location,
    DeviceStatus Status,
    DeviceHealth Health,
    DateTimeOffset? LastSeenAt,
    string? AgentVersion,
    Guid? CurrentModelVersionId,
    string? CurrentModelVersion,
    IReadOnlyList<DeviceGroupRefDto> Groups,
    DateTimeOffset RegisteredAt,
    string? CurrentModelName,
    string? IpAddress,
    DateTimeOffset? LastHeartbeatAt,
    DeviceDataSource DataSource,
    bool TestFaults,
    DeviceUsageDto? Usage,
    string? Hostname = null,
    string? Project = null,
    DateTimeOffset? DecommissionedAt = null);


/// <summary>Newest resource sample of a device, in percent. CollectedAt tells how old it is: an offline device keeps its last values.</summary>
public sealed record DeviceUsageDto(DateTimeOffset CollectedAt, double CpuPercent, double MemoryPercent, double DiskPercent);

public sealed record DeviceCertificateDto(
    Guid Id,
    string SerialNumber,
    string ThumbprintSha256,
    string Subject,
    DateTimeOffset NotBefore,
    DateTimeOffset NotAfter,
    CertificateStatus Status,
    DateTimeOffset IssuedAt,
    DateTimeOffset? RevokedAt,
    string? RevocationReason);

public sealed record DeviceResourceSnapshotDto(DateTimeOffset CollectedAt, float CpuPercent, int MemoryUsedMb, int MemoryTotalMb, int DiskUsedMb, int DiskTotalMb, float? TemperatureC, long UptimeSeconds, int BufferedItems);

public sealed record ActiveDeploymentDto(Guid CampaignId, string CampaignName, CampaignStatus CampaignStatus, Guid TargetId, TargetStatus TargetStatus, Guid ModelVersionId, DateTimeOffset UpdatedAt);

public sealed record DeviceDetailDto(
    Guid Id,
    string DeviceCode,
    string Name,
    Guid DeviceClassId,
    string DeviceClassCode,
    string DeviceClassName,
    string? Location,
    DeviceStatus Status,
    DeviceHealth Health,
    DateTimeOffset? LastSeenAt,
    string? AgentVersion,
    string? OsVersion,
    string? IpAddress,
    Guid? CurrentModelVersionId,
    string? CurrentModelName,
    string? CurrentModelVersion,
    IReadOnlyList<DeviceGroupRefDto> Groups,
    JsonElement HardwareInfo,
    AgentConfiguration Configuration,
    DeviceCertificateDto? Certificate,
    DeviceResourceSnapshotDto? LastTelemetry,
    ActiveDeploymentDto? ActiveDeployment,
    DateTimeOffset RegisteredAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? LastHeartbeatAt,
    DeviceDataSource DataSource,
    bool TestFaults,
    string? Hostname = null,
    string? Project = null,
    DateTimeOffset? DecommissionedAt = null);

public sealed record DeviceHealthDto(
    Guid DeviceId,
    DeviceStatus Status,
    DeviceHealth Health,
    bool Online,
    DateTimeOffset? LastSeenAt,
    int OfflineAfterSeconds,
    DeviceResourceSnapshotDto? Resources,
    ActiveDeploymentDto? ActiveDeployment,
    DeviceCertificateDto? Certificate,
    DateTimeOffset ServerTime);

public sealed record DeviceDeploymentDto(
    Guid CampaignId,
    string CampaignName,
    CampaignStatus CampaignStatus,
    Guid ModelVersionId,
    string ModelName,
    string Version,
    DeploymentWave Wave,
    TargetStatus Status,
    string? LastError,
    int? HealthCheckLatencyMs,
    DateTimeOffset? NotifiedAt,
    DateTimeOffset? InstalledAt,
    DateTimeOffset? HealthyAt,
    DateTimeOffset? FailedAt,
    DateTimeOffset? RolledBackAt,
    DateTimeOffset UpdatedAt);

/// <summary>Project: null keeps the current value, an empty text clears it (older clients send no project).</summary>
public sealed record UpdateDeviceRequest(string Name, string? Location, string? Project = null);

/// <summary>
/// Step 1 of onboarding: an administrator creates the device (status Registered) and receives a one-time key that only
/// this device code can use. The agent then registers with it (Provisioning) and goes Online with its first heartbeat.
/// </summary>
public sealed record CreateDeviceRequest(string DeviceCode, string Name, Guid DeviceClassId, Guid? DeviceGroupId, string? Location, string? Project, int TtlHours = 24);

/// <summary>Returned once: the plain registration key is never stored, only its SHA-256.</summary>
public sealed record DeviceRegistrationDto(DeviceDetailDto Device, EnrollmentTokenCreatedDto Enrollment);

public sealed class CreateDeviceRequestValidator : AbstractValidator<CreateDeviceRequest>
{
    public CreateDeviceRequestValidator()
    {
        RuleFor(x => x.DeviceCode).NotEmpty().MaximumLength(64).Matches("^[A-Za-z0-9][A-Za-z0-9._-]*$").WithMessage("Device code may contain letters, digits, '.', '_' and '-'.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.DeviceClassId).NotEmpty();
        RuleFor(x => x.Location).MaximumLength(256);
        RuleFor(x => x.Project).MaximumLength(128);
        RuleFor(x => x.TtlHours).InclusiveBetween(1, 24 * 30);
    }
}
public sealed record SetDeviceStatusRequest(bool Maintenance, string? Reason);
public sealed record RevokeCertificateRequest(string Reason);

/// <summary>Result of a configuration push: what was stored and the command id sent to the device.</summary>
public sealed record DeviceConfigurationResultDto(Guid DeviceId, AgentConfiguration Configuration, Guid CommandId, DateTimeOffset IssuedAt);

public sealed class UpdateDeviceRequestValidator : AbstractValidator<UpdateDeviceRequest>
{
    public UpdateDeviceRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Location).MaximumLength(256);
        RuleFor(x => x.Project).MaximumLength(128);
    }
}

public sealed class SetDeviceStatusRequestValidator : AbstractValidator<SetDeviceStatusRequest>
{
    public SetDeviceStatusRequestValidator() => RuleFor(x => x.Reason).MaximumLength(256);
}

public sealed class RevokeCertificateRequestValidator : AbstractValidator<RevokeCertificateRequest>
{
    public RevokeCertificateRequestValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(256);
}

public sealed class RenewCertificateRequestValidator : AbstractValidator<RenewCertificateRequest>
{
    public RenewCertificateRequestValidator() => RuleFor(x => x.CsrPem).NotEmpty().MaximumLength(16 * 1024).Must(p => p.Contains("-----BEGIN CERTIFICATE REQUEST-----", StringComparison.Ordinal)).WithMessage("csrPem must be a PEM certificate request.");
}

public sealed class AgentConfigurationValidator : AbstractValidator<AgentConfiguration>
{

    public AgentConfigurationValidator()
    {
        RuleFor(x => x.WindowSeconds).InclusiveBetween(1, 3600);
        RuleFor(x => x.UploadIntervalSeconds).InclusiveBetween(1, 3600);
        RuleFor(x => x.HeartbeatIntervalSeconds).InclusiveBetween(5, 3600);
        RuleFor(x => x.ResourceSampleIntervalSeconds).InclusiveBetween(5, 3600);
        RuleFor(x => x.BufferMaxMb).InclusiveBetween(1, 10 * 1024);
        RuleFor(x => x.AnomalyThreshold).GreaterThan(0).LessThanOrEqualTo(1_000_000);
        RuleFor(x => x.SensorSource).NotEmpty().Must(s => SensorSources.All.Contains(s, StringComparer.OrdinalIgnoreCase)).WithMessage("sensorSource must be 'system' (the real metrics of the device), 'mqtt' or 'simulated'.");
        RuleFor(x => x.SensorRateHz).InclusiveBetween(1, 10_000);
        When(x => x.Simulation is not null, () =>
        {
            RuleFor(x => x.Simulation!.InferenceErrorRate).InclusiveBetween(0, 1);
            RuleFor(x => x.Simulation!.FeatureDrift).InclusiveBetween(0, 100);
            RuleFor(x => x.Simulation!.AnomalyRate).InclusiveBetween(0, 1);
        });
    }
}
