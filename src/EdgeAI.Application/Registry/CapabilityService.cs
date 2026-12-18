using System.Globalization;
using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Shared.Agent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EdgeAI.Application.Registry;

/// <summary>Turns what an agent reports about its machine into capability values. Only what was reported is returned.</summary>
public static class AgentFacts
{
    public static Dictionary<string, string> FromHardware(HardwareInfo? hardware, string? osVersion)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal) { [CapabilityNames.LocalAiExecution] = "true" };
        if (hardware is not null)
        {
            if (!string.IsNullOrWhiteSpace(hardware.Architecture))
            {
                facts[CapabilityNames.Architecture] = Architecture(hardware.Architecture);
            }

            if (hardware.CpuCount > 0)
            {
                facts[CapabilityNames.CpuCount] = hardware.CpuCount.ToString(CultureInfo.InvariantCulture);
            }

            if (hardware.MemoryTotalMb > 0)
            {
                facts[CapabilityNames.MemoryMb] = hardware.MemoryTotalMb.ToString(CultureInfo.InvariantCulture);
            }

            if (hardware.DiskTotalMb > 0)
            {
                facts[CapabilityNames.StorageMb] = hardware.DiskTotalMb.ToString(CultureInfo.InvariantCulture);
            }
        }

        if (OperatingSystemOf(osVersion) is { } os)
        {
            facts[CapabilityNames.OperatingSystem] = os;
        }

        return facts;
    }

    public static Dictionary<string, string> FromRuntime(RuntimeInfo runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(runtime.Name))
        {
            return facts;
        }

        var name = runtime.Name.Trim().ToLowerInvariant();
        facts[CapabilityNames.Runtimes] = name;
        if (name == "onnxruntime" && !string.IsNullOrWhiteSpace(runtime.Version))
        {
            facts[CapabilityNames.OnnxRuntimeVersion] = runtime.Version.Trim();
        }

        if (runtime.ExecutionProviders is { Count: > 0 } providers)
        {
            facts[CapabilityNames.ExecutionProviders] = string.Join(",", providers.Select(p => p.Trim()).Where(p => p.Length > 0));
        }

        return facts;
    }

    /// <summary>One name for the same processor family, whoever wrote it: x86_64, amd64 and x64 are x64; aarch64 is arm64.</summary>
    public static string Architecture(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = name.Trim().ToLowerInvariant();
        return text switch
        {
            "x64" or "x86_64" or "x86-64" or "amd64" => "x64",
            "arm64" or "aarch64" => "arm64",
            "x86" or "i386" or "i686" => "x86",
            "arm" or "armv7l" or "armv7" or "armhf" => "arm",
            _ => text,
        };
    }

    /// <summary>"windows", "linux" or "macos" from the text the agent sends; null when it names none of them.</summary>
    public static string? OperatingSystemOf(string? osVersion)
    {
        if (string.IsNullOrWhiteSpace(osVersion))
        {
            return null;
        }

        return osVersion.Contains("windows", StringComparison.OrdinalIgnoreCase) ? "windows"
            : osVersion.Contains("darwin", StringComparison.OrdinalIgnoreCase) || osVersion.Contains("macos", StringComparison.OrdinalIgnoreCase) ? "macos"
            : osVersion.Contains("linux", StringComparison.OrdinalIgnoreCase) || osVersion.Contains("ubuntu", StringComparison.OrdinalIgnoreCase) || osVersion.Contains("debian", StringComparison.OrdinalIgnoreCase) ? "linux"
            : null;
    }
}

public interface ICapabilityService
{
    /// <summary>Stores values a device or its adapter reported, as discovered, with the time. A discovered value replaces an entered one.</summary>
    Task RecordDiscoveredAsync(Guid deviceId, IReadOnlyDictionary<string, string> facts, CancellationToken ct);

    /// <summary>Reads again what the platform already holds from an agent device: enrolment facts and its latest resource sample.</summary>
    Task<IReadOnlyList<string>> RefreshAgentFactsAsync(Guid deviceId, CancellationToken ct);
}

public sealed class CapabilityService(IEdgeAiDbContext db, TimeProvider clock, ILogger<CapabilityService> logger) : ICapabilityService
{
    public async Task RecordDiscoveredAsync(Guid deviceId, IReadOnlyDictionary<string, string> facts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Count == 0)
        {
            return;
        }

        var names = facts.Keys.ToList();
        var existing = await db.DeviceCapabilities.IgnoreQueryFilters().Where(c => c.DeviceId == deviceId && names.Contains(c.Name)).ToListAsync(ct);
        var now = clock.GetUtcNow();
        var changed = false;
        foreach (var (name, raw) in facts)
        {
            var value = raw.Length > 1024 ? raw[..1024] : raw;
            var row = existing.FirstOrDefault(c => c.Name == name);
            if (row is null)
            {
                db.DeviceCapabilities.Add(new DeviceCapability { DeviceId = deviceId, Name = name, Value = value, Source = CapabilitySource.Discovered, RecordedAt = now });
                changed = true;
            }
            else if (row.Value != value || row.Source != CapabilitySource.Discovered)
            {
                row.Value = value;
                row.Source = CapabilitySource.Discovered;
                row.RecordedAt = now;
                row.RecordedBy = null;
                changed = true;
            }
        }

        if (!changed)
        {
            return;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Two reports of the same device at the same moment: the other one has stored the value.
            logger.LogDebug("Capabilities of device {DeviceId} were stored by a parallel report: {Error}", deviceId, ex.InnerException?.Message ?? ex.Message);
        }
    }

    public async Task<IReadOnlyList<string>> RefreshAgentFactsAsync(Guid deviceId, CancellationToken ct)
    {
        var device = await db.Devices.AsNoTracking().Where(d => d.Id == deviceId).Select(d => new { d.HardwareInfo, d.OsVersion, d.AgentVersion }).SingleAsync(ct);
        var notes = new List<string>();
        HardwareInfo? hardware = null;
        try
        {
            using var document = JsonDocument.Parse(device.HardwareInfo);
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.EnumerateObject().Any())
            {
                hardware = document.RootElement.Deserialize<HardwareInfo>(JsonDefaults.Options);
            }
        }
        catch (JsonException)
        {
            // Reported below as "no hardware facts".
        }

        if (hardware is null)
        {
            notes.Add("The device reported no hardware facts when it enrolled.");
        }

        var facts = AgentFacts.FromHardware(hardware, device.OsVersion);
        if (!facts.ContainsKey(CapabilityNames.OperatingSystem))
        {
            notes.Add("The operating system could not be read from what the agent reported.");
        }

        var latest = await db.DeviceLatestTelemetry.AsNoTracking().Where(t => t.DeviceId == deviceId).SingleOrDefaultAsync(ct);
        if (latest is not null && latest.DiskTotalMb > 0)
        {
            facts[CapabilityNames.StorageFreeMb] = Math.Max(0, latest.DiskTotalMb - latest.DiskUsedMb).ToString(CultureInfo.InvariantCulture);
            facts[CapabilityNames.StorageMb] = latest.DiskTotalMb.ToString(CultureInfo.InvariantCulture);
            if (latest.MemoryTotalMb > 0)
            {
                facts[CapabilityNames.MemoryMb] = latest.MemoryTotalMb.ToString(CultureInfo.InvariantCulture);
            }
        }
        else
        {
            notes.Add("The device has sent no resource sample yet, so its free storage is not known.");
        }

        await RecordDiscoveredAsync(deviceId, facts, ct);
        if (!await db.DeviceCapabilities.AnyAsync(c => c.DeviceId == deviceId && c.Name == CapabilityNames.OnnxRuntimeVersion, ct))
        {
            notes.Add($"The agent ({device.AgentVersion ?? "version not reported"}) has not reported its model runtime. Agents report it with the heartbeat from this release on.");
        }

        return notes;
    }
}
