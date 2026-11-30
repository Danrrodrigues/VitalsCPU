using System.Globalization;
using System.Text;
using VitalsCPU.Metrics;

namespace VitalsCPU.Logging;

/// <summary>The self-describing first line of every daily JSONL file.</summary>
public readonly record struct LogHeader(double TotalGb, int Cores, string Tz, string AppVersion);

/// <summary>One rolled-up window — what actually gets a line in the log.</summary>
public sealed record LogWindow(
    DateTimeOffset Start,
    double CpuAvg,
    double CpuMax,
    double MemAvg,
    double MemMax,
    double MemUsedGbMax,
    double? TempAvg,
    double? TempMax,
    IReadOnlyList<ProcUsage> CpuTop,
    IReadOnlyList<ProcUsage> MemTop);

public static class Rollup
{
    private const int LoggedTopCount = 5;

    /// <summary>
    /// Collapses a window's worth of snapshots into one record. Null CPU and temperature
    /// readings are skipped rather than counted as zero — the first sample of a run has no
    /// CPU delta, and treating that as 0% would drag every average down.
    /// </summary>
    public static LogWindow Aggregate(IReadOnlyList<Snapshot> samples)
    {
        if (samples.Count == 0)
        {
            throw new ArgumentException("a window needs at least one sample", nameof(samples));
        }

        var cpu = samples.Where(s => s.CpuPercent.HasValue).Select(s => s.CpuPercent!.Value).ToList();
        var temp = samples.Where(s => s.TemperatureC.HasValue).Select(s => s.TemperatureC!.Value).ToList();

        return new LogWindow(
            samples[0].Timestamp,
            cpu.Count > 0 ? cpu.Average() : 0,
            cpu.Count > 0 ? cpu.Max() : 0,
            samples.Average(s => s.MemoryPercent),
            samples.Max(s => s.MemoryPercent),
            samples.Max(s => s.MemoryUsedGb),
            temp.Count > 0 ? temp.Average() : null,
            temp.Count > 0 ? temp.Max() : null,
            AverageByName(samples.Select(s => s.TopCpu), byCpu: true),
            AverageByName(samples.Select(s => s.TopMemory), byCpu: false));
    }

    /// <summary>
    /// Written by hand rather than through a serializer: the key order is fixed (readers key
    /// off <c>t</c> coming first), the top lists are two-element arrays that a serializer
    /// would need a custom converter for, and the rounding is deliberate. The eventual reader
    /// of this file is a language model that charges by the token.
    /// </summary>
    public static string ToJsonLine(LogWindow window)
    {
        var json = new StringBuilder(512);

        json.Append("{\"t\":\"")
            .Append(window.Start.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture))
            .Append('"');

        json.Append(",\"cpu\":{\"avg\":").Append(Number(window.CpuAvg))
            .Append(",\"max\":").Append(Number(window.CpuMax)).Append('}');

        json.Append(",\"mem\":{\"avg\":").Append(Number(window.MemAvg))
            .Append(",\"max\":").Append(Number(window.MemMax))
            .Append(",\"usedGb\":").Append(Number(window.MemUsedGbMax, 2)).Append('}');

        json.Append(",\"temp\":");
        if (window.TempAvg is null)
        {
            json.Append("null");
        }
        else
        {
            json.Append("{\"avg\":").Append(Number(window.TempAvg.Value))
                .Append(",\"max\":").Append(Number(window.TempMax ?? window.TempAvg.Value))
                .Append('}');
        }

        AppendTop(json, ",\"cpuTop\":", window.CpuTop, byCpu: true);
        AppendTop(json, ",\"memTop\":", window.MemTop, byCpu: false);

        return json.Append('}').ToString();
    }

    private static void AppendTop(
        StringBuilder json, string key, IReadOnlyList<ProcUsage> items, bool byCpu)
    {
        json.Append(key).Append('[');

        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                json.Append(',');
            }

            json.Append("[\"").Append(Escape(items[i].Name)).Append("\",")
                .Append(byCpu ? Number(items[i].CpuPercent) : Number(items[i].MemoryGb, 2))
                .Append(']');
        }

        json.Append(']');
    }

    /// <summary>Averages each process over the samples it appears in, then keeps the top five.</summary>
    private static IReadOnlyList<ProcUsage> AverageByName(
        IEnumerable<IReadOnlyList<ProcUsage>> lists, bool byCpu)
    {
        var sums = new Dictionary<string, (string Name, double Cpu, double Memory, int Count)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var list in lists)
        {
            foreach (var usage in list)
            {
                sums[usage.Name] = sums.TryGetValue(usage.Name, out var acc)
                    ? (acc.Name, acc.Cpu + usage.CpuPercent, acc.Memory + usage.MemoryGb, acc.Count + 1)
                    : (usage.Name, usage.CpuPercent, usage.MemoryGb, 1);
            }
        }

        return sums.Values
            .Select(v => new ProcUsage(v.Name, v.Cpu / v.Count, v.Memory / v.Count))
            .OrderByDescending(p => byCpu ? p.CpuPercent : p.MemoryGb)
            .Take(LoggedTopCount)
            .ToList();
    }

    // InvariantCulture is not optional: on a pt-BR machine the default would write decimal
    // commas and produce a file no JSON parser can read.
    private static string Number(double value, int decimals = 1) =>
        Math.Round(value, decimals).ToString(CultureInfo.InvariantCulture);

    private static string Escape(string name) =>
        name.Replace("\\", "\\\\").Replace("\"", "\\\"");
}

/// <summary>
/// Appends one rolled-up line per window to <c>samples-YYYY-MM-DD.jsonl</c>. The file path is
/// derived from each window's own start date, so crossing local midnight rotates the file
/// without any extra bookkeeping — and a new file always gets a fresh header.
/// </summary>
public sealed class SampleLog
{
    private readonly List<Snapshot> _buffer = [];

    private DateTimeOffset _windowStart;

    public SampleLog(string directory, Config config)
    {
        Directory = directory;
        Config = config;
    }

    public string Directory { get; }

    /// <summary>
    /// Settable so a config reload does not mean a new log: replacing the instance would
    /// throw away the window currently being accumulated.
    /// </summary>
    public Config Config { get; set; }

    public void Add(Snapshot sample)
    {
        if (!Config.Logging.Enabled)
        {
            return;
        }

        if (_buffer.Count > 0)
        {
            var sameDay = DateOnly.FromDateTime(sample.Timestamp.LocalDateTime)
                          == DateOnly.FromDateTime(_windowStart.LocalDateTime);
            var windowFull = (sample.Timestamp - _windowStart).TotalSeconds
                             >= Config.Logging.RollupSeconds;

            if (!sameDay || windowFull)
            {
                Flush();

                if (!sameDay)
                {
                    PurgeOlderThan(Directory, Config.Logging.RetentionDays, sample.Timestamp);
                }
            }
        }

        if (_buffer.Count == 0)
        {
            _windowStart = sample.Timestamp;
        }

        _buffer.Add(sample);
    }

    /// <summary>Writes whatever is buffered, however short the window. Called on exit.</summary>
    public void Flush()
    {
        if (_buffer.Count == 0)
        {
            return;
        }

        var window = Rollup.Aggregate(_buffer);
        _buffer.Clear();
        Write(window);
    }

    /// <summary>Deletes sample and digest files older than the retention window.</summary>
    public static int PurgeOlderThan(string directory, int days, DateTimeOffset now)
    {
        var deleted = 0;

        try
        {
            var cutoff = now.AddDays(-days).UtcDateTime;

            foreach (var pattern in new[] { "samples-*.jsonl", "daily-*.md" })
            {
                foreach (var path in System.IO.Directory.GetFiles(directory, pattern))
                {
                    if (File.GetLastWriteTimeUtc(path) >= cutoff)
                    {
                        continue;
                    }

                    File.Delete(path);
                    deleted++;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Once("samplelog-purge", $"could not purge old logs: {ex.Message}");
        }

        return deleted;
    }

    private void Write(LogWindow window)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);

            var day = DateOnly.FromDateTime(window.Start.LocalDateTime);
            var path = System.IO.Path.Combine(Directory, $"samples-{day:yyyy-MM-dd}.jsonl");

            if (!File.Exists(path))
            {
                File.AppendAllText(path, HeaderLine() + Environment.NewLine);
            }

            File.AppendAllText(path, Rollup.ToJsonLine(window) + Environment.NewLine);
        }
        catch (Exception ex)
        {
            // A log that cannot be written costs the history, never the overlay.
            Log.Once("samplelog-write", $"could not write the sample log: {ex.Message}");
        }
    }

    private static string HeaderLine()
    {
        double totalGb;
        try
        {
            totalGb = new SystemSampler().ReadMemory().TotalGb;
        }
        catch
        {
            totalGb = 0;
        }

        var version = typeof(SampleLog).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        return "{\"h\":1,\"totalGb\":"
               + Math.Round(totalGb, 1).ToString(CultureInfo.InvariantCulture)
               + ",\"cores\":" + Environment.ProcessorCount
               + ",\"tz\":\"" + DateTimeOffset.Now.ToString("zzz", CultureInfo.InvariantCulture)
               + "\",\"app\":\"" + version + "\""
               + ",\"note\":\"cpu/mem in % of the whole machine; temp in C; "
               + "cpuTop in %; memTop in GB; one record per rollup window\"}";
    }
}

