using System.Text.Json;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Agent;

namespace EdgeAI.Application.Devices;

/// <summary>Entity to DTO mapping shared by the device, group, agent and enrolment services.</summary>
internal static class DeviceMapping
{
    public static AgentConfiguration ParseConfiguration(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "{}")
        {
            return AgentConfiguration.Default;
        }

        try
        {
            return JsonSerializer.Deserialize<AgentConfiguration>(json, JsonDefaults.Options) ?? AgentConfiguration.Default;
        }
        catch (JsonException)
        {
            return AgentConfiguration.Default;
        }
    }

    public static string SerializeConfiguration(AgentConfiguration configuration) => JsonDefaults.Serialize(configuration);

    public static JsonElement ParseJsonObject(string? json)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            using var doc = JsonDocument.Parse("{}");
            return doc.RootElement.Clone();
        }
    }

    public static DeviceCertificateDto ToDto(DeviceCertificate c) =>
        new(c.Id, c.SerialNumber, c.ThumbprintSha256, c.Subject, c.NotBefore, c.NotAfter, c.Status, c.IssuedAt, c.RevokedAt, c.RevocationReason);

    /// <summary>The certificate the device is expected to present: the active one expiring last.</summary>
    public static DeviceCertificate? ActiveCertificate(IEnumerable<DeviceCertificate> certificates, DateTimeOffset now) =>
        certificates.Where(c => c.Status == CertificateStatus.Active && c.NotAfter > now).OrderByDescending(c => c.NotAfter).FirstOrDefault();

    /// <summary>Anything the platform does not know, also from older agents, is Unknown: never presented as real data.</summary>
    public static DeviceDataSource ParseDataSource(string? source) => source?.ToLowerInvariant() switch
    {
        SensorSources.System => DeviceDataSource.System,
        SensorSources.Mqtt => DeviceDataSource.Mqtt,
        SensorSources.Simulated => DeviceDataSource.Simulated,
        _ => DeviceDataSource.Unknown,
    };

    public static DeviceSummaryDto ToSummary(Device d, DeviceLatestTelemetry? latest) =>
        new(d.Id, d.DeviceCode, d.Name, d.DeviceClassId, d.DeviceClass.Code, d.Location, d.Status, d.Health, d.LastSeenAt, d.AgentVersion,
            d.CurrentModelVersionId, d.CurrentModelVersion?.Version,
            d.GroupMappings.Select(m => new DeviceGroupRefDto(m.GroupId, m.Group.Name)).OrderBy(g => g.Name).ToList(), d.RegisteredAt,
            d.CurrentModelVersion?.Model.Name, d.IpAddress, d.LastHeartbeatAt, d.DataSource, d.TestFaults,
            latest is null ? null : new DeviceUsageDto(latest.CollectedAt, Math.Round(latest.CpuPercent, 1), Percent(latest.MemoryUsedMb, latest.MemoryTotalMb), Percent(latest.DiskUsedMb, latest.DiskTotalMb)),
            d.Hostname, d.Project, d.DecommissionedAt);

    private static double Percent(int used, int total) => total <= 0 ? 0 : Math.Round(100d * used / total, 1);

    public static DeviceResourceSnapshotDto ToDto(DeviceTelemetry t) =>
        new(t.CollectedAt, t.CpuPercent, t.MemoryUsedMb, t.MemoryTotalMb, t.DiskUsedMb, t.DiskTotalMb, t.TemperatureC, t.UptimeSeconds, t.BufferedItems);

    public static ActiveDeploymentDto ToActiveDeployment(DeploymentTarget t) =>
        new(t.CampaignId, t.Campaign.Name, t.Campaign.Status, t.Id, t.Status, t.Campaign.ModelVersionId, t.UpdatedAt);

    /// <summary>Campaign statuses during which a target may still be commanded.</summary>
    public static readonly IReadOnlyList<CampaignStatus> ActiveCampaignStatuses =
        [CampaignStatus.Scheduled, CampaignStatus.InProgress, CampaignStatus.Canary, CampaignStatus.RollingBack, CampaignStatus.Paused];

    public static readonly IReadOnlyList<TargetStatus> OpenTargetStatuses =
        [TargetStatus.Pending, TargetStatus.Notified, TargetStatus.Downloading, TargetStatus.Verifying, TargetStatus.Installing, TargetStatus.Installed];

    /// <summary>Targets that were sent the deploy command and have not settled: the device should be installing the campaign's version.</summary>
    public static readonly IReadOnlyList<TargetStatus> CommandedTargetStatuses =
        [TargetStatus.Notified, TargetStatus.Downloading, TargetStatus.Verifying, TargetStatus.Installing, TargetStatus.Installed];
}
