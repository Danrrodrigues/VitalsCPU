using System.Globalization;
using System.Text;
using System.Text.Json;

namespace VitalsCPU.Logging;

/// <summary>
/// Turns a day of JSONL into the small Markdown file that is the point of logging at all:
/// a few KB you can paste into a conversation with an AI and get "what ate my day" answered.
///
/// Markdown rather than JSON because a model reads it just as well and a person reads it
/// without tooling. The 12-row caps are what hold the output under the 4 KB anti-goal — if
/// the size ever grows, cut rows, never columns.
/// </summary>
public static class DailyDigest
{
    private const int TableRows = 12;
    private const int SpikeRows = 5;
    private const double DefaultWindowSeconds = 15;

    public static string Build(IEnumerable<string> jsonlLines, DateOnly day)
    {
        var totalGb = 0.0;
        var cores = 0;
        var windows = new List<WindowRecord>();

        foreach (var line in jsonlLines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;

                if (root.TryGetProperty("h", out _))
                {
                    if (root.TryGetProperty("totalGb", out var gb))
                    {
                        totalGb = gb.GetDouble();
                    }

                    if (root.TryGetProperty("cores", out var count))
                    {
                        cores = count.GetInt32();
                    }

                    continue;
                }

                if (root.TryGetProperty("t", out var timestamp))
                {
                    windows.Add(ParseWindow(root, timestamp));
                }
            }
            catch
            {
                // A line torn in half by a power loss costs that window, not the day.
                continue;
            }
        }

        if (cores <= 0)
        {
            cores = Environment.ProcessorCount;
        }

        var report = new StringBuilder(4096);
        report.Append("# VitalsCPU — ").Append(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .AppendLine().AppendLine();

        if (windows.Count == 0)
        {
            report.AppendLine("no samples were recorded for this day.");
            return report.ToString();
        }

        windows.Sort((a, b) => a.Start.CompareTo(b.Start));

        var windowSeconds = InferWindowSeconds(windows);
        var coverageSeconds = windows.Count * windowSeconds;
        var machineCoreSeconds = coverageSeconds * cores;

        report.AppendLine(
            "Units: cpu-s is core-seconds of CPU time (comparable to Task Manager); "
            + "% is share of the whole machine; GB is GiB.");
        report.Append("Machine: ").Append(cores).Append(" cores, ")
            .Append(Num(totalGb)).Append(" GB RAM. Measured ")
            .Append(Num(coverageSeconds / 60.0)).Append(" min in ")
            .Append(windows.Count).Append(" windows of ").Append(Num(windowSeconds))
            .AppendLine(" s.").AppendLine();

        AppendTotals(report, windows);
        AppendCpuTable(report, windows, windowSeconds, cores, machineCoreSeconds);
        AppendMemoryTable(report, windows);
        AppendSpikes(report, windows);

        return report.ToString();
    }

    /// <summary>Reads a day's samples file and writes its digest beside it.</summary>
    public static string WriteFor(string logDirectory, DateOnly day)
    {
        var source = Path.Combine(logDirectory, $"samples-{day:yyyy-MM-dd}.jsonl");
        var target = Path.Combine(logDirectory, $"daily-{day:yyyy-MM-dd}.md");

        var lines = File.Exists(source) ? File.ReadLines(source) : [];
        File.WriteAllText(target, Build(lines, day));

        return target;
    }

    private static void AppendTotals(StringBuilder report, List<WindowRecord> windows)
    {
        var cpuAverages = windows.Select(w => w.CpuAvg).OrderBy(v => v).ToList();
        var temps = windows.Where(w => w.TempAvg.HasValue).Select(w => w.TempAvg!.Value).ToList();

        report.Append("CPU  avg ").Append(Num(windows.Average(w => w.CpuAvg)))
            .Append("%  p95 ").Append(Num(Percentile(cpuAverages, 95)))
            .Append("%  max ").Append(Num(windows.Max(w => w.CpuMax))).AppendLine("%");

        report.Append("MEM  avg ").Append(Num(windows.Average(w => w.MemAvg)))
            .Append("%  max ").Append(Num(windows.Max(w => w.MemMax)))
            .Append("%  peak ").Append(Num(windows.Max(w => w.UsedGb))).AppendLine(" GB");

        report.Append("TEMP ").AppendLine(temps.Count == 0
            ? "unavailable"
            : $"avg {Num(temps.Average())}C  max {Num(windows.Where(w => w.TempMax.HasValue).Max(w => w.TempMax!.Value))}C");

        report.AppendLine();
    }

    private static void AppendCpuTable(
        StringBuilder report,
        List<WindowRecord> windows,
        double windowSeconds,
        int cores,
        double machineCoreSeconds)
    {
        var totals = new Dictionary<string, CpuTotal>(StringComparer.OrdinalIgnoreCase);

        foreach (var window in windows)
        {
            foreach (var (name, percent) in window.CpuTop)
            {
                // A process at 25% of a 16-core machine for 15 s spent 0.25 * 15 * 16 = 60
                // core-seconds. Averaging percentages instead would rank an 8-hour 3% drip
                // above a 2-minute pin at 100%, which is the question this table answers.
                var coreSeconds = percent / 100.0 * windowSeconds * cores;

                totals[name] = totals.TryGetValue(name, out var total)
                    ? total with
                    {
                        CoreSeconds = total.CoreSeconds + coreSeconds,
                        PeakPercent = Math.Max(total.PeakPercent, percent),
                        Windows = total.Windows + 1,
                    }
                    : new CpuTotal(name, coreSeconds, percent, 1);
            }
        }

        report.AppendLine("## Heaviest by CPU").AppendLine();
        report.AppendLine("| process | cpu-s | % | peak% | min |");
        report.AppendLine("|---|---|---|---|---|");

        foreach (var total in totals.Values.OrderByDescending(t => t.CoreSeconds).Take(TableRows))
        {
            report.Append("| ").Append(Cell(total.Name))
                .Append(" | ").Append(Math.Round(total.CoreSeconds).ToString(CultureInfo.InvariantCulture))
                .Append(" | ").Append(Num(machineCoreSeconds > 0
                    ? total.CoreSeconds / machineCoreSeconds * 100.0
                    : 0))
                .Append(" | ").Append(Num(total.PeakPercent))
                .Append(" | ").Append(Num(total.Windows * windowSeconds / 60.0))
                .AppendLine(" |");
        }

        report.AppendLine();
    }

    private static void AppendMemoryTable(StringBuilder report, List<WindowRecord> windows)
    {
        var totals = new Dictionary<string, (string Name, double Peak, double Sum, int Windows)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var window in windows)
        {
            foreach (var (name, gb) in window.MemTop)
            {
                totals[name] = totals.TryGetValue(name, out var total)
                    ? (total.Name, Math.Max(total.Peak, gb), total.Sum + gb, total.Windows + 1)
                    : (name, gb, gb, 1);
            }
        }

        report.AppendLine("## Heaviest by memory").AppendLine();
        report.AppendLine("| process | peak GB | avg GB |");
        report.AppendLine("|---|---|---|");

        foreach (var total in totals.Values.OrderByDescending(t => t.Peak).Take(TableRows))
        {
            report.Append("| ").Append(Cell(total.Name))
                .Append(" | ").Append(Num(total.Peak, 2))
                .Append(" | ").Append(Num(total.Sum / total.Windows, 2))
                .AppendLine(" |");
        }

        report.AppendLine();
    }

    private static void AppendSpikes(StringBuilder report, List<WindowRecord> windows)
    {
        report.AppendLine("## Worst CPU spikes").AppendLine();
        report.AppendLine("| time | cpu% | leading |");
        report.AppendLine("|---|---|---|");

        foreach (var window in windows.OrderByDescending(w => w.CpuMax).Take(SpikeRows))
        {
            report.Append("| ").Append(window.Start.ToString("HH:mm:ss", CultureInfo.InvariantCulture))
                .Append(" | ").Append(Num(window.CpuMax))
                .Append(" | ").Append(Cell(window.CpuTop.Count > 0 ? window.CpuTop[0].Name : "—"))
                .AppendLine(" |");
        }
    }

    /// <summary>
    /// The median gap between windows, not the mean: the app gets closed and reopened, and a
    /// three-hour hole would otherwise stretch every window and inflate the whole report.
    /// </summary>
    private static double InferWindowSeconds(List<WindowRecord> windows)
    {
        if (windows.Count < 2)
        {
            return DefaultWindowSeconds;
        }

        var gaps = new List<double>(windows.Count - 1);
        for (var i = 1; i < windows.Count; i++)
        {
            gaps.Add((windows[i].Start - windows[i - 1].Start).TotalSeconds);
        }

        gaps.Sort();
        var median = gaps[gaps.Count / 2];

        return median > 0 ? median : DefaultWindowSeconds;
    }

    private static double Percentile(List<double> ascending, double percentile)
    {
        if (ascending.Count == 0)
        {
            return 0;
        }

        var rank = (int)Math.Ceiling(percentile / 100.0 * ascending.Count) - 1;
        return ascending[Math.Clamp(rank, 0, ascending.Count - 1)];
    }

    private static WindowRecord ParseWindow(JsonElement root, JsonElement timestamp)
    {
        var cpu = root.GetProperty("cpu");
        var mem = root.GetProperty("mem");

        double? tempAvg = null;
        double? tempMax = null;
        if (root.TryGetProperty("temp", out var temp) && temp.ValueKind == JsonValueKind.Object)
        {
            tempAvg = temp.GetProperty("avg").GetDouble();
            tempMax = temp.GetProperty("max").GetDouble();
        }

        return new WindowRecord(
            timestamp.GetDateTimeOffset(),
            cpu.GetProperty("avg").GetDouble(),
            cpu.GetProperty("max").GetDouble(),
            mem.GetProperty("avg").GetDouble(),
            mem.GetProperty("max").GetDouble(),
            mem.GetProperty("usedGb").GetDouble(),
            tempAvg,
            tempMax,
            ReadPairs(root, "cpuTop"),
            ReadPairs(root, "memTop"));
    }

    private static List<(string Name, double Value)> ReadPairs(JsonElement root, string property)
    {
        var pairs = new List<(string, double)>(5);

        if (!root.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return pairs;
        }

        foreach (var entry in array.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() < 2)
            {
                continue;
            }

            pairs.Add((entry[0].GetString() ?? "?", entry[1].GetDouble()));
        }

        return pairs;
    }

    private static string Num(double value, int decimals = 1) =>
        Math.Round(value, decimals).ToString($"F{decimals}", CultureInfo.InvariantCulture);

    private static string Cell(string name) => name.Replace("|", "\\|");

    private readonly record struct CpuTotal(string Name, double CoreSeconds, double PeakPercent, int Windows);

    private readonly record struct WindowRecord(
        DateTimeOffset Start,
        double CpuAvg,
        double CpuMax,
        double MemAvg,
        double MemMax,
        double UsedGb,
        double? TempAvg,
        double? TempMax,
        List<(string Name, double Value)> CpuTop,
        List<(string Name, double Value)> MemTop);
}
