using System.Runtime.InteropServices;

namespace VitalsCPU.Metrics;

/// <summary>Raw kernel counters, in 100 ns units, summed across all logical processors.</summary>
public readonly record struct SystemTimes(ulong Idle100ns, ulong Kernel100ns, ulong User100ns);

public static class CpuMath
{
    /// <summary>
    /// Busy share of the machine between two readings, or null when there is nothing to
    /// measure: no previous sample, no elapsed time, or counters that moved backwards.
    /// </summary>
    public static double? Percent(SystemTimes? previous, SystemTimes current)
    {
        if (previous is null)
        {
            return null;
        }

        var prev = previous.Value;

        if (current.Idle100ns < prev.Idle100ns
            || current.Kernel100ns < prev.Kernel100ns
            || current.User100ns < prev.User100ns)
        {
            return null;
        }

        var idle = current.Idle100ns - prev.Idle100ns;

        // GetSystemTimes reports kernel time *including* idle, so kernel + user is the whole
        // budget across every core for the elapsed period, and idle comes out of it. Treating
        // kernel as busy time — the obvious reading — reports an idle machine as fully loaded.
        var total = current.Kernel100ns - prev.Kernel100ns
                    + (current.User100ns - prev.User100ns);

        if (total == 0)
        {
            return null;
        }

        return Math.Clamp((total - idle) / (double)total * 100.0, 0.0, 100.0);
    }
}

public sealed class SystemSampler
{
    private const double BytesPerGb = 1024.0 * 1024.0 * 1024.0;

    private SystemTimes? _previous;

    /// <summary>Throws if the syscall fails; the caller's timer tick owns that failure.</summary>
    public SystemTimes ReadTimes()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
        {
            throw new InvalidOperationException(
                $"GetSystemTimes failed (error {Marshal.GetLastWin32Error()})");
        }

        return new SystemTimes((ulong)idle, (ulong)kernel, (ulong)user);
    }

    public (double UsedGb, double TotalGb, double Percent) ReadMemory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };

        if (!GlobalMemoryStatusEx(ref status))
        {
            throw new InvalidOperationException(
                $"GlobalMemoryStatusEx failed (error {Marshal.GetLastWin32Error()})");
        }

        var total = status.TotalPhys / BytesPerGb;
        var used = (status.TotalPhys - status.AvailPhys) / BytesPerGb;

        return (used, total, total > 0 ? used / total * 100.0 : 0.0);
    }

    /// <summary>Null on the first call, which has no previous reading to subtract.</summary>
    public double? SampleCpuPercent()
    {
        var current = ReadTimes();
        var percent = CpuMath.Percent(_previous, current);
        _previous = current;
        return percent;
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

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
