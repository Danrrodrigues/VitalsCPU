namespace VitalsCPU.Metrics;

/// <summary>One process (or one group of same-named processes) and what it is using.</summary>
/// <param name="CpuPercent">Share of the whole machine, like Task Manager's CPU column.</param>
/// <param name="MemoryGb">Working set, which runs slightly above Task Manager's private set.</param>
public readonly record struct ProcUsage(string Name, double CpuPercent, double MemoryGb);

/// <summary>
/// One reading of the machine. Immutable: the overlay and the logger are handed the same
/// instance and neither can disturb the other.
/// </summary>
/// <param name="CpuPercent">Null on the very first sample, which has no delta to measure.</param>
/// <param name="TemperatureC">Null whenever the sensor is unavailable — never zero.</param>
public sealed record Snapshot(
    DateTimeOffset Timestamp,
    double? CpuPercent,
    double MemoryPercent,
    double MemoryUsedGb,
    double MemoryTotalGb,
    double? TemperatureC,
    IReadOnlyList<ProcUsage> TopCpu,
    IReadOnlyList<ProcUsage> TopMemory);
