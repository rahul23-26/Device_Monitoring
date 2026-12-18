using System.Diagnostics;
using System.Globalization;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Telemetry;

/// <summary>Reads CPU, memory, disk, uptime, network and temperature from /proc and /sys on Linux; falls back to process-level data elsewhere (dev runs).</summary>
public sealed class ResourceSampler(IOptions<AgentOptions> options, AgentState state, SqliteBuffer buffer)
{
    private (long Idle, long Total)? _lastCpu;
    private readonly Stopwatch _processCpuClock = Stopwatch.StartNew();
    private TimeSpan _lastProcessCpu = Process.GetCurrentProcess().TotalProcessorTime;

    public DeviceSample Sample()
    {
        var (memTotal, memUsed) = ReadMemoryMb();
        var (diskTotal, diskUsed) = ReadDiskMb(options.Value.DataDirectory);
        var (rx, tx) = ReadNetworkBytes();
        return new DeviceSample(
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow,
            ReadCpuPercent(),
            memUsed,
            memTotal,
            diskUsed,
            diskTotal,
            ReadTemperatureC(),
            ReadUptimeSeconds(),
            rx,
            tx,
            buffer.Count(),
            AgentState.AgentVersion,
            state.CurrentVersionId);
    }

    public float ReadCpuPercent()
    {
        if (File.Exists("/proc/stat"))
        {
            var line = File.ReadLines("/proc/stat").FirstOrDefault(l => l.StartsWith("cpu ", StringComparison.Ordinal));
            if (line is not null)
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(p => long.Parse(p, CultureInfo.InvariantCulture)).ToArray();
                var idle = parts[3] + (parts.Length > 4 ? parts[4] : 0);
                var total = parts.Sum();
                var previous = _lastCpu;
                _lastCpu = (idle, total);
                if (previous is { } p && total > p.Total)
                {
                    return (float)Math.Round(100.0 * (1.0 - ((double)(idle - p.Idle) / (total - p.Total))), 1);
                }

                return 0f;
            }
        }

        if (OperatingSystem.IsWindows() && WindowsMetrics.TryReadSystemTimes(out var idleTime, out var kernelTime, out var userTime))
        {
            var totalTime = kernelTime + userTime;
            var previous = _lastCpu;
            _lastCpu = (idleTime, totalTime);
            return previous is { } p && totalTime > p.Total ? (float)Math.Round(100.0 * (1.0 - ((double)(idleTime - p.Idle) / (totalTime - p.Total))), 1) : 0f;
        }

        // Fallback: this process's CPU share.
        var now = Process.GetCurrentProcess().TotalProcessorTime;
        var elapsed = _processCpuClock.Elapsed;
        _processCpuClock.Restart();
        var used = now - _lastProcessCpu;
        _lastProcessCpu = now;
        return elapsed.TotalMilliseconds <= 0 ? 0f : (float)Math.Round(Math.Min(100.0, 100.0 * used.TotalMilliseconds / elapsed.TotalMilliseconds / Environment.ProcessorCount), 1);
    }

    public static (int TotalMb, int UsedMb) ReadMemoryMb()
    {
        if (File.Exists("/proc/meminfo"))
        {
            long total = 0, available = 0;
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                {
                    total = ParseKb(line);
                }
                else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                {
                    available = ParseKb(line);
                }
            }

            return ((int)(total / 1024), (int)((total - available) / 1024));
        }

        if (OperatingSystem.IsWindows() && WindowsMetrics.TryReadMemory(out var totalBytes, out var availableBytes))
        {
            return ((int)(totalBytes / 1024 / 1024), (int)((totalBytes - availableBytes) / 1024 / 1024));
        }

        var info = GC.GetGCMemoryInfo();
        return ((int)(info.TotalAvailableMemoryBytes / 1024 / 1024), (int)(Environment.WorkingSet / 1024 / 1024));
    }

    public static (int TotalMb, int UsedMb) ReadDiskMb(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            var drive = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && root is not null && root.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase))
                        ?? DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady);
            if (drive is null)
            {
                return (0, 0);
            }

            return ((int)(drive.TotalSize / 1024 / 1024), (int)((drive.TotalSize - drive.AvailableFreeSpace) / 1024 / 1024));
        }
        catch (IOException)
        {
            return (0, 0);
        }
        catch (UnauthorizedAccessException)
        {
            return (0, 0);
        }
    }

    public static long ReadUptimeSeconds()
    {
        if (File.Exists("/proc/uptime"))
        {
            var first = File.ReadAllText("/proc/uptime").Split(' ')[0];
            return (long)double.Parse(first, CultureInfo.InvariantCulture);
        }

        return Environment.TickCount64 / 1000;
    }

    public static (long Rx, long Tx) ReadNetworkBytes()
    {
        if (!File.Exists("/proc/net/dev"))
        {
            return ReadInterfaceBytes();
        }

        long rx = 0, tx = 0;
        foreach (var line in File.ReadLines("/proc/net/dev").Skip(2))
        {
            var idx = line.IndexOf(':', StringComparison.Ordinal);
            if (idx < 0 || line[..idx].Trim() == "lo")
            {
                continue;
            }

            var cols = line[(idx + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length >= 9)
            {
                rx += long.Parse(cols[0], CultureInfo.InvariantCulture);
                tx += long.Parse(cols[8], CultureInfo.InvariantCulture);
            }
        }

        return (rx, tx);
    }

    /// <summary>Windows and other systems without /proc: bytes since start of every interface that is up, loopback excluded.</summary>
    private static (long Rx, long Tx) ReadInterfaceBytes()
    {
        long rx = 0, tx = 0;
        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback || nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up)
                {
                    continue;
                }

                var stats = nic.GetIPStatistics();
                rx += stats.BytesReceived;
                tx += stats.BytesSent;
            }
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        {
            return (0, 0);
        }

        return (rx, tx);
    }

    public static float? ReadTemperatureC()
    {
        const string zone = "/sys/class/thermal/thermal_zone0/temp";
        if (!File.Exists(zone))
        {
            return null;
        }

        try
        {
            return float.Parse(File.ReadAllText(zone).Trim(), CultureInfo.InvariantCulture) / 1000f;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static long ParseKb(string line) => long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], CultureInfo.InvariantCulture);
}
