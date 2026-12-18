using EdgeAI.Application.Abstractions;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.SystemConfig;

/// <summary>What the figures on the screens are made of right now.</summary>
public enum EnvironmentMode
{
    /// <summary>The database does not answer, or no online device has said where its data comes from.</summary>
    Unknown,
    /// <summary>No device is online.</summary>
    NoDevices,
    /// <summary>Every online device reads a real source.</summary>
    Real,
    /// <summary>Every online device generates its data.</summary>
    Simulation,
    Mixed,
}

public sealed record DatabaseStateDto(bool Connected, string? Server, string? Name, double? LatencyMs);

/// <summary>Enabled false: no broker is configured, devices use HTTPS only.</summary>
public sealed record BrokerStateDto(bool Enabled, bool Connected, DateTimeOffset? Since);

public sealed record DeviceConnectionsDto(int Total, int Online, int RealOnline, int SimulatedOnline, int UnknownOnline, DateTimeOffset? LastHeartbeatAt);

/// <param name="SimulationAllowed">Null while the database is not reachable: the setting cannot be read then, and "not allowed" would be a guess.</param>
public sealed record EnvironmentDto(EnvironmentMode Mode, bool? SimulationAllowed, DatabaseStateDto Database, BrokerStateDto Broker, DeviceConnectionsDto? Devices, DateTimeOffset ServerTime);

/// <summary>Opens a connection now, without the retries of normal queries, so that an outage is reported within seconds.</summary>
public interface IDatabaseProbe
{
    Task<DatabaseStateDto> ProbeAsync(CancellationToken ct);
}

/// <summary>State of the platform's own broker session.</summary>
public interface IBrokerStatus
{
    BrokerStateDto Current { get; }
}

public interface IEnvironmentService
{
    Task<EnvironmentDto> GetAsync(CancellationToken ct);
}

/// <summary>Measured, not configured: each part is asked when the question comes in.</summary>
public sealed class EnvironmentService(IEdgeAiDbContext db, IDatabaseProbe database, IBrokerStatus broker, ISystemConfigReader config, TimeProvider clock) : IEnvironmentService
{
    public async Task<EnvironmentDto> GetAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var state = await database.ProbeAsync(ct);
        if (!state.Connected)
        {
            return new EnvironmentDto(EnvironmentMode.Unknown, null, state, broker.Current, null, now);
        }

        var seenSince = now.AddSeconds(-await config.GetIntAsync(SystemConfigKeys.PresenceOfflineAfterSeconds, 90, ct));
        var groups = await db.Devices.GroupBy(d => new { Online = d.Status != DeviceStatus.Offline && d.LastSeenAt > seenSince, d.DataSource, d.TestFaults })
            .Select(g => new { g.Key.Online, g.Key.DataSource, g.Key.TestFaults, Count = g.Count() }).ToListAsync(ct);
        var lastHeartbeat = await db.Devices.MaxAsync(d => d.LastHeartbeatAt, ct);

        var online = groups.Where(g => g.Online).ToList();
        var simulated = online.Where(g => g.TestFaults || g.DataSource == DeviceDataSource.Simulated).Sum(g => g.Count);
        var unknown = online.Where(g => !g.TestFaults && g.DataSource == DeviceDataSource.Unknown).Sum(g => g.Count);
        var total = online.Sum(g => g.Count);
        var devices = new DeviceConnectionsDto(groups.Sum(g => g.Count), total, total - simulated - unknown, simulated, unknown, lastHeartbeat);
        return new EnvironmentDto(Mode(devices), await config.GetBoolAsync(SystemConfigKeys.SimulationAllowed, true, ct), state, broker.Current, devices, now);
    }

    internal static EnvironmentMode Mode(DeviceConnectionsDto d) => d switch
    {
        { Online: 0 } => EnvironmentMode.NoDevices,
        _ when d.RealOnline == d.Online => EnvironmentMode.Real,
        _ when d.SimulatedOnline == d.Online => EnvironmentMode.Simulation,
        _ when d.UnknownOnline == d.Online => EnvironmentMode.Unknown,
        _ => EnvironmentMode.Mixed,
    };
}
