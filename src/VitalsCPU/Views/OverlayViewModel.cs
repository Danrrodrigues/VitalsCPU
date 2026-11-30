using System.ComponentModel;
using System.Globalization;
using VitalsCPU.Metrics;

namespace VitalsCPU.Views;

/// <summary>
/// What the two layouts bind to. Both show the same data; only the arrangement differs.
/// </summary>
public sealed class OverlayViewModel : INotifyPropertyChanged
{
    private const int HistoryLength = 60;

    private readonly Queue<double> _cpuHistory = new(HistoryLength);

    public OverlayViewModel(Config config) => Config = config;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Settable so a settings change does not mean a new view model. Replacing the instance
    /// would discard the sparkline history, which is the one piece of state here that cannot
    /// be rebuilt — it would take another minute of samples to refill.
    /// </summary>
    public Config Config { get; set; }

    public string Cpu { get; private set; } = "—";

    public string Memory { get; private set; } = "—";

    public string Temperature { get; private set; } = "—";

    public string MemoryDetail { get; private set; } = string.Empty;

    public bool CpuHot { get; private set; }

    public bool MemoryHot { get; private set; }

    public bool TemperatureHot { get; private set; }

    public IReadOnlyList<ProcUsage> TopCpu { get; private set; } = [];

    public IReadOnlyList<ProcUsage> TopMemory { get; private set; } = [];

    public IReadOnlyList<double> CpuHistory { get; private set; } = [];

    /// <summary>
    /// Whole numbers, and an em dash for anything missing — a temperature that cannot be read
    /// must never render as 0, which would look like a cold CPU rather than no reading.
    /// </summary>
    public static string Format(double? value) =>
        value is null ? "—" : value.Value.ToString("0", CultureInfo.InvariantCulture);

    public void Apply(Snapshot snapshot)
    {
        Cpu = Format(snapshot.CpuPercent);
        Memory = Format(snapshot.MemoryPercent);
        Temperature = Format(snapshot.TemperatureC);
        MemoryDetail = string.Create(CultureInfo.InvariantCulture,
            $"{snapshot.MemoryUsedGb:0.0}/{snapshot.MemoryTotalGb:0} GB");

        // Lifted comparison: a null reading is never hot, which is the point.
        CpuHot = snapshot.CpuPercent >= Config.Thresholds.Cpu;
        MemoryHot = snapshot.MemoryPercent >= Config.Thresholds.Memory;
        TemperatureHot = snapshot.TemperatureC >= Config.Thresholds.Temperature;

        TopCpu = snapshot.TopCpu;
        TopMemory = snapshot.TopMemory;

        _cpuHistory.Enqueue(snapshot.CpuPercent ?? 0);
        while (_cpuHistory.Count > HistoryLength)
        {
            _cpuHistory.Dequeue();
        }

        CpuHistory = _cpuHistory.ToArray();

        // Everything is recomputed each tick, so one null-name notification is both correct
        // and cheaper than raising a dozen.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

