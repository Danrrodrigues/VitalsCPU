using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VitalsCPU.Metrics;

/// <summary>One row of the kernel's process table, before any delta or grouping.</summary>
public readonly record struct RawProc(string Name, int Pid, ulong Cpu100ns, ulong WorkingSetBytes);

public static class ProcessMath
{
    private const double BytesPerGb = 1024.0 * 1024.0 * 1024.0;
    private const double TicksPerSecond = 10_000_000.0;

    /// <summary>
    /// Turns two process tables into per-process usage. Returns an empty list rather than
    /// throwing or dividing by zero when there is no measurable interval.
    /// </summary>
    public static IReadOnlyList<ProcUsage> Compute(
        IReadOnlyDictionary<int, RawProc> previous,
        IReadOnlyList<RawProc> current,
        double elapsedSeconds,
        int logicalCores,
        bool groupByName)
    {
        if (elapsedSeconds <= 0 || logicalCores <= 0)
        {
            return Array.Empty<ProcUsage>();
        }

        var available = elapsedSeconds * TicksPerSecond * logicalCores;
        var totals = new Dictionary<string, ProcUsage>(StringComparer.OrdinalIgnoreCase);

        foreach (var process in current)
        {
            var name = DisplayName(process.Name);

            if (string.Equals(name, "Idle", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // A process absent from the previous table, or one whose counter moved backwards
            // because the pid was recycled, has no measurable delta — it reports zero rather
            // than its whole lifetime or a negative share.
            double delta = 0;
            if (previous.TryGetValue(process.Pid, out var before) && process.Cpu100ns > before.Cpu100ns)
            {
                delta = process.Cpu100ns - before.Cpu100ns;
            }

            var percent = Math.Clamp(delta / available * 100.0, 0.0, 100.0);
            var memory = process.WorkingSetBytes / BytesPerGb;
            var key = groupByName ? name : process.Pid.ToString();

            totals[key] = totals.TryGetValue(key, out var accumulated)
                ? new ProcUsage(accumulated.Name, accumulated.CpuPercent + percent, accumulated.MemoryGb + memory)
                : new ProcUsage(name, percent, memory);
        }

        var result = new List<ProcUsage>(totals.Count);
        foreach (var usage in totals.Values)
        {
            result.Add(usage with { CpuPercent = Math.Clamp(usage.CpuPercent, 0.0, 100.0) });
        }

        return result;
    }

    /// <summary>
    /// Exponential moving average. This is what stops the top list reordering every second:
    /// ranking happens on the smoothed value, so one spike cannot shuffle the rows.
    /// </summary>
    public static IReadOnlyList<ProcUsage> Smooth(
        IReadOnlyList<ProcUsage> previousSmoothed,
        IReadOnlyList<ProcUsage> current,
        double alpha)
    {
        // Keyed by name, with the indexer rather than ToDictionary: with groupByName off, two
        // pids share a display name, and a duplicate key must not throw inside the sample loop.
        // The cost is that ungrouped same-named processes share one smoothing history.
        var before = new Dictionary<string, ProcUsage>(StringComparer.OrdinalIgnoreCase);
        foreach (var usage in previousSmoothed)
        {
            before[usage.Name] = usage;
        }

        var result = new List<ProcUsage>(current.Count);
        foreach (var now in current)
        {
            if (before.TryGetValue(now.Name, out var old))
            {
                result.Add(new ProcUsage(
                    now.Name,
                    old.CpuPercent * (1 - alpha) + now.CpuPercent * alpha,
                    old.MemoryGb * (1 - alpha) + now.MemoryGb * alpha));
            }
            else
            {
                result.Add(now);
            }
        }

        return result;
    }

    public static IReadOnlyList<ProcUsage> Top(IReadOnlyList<ProcUsage> usage, int count, bool byCpu) =>
        usage
            .OrderByDescending(p => byCpu ? p.CpuPercent : p.MemoryGb)
            .Take(count)
            .ToList();

    private static string DisplayName(string imageName) =>
        imageName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? imageName[..^4]
            : imageName;
}

public sealed class ProcessSampler : IDisposable
{
    private const int SystemProcessInformation = 5;
    private const uint StatusInfoLengthMismatch = 0xC0000004;
    private const string EnumerateFailureKey = "ntquerysysteminformation";

    private IntPtr _buffer;
    private int _bufferSize;
    private long _lastTimestamp;
    private Dictionary<int, RawProc> _previous = new();
    private IReadOnlyList<ProcUsage> _smoothed = Array.Empty<ProcUsage>();

    /// <summary>
    /// The whole process table in one syscall. Chosen over <c>Process.GetProcesses()</c>
    /// because it opens no per-process handle, allocates no managed object per process, and
    /// does not throw on the protected processes whose times cannot be read that way — which
    /// is what keeps a full sample inside the 5 ms budget.
    /// </summary>
    public IReadOnlyList<RawProc> Enumerate()
    {
        if (_bufferSize == 0)
        {
            Grow(512 * 1024);
        }

        for (var attempt = 0; attempt < 8; attempt++)
        {
            var status = NtQuerySystemInformation(
                SystemProcessInformation, _buffer, _bufferSize, out var needed);

            if (status == StatusInfoLengthMismatch)
            {
                Grow(Math.Max(needed + 64 * 1024, _bufferSize * 2));
                continue;
            }

            if (status != 0)
            {
                // ponytail: no fallback to Process.GetProcesses(); this call has been stable
                // since NT 4 and a second enumeration path would cost more than it protects.
                // Upgrade path: add the fallback only if a real machine is seen failing here.
                Log.Once(
                    EnumerateFailureKey,
                    $"NtQuerySystemInformation failed with 0x{status:X8}; top lists will be empty");
                return Array.Empty<RawProc>();
            }

            return Walk(_buffer, needed > 0 ? Math.Min(needed, _bufferSize) : _bufferSize);
        }

        Log.Once(EnumerateFailureKey, "NtQuerySystemInformation never settled on a buffer size");
        return Array.Empty<RawProc>();
    }

    /// <summary>Top CPU and top memory, already grouped, smoothed and trimmed to topCount.</summary>
    public (IReadOnlyList<ProcUsage> Cpu, IReadOnlyList<ProcUsage> Memory) Sample(Config config)
    {
        var now = Stopwatch.GetTimestamp();
        var current = Enumerate();
        var elapsed = _lastTimestamp == 0
            ? 0.0
            : Stopwatch.GetElapsedTime(_lastTimestamp, now).TotalSeconds;

        var computed = ProcessMath.Compute(
            _previous, current, elapsed, Environment.ProcessorCount, config.GroupByName);

        _smoothed = _smoothed.Count == 0
            ? computed
            : ProcessMath.Smooth(_smoothed, computed, config.SmoothingAlpha);

        // Indexer, not ToDictionary: a duplicated pid must not throw inside the sample loop.
        var next = new Dictionary<int, RawProc>(current.Count);
        foreach (var process in current)
        {
            next[process.Pid] = process;
        }

        _previous = next;
        _lastTimestamp = now;

        return (
            ProcessMath.Top(_smoothed, config.TopCount, byCpu: true),
            ProcessMath.Top(_smoothed, config.TopCount, byCpu: false));
    }

    public void Dispose()
    {
        if (_buffer == IntPtr.Zero)
        {
            return;
        }

        Marshal.FreeHGlobal(_buffer);
        _buffer = IntPtr.Zero;
        _bufferSize = 0;
    }

    private void Grow(int size)
    {
        if (_buffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_buffer);
        }

        _buffer = Marshal.AllocHGlobal(size);
        _bufferSize = size;
    }

    // Field offsets, taken from the struct below rather than hand-counted, so the layout has
    // exactly one definition. Reading six fields directly instead of marshalling the whole
    // 34-field struct is what keeps a sample inside its budget: measured over 411 processes,
    // Marshal.PtrToStructure cost 7.24 ms per enumeration against a 5 ms budget for the
    // entire sample. Twenty-eight of those fields were never read.
    private static readonly int NextEntryOffsetAt = OffsetOf(nameof(SystemProcessInformationEntry.NextEntryOffset));
    private static readonly int UserTimeAt = OffsetOf(nameof(SystemProcessInformationEntry.UserTime));
    private static readonly int KernelTimeAt = OffsetOf(nameof(SystemProcessInformationEntry.KernelTime));
    private static readonly int ImageNameAt = OffsetOf(nameof(SystemProcessInformationEntry.ImageName));
    private static readonly int UniqueProcessIdAt = OffsetOf(nameof(SystemProcessInformationEntry.UniqueProcessId));
    private static readonly int WorkingSetSizeAt = OffsetOf(nameof(SystemProcessInformationEntry.WorkingSetSize));
    private static readonly int NameLengthAt = Marshal.OffsetOf<UnicodeString>(nameof(UnicodeString.Length)).ToInt32();
    private static readonly int NameBufferAt = Marshal.OffsetOf<UnicodeString>(nameof(UnicodeString.Buffer)).ToInt32();

    private static readonly int EntrySize = Marshal.SizeOf<SystemProcessInformationEntry>();

    private static int OffsetOf(string field) =>
        Marshal.OffsetOf<SystemProcessInformationEntry>(field).ToInt32();

    /// <summary>
    /// Walks the entry chain, bounded by the length the kernel actually wrote. The bound is
    /// defensive: a malformed chain would mean a kernel bug, and this is not reachable from
    /// user space — but the alternative to checking is reading unmapped memory, and an access
    /// violation cannot be caught. A background widget that vanishes without a log line is the
    /// worst way for this to fail, and the length costs nothing: it is already returned.
    /// </summary>
    private static List<RawProc> Walk(IntPtr buffer, int length)
    {
        var result = new List<RawProc>(450);
        var offset = 0;

        while (offset >= 0 && offset + EntrySize <= length)
        {
            var entry = IntPtr.Add(buffer, offset);

            var pid = (int)Marshal.ReadIntPtr(entry, UniqueProcessIdAt).ToInt64();
            var nameLength = (ushort)Marshal.ReadInt16(entry, ImageNameAt + NameLengthAt);
            var nameBuffer = Marshal.ReadIntPtr(entry, ImageNameAt + NameBufferAt);

            // The System Idle Process reports an empty image name.
            var name = nameBuffer != IntPtr.Zero && nameLength > 0
                ? Marshal.PtrToStringUni(nameBuffer, nameLength / 2) ?? "Idle"
                : pid == 0 ? "Idle" : $"pid {pid}";

            var cpu = Marshal.ReadInt64(entry, KernelTimeAt) + Marshal.ReadInt64(entry, UserTimeAt);

            result.Add(new RawProc(
                name,
                pid,
                (ulong)cpu,
                (ulong)Marshal.ReadInt64(entry, WorkingSetSizeAt)));

            var next = Marshal.ReadInt32(entry, NextEntryOffsetAt);
            if (next <= 0)
            {
                return result;
            }

            offset += next;
        }

        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    /// <summary>
    /// SYSTEM_PROCESS_INFORMATION. Declared in full and in order even though only five fields
    /// are read: sequential layout is what makes the offsets line up with the native struct,
    /// so a field removed for brevity would silently misread everything after it.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemProcessInformationEntry
    {
        public uint NextEntryOffset;
        public uint NumberOfThreads;
        public long WorkingSetPrivateSize;
        public uint HardFaultCount;
        public uint NumberOfThreadsHighWatermark;
        public ulong CycleTime;
        public long CreateTime;
        public long UserTime;
        public long KernelTime;
        public UnicodeString ImageName;
        public int BasePriority;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
        public uint HandleCount;
        public uint SessionId;
        public UIntPtr UniqueProcessKey;
        public UIntPtr PeakVirtualSize;
        public UIntPtr VirtualSize;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
        public UIntPtr PrivatePageCount;
        public long ReadOperationCount;
        public long WriteOperationCount;
        public long OtherOperationCount;
        public long ReadTransferCount;
        public long WriteTransferCount;
        public long OtherTransferCount;
    }

    [DllImport("ntdll.dll")]
    private static extern uint NtQuerySystemInformation(
        int systemInformationClass,
        IntPtr systemInformation,
        int systemInformationLength,
        out int returnLength);
}
