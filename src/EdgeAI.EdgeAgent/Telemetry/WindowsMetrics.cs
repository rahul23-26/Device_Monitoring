using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace EdgeAI.EdgeAgent.Telemetry;

/// <summary>System-wide CPU and memory of a Windows machine (kernel32), used when /proc is not available.</summary>
internal static partial class WindowsMetrics
{
    /// <summary>Idle, kernel (including idle) and user time in 100 ns units since boot.</summary>
    [SupportedOSPlatform("windows")]
    public static bool TryReadSystemTimes(out long idle, out long kernel, out long user)
    {
        idle = kernel = user = 0;
        try
        {
            return GetSystemTimes(out idle, out kernel, out user);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Total and available physical memory in bytes.</summary>
    [SupportedOSPlatform("windows")]
    public static bool TryReadMemory(out ulong totalBytes, out ulong availableBytes)
    {
        totalBytes = availableBytes = 0;
        try
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
            {
                return false;
            }

            totalBytes = status.TotalPhys;
            availableBytes = status.AvailPhys;
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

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
