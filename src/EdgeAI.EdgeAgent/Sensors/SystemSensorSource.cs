using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using EdgeAI.EdgeAgent.Telemetry;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;

namespace EdgeAI.EdgeAgent.Sensors;

/// <summary>
/// Real sensor source: the health signals of the machine the agent runs on (CPU, memory, disk, network, processes and the
/// agent process itself), read from /proc on Linux and from kernel32 on Windows. Twelve features at 1-5 samples per second,
/// so a laptop, a workstation or a gateway becomes a real device whose "normal" can be learned (edgeai-modelforge train)
/// and whose anomalies (a load spike, a memory leak, a network burst) an auto-encoder scores like any sensor stream.
/// </summary>
public sealed partial class SystemSensorSource(int rateHz, string dataDirectory, ILogger logger) : ISensorSource
{
    public static readonly string[] FeatureNames =
    [
        "cpu_pct", "cpu_kernel_pct", "mem_used_pct", "mem_available_mb", "disk_used_pct", "net_rx_kbps",
        "net_tx_kbps", "net_rx_pps", "net_tx_pps", "process_count", "agent_cpu_pct", "agent_working_set_mb",
    ];

    private readonly int _rateHz = Math.Clamp(rateHz, 1, 5);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private (long Idle, long Kernel, long Total)? _lastCpu;
    private (long Rx, long Tx, long RxP, long TxP, double At)? _lastNet;
    private (TimeSpan Cpu, double At)? _lastAgent;
    private (int Count, double At)? _processes;
    private bool _warned;

    public string Name => "system";

    public async IAsyncEnumerable<SensorSample> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var period = TimeSpan.FromMilliseconds(1000.0 / _rateHz);
        logger.LogInformation("Reading real system metrics ({Features} features at {Rate} Hz)", FeatureNames.Length, _rateHz);
        Next(); // prime the counters so the first emitted sample carries rates, not zeros
        await Task.Delay(period, ct);
        while (!ct.IsCancellationRequested)
        {
            yield return Next();
            await Task.Delay(period, ct);
        }
    }

    public SensorSample Next()
    {
        var now = _clock.Elapsed.TotalSeconds;
        var (cpu, kernel) = ReadCpu();
        var (memUsedPct, memAvailableMb) = ReadMemory();
        var (rxKbps, txKbps, rxPps, txPps) = ReadNetwork(now);
        var (agentCpu, agentMb) = ReadAgent(now);
        var features = new Dictionary<string, double>(FeatureNames.Length, StringComparer.Ordinal)
        {
            ["cpu_pct"] = cpu,
            ["cpu_kernel_pct"] = kernel,
            ["mem_used_pct"] = memUsedPct,
            ["mem_available_mb"] = memAvailableMb,
            ["disk_used_pct"] = ReadDiskUsedPct(),
            ["net_rx_kbps"] = rxKbps,
            ["net_tx_kbps"] = txKbps,
            ["net_rx_pps"] = rxPps,
            ["net_tx_pps"] = txPps,
            ["process_count"] = ReadProcessCount(now),
            ["agent_cpu_pct"] = agentCpu,
            ["agent_working_set_mb"] = agentMb,
        };
        return new SensorSample(DateTimeOffset.UtcNow, features);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private (double Total, double Kernel) ReadCpu()
    {
        (long Idle, long Kernel, long Total)? current = null;
        try
        {
            if (File.Exists("/proc/stat"))
            {
                var line = File.ReadLines("/proc/stat").FirstOrDefault(l => l.StartsWith("cpu ", StringComparison.Ordinal));
                if (line is not null)
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(p => long.Parse(p, CultureInfo.InvariantCulture)).ToArray();
                    current = (parts[3] + (parts.Length > 4 ? parts[4] : 0), parts[2], parts.Sum());
                }
            }
            else if (OperatingSystem.IsWindows() && GetSystemTimes(out var idle, out var kernelTime, out var user))
            {
                // kernel time includes idle time
                current = (idle, kernelTime - idle, kernelTime + user);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            Warn(ex);
        }

        if (current is null)
        {
            return (0, 0);
        }

        var previous = _lastCpu;
        _lastCpu = current;
        if (previous is { } p && current.Value.Total > p.Total)
        {
            var span = (double)(current.Value.Total - p.Total);
            return (Pct(100.0 * (1.0 - ((current.Value.Idle - p.Idle) / span))), Pct(100.0 * (current.Value.Kernel - p.Kernel) / span));
        }

        return (0, 0);
    }

    private (double UsedPct, double AvailableMb) ReadMemory()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                if (GlobalMemoryStatusEx(ref status) && status.TotalPhys > 0)
                {
                    return (Pct(100.0 * (status.TotalPhys - status.AvailPhys) / status.TotalPhys), Math.Round(status.AvailPhys / 1048576.0, 1));
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Warn(ex);
        }

        var (total, used) = ResourceSampler.ReadMemoryMb();
        return total <= 0 ? (0, 0) : (Pct(100.0 * used / total), total - used);
    }

    private double ReadDiskUsedPct()
    {
        var (total, used) = ResourceSampler.ReadDiskMb(dataDirectory);
        return total <= 0 ? 0 : Pct(100.0 * used / total);
    }

    private (double RxKbps, double TxKbps, double RxPps, double TxPps) ReadNetwork(double now)
    {
        long rx = 0, tx = 0, rxp = 0, txp = 0;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                var s = nic.GetIPStatistics();
                rx += s.BytesReceived;
                tx += s.BytesSent;
                rxp += s.UnicastPacketsReceived;
                txp += s.UnicastPacketsSent;
            }
        }
        catch (NetworkInformationException ex)
        {
            Warn(ex);
        }
        catch (PlatformNotSupportedException ex)
        {
            Warn(ex);
        }

        var previous = _lastNet;
        _lastNet = (rx, tx, rxp, txp, now);
        if (previous is { } p && now > p.At)
        {
            var dt = now - p.At;
            return (Math.Round(Math.Max(0, rx - p.Rx) / dt / 1024.0 * 8, 2), Math.Round(Math.Max(0, tx - p.Tx) / dt / 1024.0 * 8, 2),
                Math.Round(Math.Max(0, rxp - p.RxP) / dt, 2), Math.Round(Math.Max(0, txp - p.TxP) / dt, 2));
        }

        return (0, 0, 0, 0);
    }

    private (double CpuPct, double WorkingSetMb) ReadAgent(double now)
    {
        using var me = Process.GetCurrentProcess();
        var cpu = me.TotalProcessorTime;
        var mb = Math.Round(me.WorkingSet64 / 1048576.0, 1);
        var previous = _lastAgent;
        _lastAgent = (cpu, now);
        if (previous is { } p && now > p.At)
        {
            return (Pct(100.0 * (cpu - p.Cpu).TotalSeconds / (now - p.At) / Environment.ProcessorCount), mb);
        }

        return (0, mb);
    }

    private double ReadProcessCount(double now)
    {
        if (_processes is { } cached && now - cached.At < 1.0)
        {
            return cached.Count;
        }

        var count = 0;
        try
        {
            var all = Process.GetProcesses();
            count = all.Length;
            foreach (var p in all)
            {
                p.Dispose();
            }
        }
        catch (InvalidOperationException ex)
        {
            Warn(ex);
        }

        _processes = (count, now);
        return count;
    }

    private void Warn(Exception ex)
    {
        if (!_warned)
        {
            _warned = true;
            logger.LogWarning(ex, "A system metric cannot be read on this machine; it is reported as 0");
        }
    }

    private static double Pct(double value) => Math.Round(Math.Clamp(double.IsFinite(value) ? value : 0, 0, 100), 2);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);
}
