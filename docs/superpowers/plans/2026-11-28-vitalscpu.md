# VitalsCPU Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A click-through Windows overlay that shows CPU, memory, temperature and the top 3 CPU/memory consumers, and writes a daily history small enough to paste into a chat with an AI.

**Architecture:** One WPF process. A 1 s timer drives three samplers (system times, process table, temperature on its own 2 s cadence) into an immutable `Snapshot`. The snapshot feeds the overlay window (one of two XAML layouts) and a rollup logger that appends one JSONL record per 15 s window. A pure aggregator turns a day of JSONL into a Markdown digest. All math lives in static pure classes so `VitalsCPU.exe --selfcheck` can assert against synthetic inputs without a test framework.

**Tech Stack:** C# / .NET 10, WPF, `System.Windows.Forms.NotifyIcon`, `LibreHardwareMonitorLib`, Win32 P/Invoke (`GetSystemTimes`, `GlobalMemoryStatusEx`, `NtQuerySystemInformation`, `SetWindowLong`, `SetWindowCompositionAttribute`, `DwmSetWindowAttribute`, `AttachConsole`).

**Spec:** `docs/superpowers/specs/2026-11-28-vitals-overlay-design.md`

## Global Constraints

Every task's requirements implicitly include these.

- **Target:** `net10.0-windows`, `WinExe`, `<Platforms>x64</Platforms>`, published `-r win-x64 --self-contained`. Windows 10 1809+ and Windows 11.
- **Namespace / product name:** `VitalsCPU`. Data root `%LOCALAPPDATA%\VitalsCPU\`. Repo `danrrodrigues/VitalsCPU`.
- **No test framework.** Verification is `VitalsCPU.exe --selfcheck`, exit 0 = pass, 1 = fail. `--selfcheck` must bypass the single-instance mutex and call `AttachConsole(ATTACH_PARENT_PROCESS)` or its output goes nowhere.
- **Performance budget (acceptance criteria):** idle working set ≤ 80 MB; average self CPU ≤ 0.5 % at a 1 s interval; one full sample (system + processes) ≤ 5 ms.
- **Daily digest ≤ 4 KB.** This is an anti-goal made testable, not a guideline.
- **No elevation, ever.** CPU, memory and processes must work with zero privilege. Temperature may fail; when it does it degrades to `—`, logs one line, and the app keeps running. The app never calls for elevation and never prompts.
- **The window never steals focus, never appears in Alt+Tab, and clicks pass through it.**
- **Accent `#E8A33D` is spent only on threshold crossings.** Everything else is neutral.
- **Defaults, verbatim:** `layout` `"card"`, `opacity` `0.85`, `monitor` `0`, `corner` `"topRight"`, `offset` `{16,16}`, `sampleIntervalMs` `1000`, `topCount` `3`, `groupByName` `true`, `smoothingAlpha` `0.3`, all three `modules` `true`, `thresholds` `{cpu:85, memory:85, temperature:80}`, `logging` `{enabled:true, rollupSeconds:15, retentionDays:30}`, `startWithWindows` `false`.
- **Language:** README, identifiers, comments and commit messages in English. The design doc stays in Portuguese.
- **Licensing:** app is MIT. `LibreHardwareMonitorLib` is MPL-2.0 and must be attributed in the README.

## Review Focus

Five conditions the spec implies that no task's happy path exercises. Each has its test added to the task that owns the code.

1. **`config.json` is invalid JSON or hand-edited with a garbage value.** The app must start on defaults, not crash-loop — it is launched at login and there would be no window to see the error in. → Task 2.
2. **A process exits between two samples.** Its previous CPU counter has no current partner (and a recycled PID can make the delta negative). Must yield no negative percent and no exception. → Task 4.
3. **`LibreHardwareMonitorLib.Open()` throws** — no admin, or HVCI refused the driver. The overlay must still appear with everything but temperature. → Task 5.
4. **A JSONL line is truncated** by a power loss mid-write. The digest must skip it and still produce the day's summary. → Task 7.
5. **The configured monitor is gone** (laptop undocked) or the resolution changed. The overlay must land inside a real working area, not off-screen where it is invisible and unreachable. → Task 8.

---

### Task 1: Project skeleton and the selfcheck harness

Everything downstream does red/green through this harness, so it is built and proven first.

**Files:**
- Create: `.gitignore`, `LICENSE`, `src/VitalsCPU/VitalsCPU.csproj`, `src/VitalsCPU/app.manifest`, `src/VitalsCPU/App.xaml`, `src/VitalsCPU/App.xaml.cs`, `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: nothing.
- Produces: `static class Check` with `void That(bool ok, string label)`, `void Equal<T>(T expected, T actual, string label)`, `void Near(double expected, double actual, double tolerance, string label)`, `int Run(params Action[] tests)`. `SelfCheck.RunAll()` returns the process exit code. Later tasks add their test methods to `RunAll`.

- [ ] **Step 1: `git init`, then create `.gitignore` (bin/, obj/, *.user) and `LICENSE` (MIT, Danilo Rodrigues, 2026)**

- [ ] **Step 2: Create the project**

`VitalsCPU.csproj`: `WinExe`, `net10.0-windows`, `<UseWPF>true</UseWPF>`, `<UseWindowsForms>true</UseWindowsForms>`, `<Platforms>x64</Platforms>`, `<Nullable>enable</Nullable>`, `<ApplicationManifest>app.manifest</ApplicationManifest>`, `<AssemblyName>VitalsCPU</AssemblyName>`.
`app.manifest`: `PerMonitorV2` dpiAwareness and `<supportedOS>` for Windows 10+. No `requestedExecutionLevel` above `asInvoker` — elevation is forbidden.

- [ ] **Step 3: Write a deliberately failing assert**

In `SelfCheck.cs`, implement `Check` and `RunAll`, and register one harness test:

```csharp
static void HarnessSanity()
{
    Check.Equal(2, 1 + 1, "arithmetic");
    Check.Near(0.3, 0.1 + 0.2, 1e-9, "float tolerance");
    Check.That(false, "deliberate failure — remove in step 5");
}
```

- [ ] **Step 4: Wire `--selfcheck` and run it to verify it fails**

In `App.xaml.cs` `OnStartup`, before any window or mutex: if `e.Args` contains `--selfcheck`, call `AttachConsole(unchecked((uint)-1))`, then `Shutdown(SelfCheck.RunAll())`.

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: prints `FAIL deliberate failure`, exit code 1.

- [ ] **Step 5: Remove the failing assert and re-run**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: prints `2 checks passed`, exit code 0.

- [ ] **Step 6: Commit**

```bash
git add .gitignore LICENSE src docs
git commit -m "chore: project skeleton and selfcheck harness"
```

---

### Task 2: Data records and configuration

**Files:**
- Create: `src/VitalsCPU/Metrics/Snapshot.cs`, `src/VitalsCPU/Config.cs`
- Modify: `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: `Check` (Task 1).
- Produces:
  - `readonly record struct ProcUsage(string Name, double CpuPercent, double MemoryGb)`
  - `sealed record Snapshot(DateTimeOffset Timestamp, double? CpuPercent, double MemoryPercent, double MemoryUsedGb, double MemoryTotalGb, double? TemperatureC, IReadOnlyList<ProcUsage> TopCpu, IReadOnlyList<ProcUsage> TopMemory)`
  - `sealed record Config` with one init-only property per key in Global Constraints, plus nested records `Offset(int X, int Y)`, `Modules`, `Thresholds`, `LoggingOptions`.
  - `static class ConfigStore` with `string Path`, `Config Load()`, `void Save(Config c)`, `Config Normalize(Config raw)`, and the path-taking pair the tests drive: `Config LoadFrom(string path)`, `void SaveTo(string path, Config c)`.

- [ ] **Step 1: Write the failing tests**

```csharp
static void ConfigTests()
{
    // defaults
    Check.Equal("card", new Config().Layout, "default layout");
    Check.Near(0.85, new Config().Opacity, 1e-9, "default opacity");
    Check.Equal(15, new Config().Logging.RollupSeconds, "default rollup");

    // Normalize clamps and falls back
    Check.Near(1.0, ConfigStore.Normalize(new Config { Opacity = 4.0 }).Opacity, 1e-9, "opacity clamped high");
    Check.Near(0.1, ConfigStore.Normalize(new Config { Opacity = -1 }).Opacity, 1e-9, "opacity clamped low");
    Check.Equal("card", ConfigStore.Normalize(new Config { Layout = "hologram" }).Layout, "unknown layout falls back");
    Check.Equal("topRight", ConfigStore.Normalize(new Config { Corner = "middle" }).Corner, "unknown corner falls back");
    Check.Equal(250, ConfigStore.Normalize(new Config { SampleIntervalMs = 5 }).SampleIntervalMs, "interval floor");
    Check.Equal(10, ConfigStore.Normalize(new Config { TopCount = 99 }).TopCount, "topCount ceiling");

    // round trip
    var tmp = Path.Combine(Path.GetTempPath(), "vitalscpu-selfcheck", "config.json");
    var original = new Config { Layout = "strip", Opacity = 0.4, TopCount = 5 };
    ConfigStore.SaveTo(tmp, original);
    Check.Equal("strip", ConfigStore.LoadFrom(tmp).Layout, "round trip layout");
    Check.Equal(5, ConfigStore.LoadFrom(tmp).TopCount, "round trip topCount");

    // Review Focus 1 — corrupt and absent files both yield defaults, never throw
    File.WriteAllText(tmp, "{ this is not json");
    Check.Equal("card", ConfigStore.LoadFrom(tmp).Layout, "corrupt json falls back to defaults");
    File.WriteAllText(tmp, "{\"opacity\": \"not a number\"}");
    Check.Near(0.85, ConfigStore.LoadFrom(tmp).Opacity, 1e-9, "wrong-typed value falls back");
    File.Delete(tmp);
    Check.Equal("card", ConfigStore.LoadFrom(tmp).Layout, "missing file yields defaults");
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: FAIL — `Config` and `ConfigStore` do not exist.

- [ ] **Step 3: Implement `Snapshot.cs` and `Config.cs`**

`ConfigStore.LoadFrom(string path)` / `SaveTo(string path, Config c)` carry the logic; `Load()` / `Save()` delegate with `Path` = `%LOCALAPPDATA%\VitalsCPU\config.json`. `Load()` writes the defaults file when none exists. Deserialize with `System.Text.Json`, `PropertyNameCaseInsensitive = true`, camelCase naming policy; catch every exception and return defaults. `Normalize` clamps `Opacity` to 0.1–1.0, `SampleIntervalMs` to 250–5000, `TopCount` to 1–10, `RollupSeconds` to 5–300, `RetentionDays` to 1–365, `SmoothingAlpha` to 0.05–1.0, and falls back on unrecognized `Layout` / `Corner`. `Load()` always returns `Normalize`d output.

- [ ] **Step 4: Run to verify it passes**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: PASS, exit 0.

- [ ] **Step 5: Commit**

```bash
git add src/VitalsCPU/Metrics/Snapshot.cs src/VitalsCPU/Config.cs src/VitalsCPU/SelfCheck.cs
git commit -m "feat: snapshot records and configuration with clamping"
```

---

### Task 3: System sampler — total CPU and memory

**Files:**
- Create: `src/VitalsCPU/Metrics/SystemSampler.cs`
- Modify: `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: `Check` (Task 1).
- Produces:
  - `readonly record struct SystemTimes(ulong Idle100ns, ulong Kernel100ns, ulong User100ns)`
  - `static class CpuMath` with `double? Percent(SystemTimes? previous, SystemTimes current)`
  - `sealed class SystemSampler` with `SystemTimes ReadTimes()`, `(double UsedGb, double TotalGb, double Percent) ReadMemory()`, `double? SampleCpuPercent()`

- [ ] **Step 1: Write the failing tests**

```csharp
static void CpuMathTests()
{
    var a = new SystemTimes(1000, 1000, 0);
    Check.That(CpuMath.Percent(null, a) is null, "first sample has no delta");

    // kernel includes idle: total = kernel + user, busy = total - idle
    var b = new SystemTimes(1500, 2000, 0);            // +500 idle of +1000 total => 50%
    Check.Near(50.0, CpuMath.Percent(a, b)!.Value, 1e-6, "half busy");

    var idleOnly = new SystemTimes(2000, 2500, 0);     // +500 idle of +500 total => 0%
    Check.Near(0.0, CpuMath.Percent(b, idleOnly)!.Value, 1e-6, "fully idle");

    var busyOnly = new SystemTimes(2000, 2500, 500);   // +0 idle of +1000 total => 100%
    Check.Near(100.0, CpuMath.Percent(b, busyOnly)!.Value, 1e-6, "fully busy");

    Check.That(CpuMath.Percent(a, a) is null, "zero elapsed yields no value, not a division by zero");

    var wrapped = new SystemTimes(0, 0, 0);            // counters moved backwards
    Check.That(CpuMath.Percent(b, wrapped) is null, "backwards counters yield no value");

    var p = CpuMath.Percent(a, new SystemTimes(1000, 2000, 500));
    Check.That(p!.Value is >= 0 and <= 100, "result stays inside 0..100");
}

static void MemoryTests()
{
    var (used, total, percent) = new SystemSampler().ReadMemory();
    Check.That(total > 0.5, "total RAM is plausible");
    Check.That(used > 0 && used < total, "used RAM is between zero and total");
    Check.Near(used / total * 100.0, percent, 0.5, "percent agrees with used/total");
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: FAIL — `CpuMath` does not exist.

- [ ] **Step 3: Implement `SystemSampler.cs`**

`GetSystemTimes` reports kernel time **including** idle, so `total = Δkernel + Δuser` and `busy = total - Δidle`. Return `null` when `previous` is null, when `total` is zero, or when any counter decreased. `ReadMemory` uses `GlobalMemoryStatusEx` (`ullTotalPhys`, `ullAvailPhys`). `SampleCpuPercent` holds the previous `SystemTimes` in a field.

- [ ] **Step 4: Run to verify it passes**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: PASS, exit 0.

- [ ] **Step 5: Commit**

```bash
git add src/VitalsCPU/Metrics/SystemSampler.cs src/VitalsCPU/SelfCheck.cs
git commit -m "feat: total CPU and memory sampling"
```

---

### Task 4: Process sampler — top consumers

**Files:**
- Create: `src/VitalsCPU/Metrics/ProcessSampler.cs`
- Modify: `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: `ProcUsage` (Task 2), `Config` (Task 2), `Check` (Task 1).
- Produces:
  - `readonly record struct RawProc(string Name, int Pid, ulong Cpu100ns, ulong WorkingSetBytes)`
  - `static class ProcessMath` with
    `IReadOnlyList<ProcUsage> Compute(IReadOnlyDictionary<int, RawProc> previous, IReadOnlyList<RawProc> current, double elapsedSeconds, int logicalCores, bool groupByName)`,
    `IReadOnlyList<ProcUsage> Smooth(IReadOnlyList<ProcUsage> previousSmoothed, IReadOnlyList<ProcUsage> current, double alpha)`,
    `IReadOnlyList<ProcUsage> Top(IReadOnlyList<ProcUsage> usage, int count, bool byCpu)`
  - `sealed class ProcessSampler` with `IReadOnlyList<RawProc> Enumerate()` and `(IReadOnlyList<ProcUsage> Cpu, IReadOnlyList<ProcUsage> Memory) Sample(Config config)`

- [ ] **Step 1: Write the failing tests**

```csharp
static void ProcessMathTests()
{
    // 1 s elapsed, 4 cores => 4 s of CPU time available => 1 s of CPU time is 25%
    var prev = new Dictionary<int, RawProc> {
        [1] = new("chrome", 1, 0, 1_000_000_000),
        [2] = new("chrome", 2, 0, 2_000_000_000),
        [3] = new("Idle",   0, 0, 0),
    };
    var curr = new List<RawProc> {
        new("chrome.exe", 1, 10_000_000, 1_000_000_000),   // 1 s of CPU
        new("CHROME.exe", 2,  5_000_000, 2_000_000_000),   // 0.5 s of CPU
        new("Idle",       0, 40_000_000, 0),
    };

    var grouped = ProcessMath.Compute(prev, curr, 1.0, 4, groupByName: true);
    Check.Equal(1, grouped.Count, "chrome instances collapse into one entry, Idle excluded");
    Check.Equal("chrome", grouped[0].Name, "name keeps reported casing minus .exe");
    Check.Near(37.5, grouped[0].CpuPercent, 1e-6, "grouped cpu is the sum of instances");
    Check.Near(3.0, grouped[0].MemoryGb, 1e-6, "grouped memory is the sum of instances");

    var ungrouped = ProcessMath.Compute(prev, curr, 1.0, 4, groupByName: false);
    Check.Equal(2, ungrouped.Count, "ungrouped keeps one entry per pid");

    // Review Focus 2 — a process present now but absent before, and a recycled pid
    var newcomer = new List<RawProc> { new("fresh.exe", 9, 7_000_000, 0) };
    Check.Near(0.0, ProcessMath.Compute(prev, newcomer, 1.0, 4, true)[0].CpuPercent, 1e-6,
        "a process with no previous sample reports zero, not its lifetime total");
    var recycled = new List<RawProc> { new("chrome.exe", 1, 0, 1_000_000_000) };   // counter went backwards
    Check.Near(0.0, ProcessMath.Compute(prev, recycled, 1.0, 4, true)[0].CpuPercent, 1e-6,
        "a backwards counter reports zero, never a negative percent");
    Check.Equal(0, ProcessMath.Compute(prev, new List<RawProc>(), 1.0, 4, true).Count,
        "every process gone yields an empty list, not an exception");
    Check.Equal(0, ProcessMath.Compute(prev, curr, 0.0, 4, true).Count,
        "zero elapsed yields an empty list, not a division by zero");

    // smoothing and ordering
    var first  = new List<ProcUsage> { new("a", 100, 1), new("b", 0, 1) };
    var second = new List<ProcUsage> { new("a", 0, 1),   new("b", 100, 1) };
    var smoothed = ProcessMath.Smooth(first, second, 0.3);
    Check.Near(70.0, smoothed.Single(p => p.Name == "a").CpuPercent, 1e-6, "ema keeps 70% of the old value");
    Check.Near(30.0, smoothed.Single(p => p.Name == "b").CpuPercent, 1e-6, "ema takes 30% of the new value");
    Check.Equal("a", ProcessMath.Top(smoothed, 1, byCpu: true)[0].Name,
        "ordering follows the smoothed value, so the list does not jump on one spike");
    Check.Equal(2, ProcessMath.Top(smoothed, 5, byCpu: true).Count, "top caps at what exists");
}

static void ProcessSamplerLiveTests()
{
    var sampler = new ProcessSampler();
    var raw = sampler.Enumerate();
    Check.That(raw.Count > 10, "the live process table has plausible size");
    Check.That(raw.Any(p => p.Pid == Environment.ProcessId), "the live table contains this very process");
    Check.That(raw.All(p => p.Name.Length > 0), "every entry has a name");

    var cfg = new Config();
    sampler.Sample(cfg);
    Thread.Sleep(300);
    var (cpu, mem) = sampler.Sample(cfg);
    Check.Equal(cfg.TopCount, mem.Count, "memory top honours topCount on a real machine");
    Check.That(cpu.All(p => p.CpuPercent is >= 0 and <= 100), "live cpu percentages are in range");
    Check.That(mem.SequenceEqual(mem.OrderByDescending(p => p.MemoryGb)), "memory top is sorted descending");
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: FAIL — `ProcessMath` does not exist.

- [ ] **Step 3: Implement `ProcessSampler.cs`**

`Enumerate` calls `NtQuerySystemInformation(SystemProcessInformation = 5, …)` once, growing the buffer while it returns `STATUS_INFO_LENGTH_MISMATCH`, then walks the entries by `NextEntryOffset` until the offset is 0, reading `ImageName` (UNICODE_STRING), `UniqueProcessId`, `KernelTime`, `UserTime`, `WorkingSetSize`. CPU time is `KernelTime + UserTime` in 100 ns units.

```
cpuPercent = Δcpu100ns / (elapsedSeconds * 10_000_000 * logicalCores) * 100
```

Strip a trailing `.exe` case-insensitively for the display name; group with `StringComparer.OrdinalIgnoreCase` and keep the first spelling seen. Drop `Idle`. Clamp each percent to 0–100.

`Sample` keeps the previous `RawProc` dictionary keyed by pid plus the previous smoothed list and a timestamp, and returns `Top(…, byCpu: true)` and `Top(…, byCpu: false)`.

On failure `Enumerate` returns an empty list and logs once — there is no second code path. Mark it:

```csharp
// ponytail: no fallback to Process.GetProcesses(); this call has been stable since NT 4
// and a second enumeration path would cost more than it protects. Upgrade path: add the
// fallback only if a real machine is observed returning an error here.
```

- [ ] **Step 4: Run to verify it passes**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: PASS, exit 0.

- [ ] **Step 5: Commit**

```bash
git add src/VitalsCPU/Metrics/ProcessSampler.cs src/VitalsCPU/SelfCheck.cs
git commit -m "feat: per-process cpu and memory sampling with grouping and smoothing"
```

---

### Task 5: Temperature sensor

**Files:**
- Create: `src/VitalsCPU/Metrics/TemperatureSensor.cs`
- Modify: `src/VitalsCPU/VitalsCPU.csproj`, `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: `Check` (Task 1).
- Produces: `static class SensorPick` with `int Choose(IReadOnlyList<(string Name, double Value)> sensors)`; `sealed class TemperatureSensor : IDisposable` with `static bool IsElevated`, `bool Available`, `double? Read()`, `string? UnavailableReason`.

- [ ] **Step 1: Write the failing tests**

```csharp
static void SensorPickTests()
{
    Check.Equal(-1, SensorPick.Choose(Array.Empty<(string, double)>()), "no sensors yields -1");

    var all = new[] { ("Core #1", 50.0), ("CPU Package", 61.0), ("Tctl/Tdie", 58.0) };
    Check.Equal(1, SensorPick.Choose(all), "Package wins");

    var amd = new[] { ("Core #1", 50.0), ("Tctl/Tdie", 58.0), ("Core #2", 70.0) };
    Check.Equal(1, SensorPick.Choose(amd), "Tctl/Tdie wins when there is no Package");

    var cores = new[] { ("Core #1", 50.0), ("Core #2", 70.0), ("Core #3", 61.0) };
    Check.Equal(1, SensorPick.Choose(cores), "hottest core wins when nothing else is available");

    Check.Equal(0, SensorPick.Choose(new[] { ("cpu package", 44.0), ("Core #1", 80.0) }),
        "matching ignores case");
}

static void TemperatureSensorTests()
{
    // Review Focus 3 — construction must never throw, whatever the driver does
    using var sensor = new TemperatureSensor();
    var reading = sensor.Read();
    if (sensor.Available)
    {
        Check.That(reading is > 0 and < 150, $"a plausible temperature, got {reading}");
        Check.That(sensor.UnavailableReason is null, "an available sensor has no reason text");
    }
    else
    {
        Check.That(reading is null, "an unavailable sensor reads null, not zero");
        Check.That(!string.IsNullOrWhiteSpace(sensor.UnavailableReason), "unavailable explains itself");
        Check.That(sensor.Read() is null, "an unavailable sensor stays null on re-read");
    }
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: FAIL — `SensorPick` does not exist.

- [ ] **Step 3: Add the package and implement `TemperatureSensor.cs`**

`dotnet add src/VitalsCPU package LibreHardwareMonitorLib`.

`Choose` prefers a name containing `package`, then one containing `tctl` or `tdie`, then the highest-valued name containing `core`; comparisons are `OrdinalIgnoreCase`. Returns `-1` for an empty or unmatched list.

The constructor wraps `new Computer { IsCpuEnabled = true }` and `Open()` in try/catch, resolves the sensor index once via `Choose` over the CPU hardware's `SensorType.Temperature` sensors, and caches the `ISensor`. Any exception, or `Choose` returning `-1`, sets `Available = false` and `UnavailableReason` and is logged once. `Read()` returns `null` forever once unavailable and never throws. `IsElevated` is `new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)`, used only to word `UnavailableReason`.

- [ ] **Step 4: Run to verify it passes**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: PASS, exit 0. Note in the commit message which branch ran — elevated or not.

- [ ] **Step 5: Commit**

```bash
git add src/VitalsCPU/Metrics/TemperatureSensor.cs src/VitalsCPU/VitalsCPU.csproj src/VitalsCPU/SelfCheck.cs
git commit -m "feat: cpu temperature via LibreHardwareMonitor, degrading when unavailable"
```

---

### Task 6: Sample log — JSONL, rollup, rotation, retention

**Files:**
- Create: `src/VitalsCPU/Logging/SampleLog.cs`
- Modify: `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: `Snapshot`, `ProcUsage`, `Config` (Task 2).
- Produces:
  - `readonly record struct LogHeader(double TotalGb, int Cores, string Tz, string AppVersion)`
  - `sealed record LogWindow(DateTimeOffset Start, double CpuAvg, double CpuMax, double MemAvg, double MemMax, double MemUsedGbMax, double? TempAvg, double? TempMax, IReadOnlyList<ProcUsage> CpuTop, IReadOnlyList<ProcUsage> MemTop)`
  - `static class Rollup` with `LogWindow Aggregate(IReadOnlyList<Snapshot> samples)` and `string ToJsonLine(LogWindow w)`
  - `sealed class SampleLog` with `SampleLog(string directory, Config config)`, `void Add(Snapshot s)`, `void Flush()`, `static int PurgeOlderThan(string directory, int days, DateTimeOffset now)`

- [ ] **Step 1: Write the failing tests**

```csharp
static void RollupTests()
{
    var t0 = new DateTimeOffset(2026, 11, 28, 14, 3, 15, TimeSpan.FromHours(-3));
    Snapshot S(int sec, double cpu, double memPct, double usedGb, double? temp, double chromeCpu) =>
        new(t0.AddSeconds(sec), cpu, memPct, usedGb, 31.9, temp,
            new[] { new ProcUsage("chrome", chromeCpu, 4.2) },
            new[] { new ProcUsage("chrome", chromeCpu, 4.2) });

    var w = Rollup.Aggregate(new[] { S(0, 10, 40, 13.0, 50, 10), S(1, 30, 42, 13.4, 70, 20) });
    Check.Equal(t0, w.Start, "the window is stamped with its first sample");
    Check.Near(20.0, w.CpuAvg, 1e-6, "cpu average");
    Check.Near(30.0, w.CpuMax, 1e-6, "cpu max");
    Check.Near(13.4, w.MemUsedGbMax, 1e-6, "usedGb is the window max, not its average");
    Check.Near(60.0, w.TempAvg!.Value, 1e-6, "temp average");
    Check.Near(15.0, w.CpuTop[0].CpuPercent, 1e-6, "process percentages are averaged over the window");

    // a snapshot with no cpu reading (the very first one) must not poison the window
    var partial = Rollup.Aggregate(new[] { S(0, 0, 40, 13.0, null, 5) with { CpuPercent = null }, S(1, 20, 40, 13.0, null, 5) });
    Check.Near(20.0, partial.CpuAvg, 1e-6, "null cpu readings are skipped, not counted as zero");
    Check.That(partial.TempAvg is null, "a window with no temperature reports null");
    Check.That(Rollup.ToJsonLine(w).Contains("\"cpuTop\""), "the json line carries the top lists");
    Check.That(!Rollup.ToJsonLine(w).Contains('\n'), "a json line is exactly one line");
}

static void SampleLogTests()
{
    var dir = Path.Combine(Path.GetTempPath(), "vitalscpu-selfcheck-logs");
    if (Directory.Exists(dir)) Directory.Delete(dir, true);
    Directory.CreateDirectory(dir);

    var cfg = new Config { Logging = new LoggingOptions { RollupSeconds = 2 } };
    var log = new SampleLog(dir, cfg);
    var t0 = DateTimeOffset.Now;
    for (var i = 0; i < 5; i++)
        log.Add(new Snapshot(t0.AddSeconds(i), 10, 40, 13, 31.9, null,
            Array.Empty<ProcUsage>(), Array.Empty<ProcUsage>()));
    log.Flush();

    var file = Directory.GetFiles(dir, "samples-*.jsonl").Single();
    var lines = File.ReadAllLines(file);
    Check.That(lines[0].Contains("\"h\":1"), "the first line of the file is the header record");
    Check.That(lines[0].Contains("\"totalGb\""), "the header carries total RAM so the digest can convert");
    Check.That(lines[0].Contains("\"cores\""), "the header carries the core count");
    Check.Equal(3, lines.Length - 1, "five samples at a 2 s window produce two closed windows plus the flushed one");
    Check.That(lines[1].StartsWith("{\"t\":"), "sample lines start with their timestamp");

    // retention
    var old = Path.Combine(dir, "samples-2020-01-01.jsonl");
    File.WriteAllText(old, "{}");
    File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-90));
    Check.Equal(1, SampleLog.PurgeOlderThan(dir, 30, DateTimeOffset.Now), "one stale file removed");
    Check.That(!File.Exists(old), "the stale file is gone");
    Check.That(File.Exists(file), "today's file survived");

    // Review Focus adjacent — an unwritable directory must not take the app down
    var blocked = new SampleLog(Path.Combine(dir, "nul", "impossible"), cfg);
    blocked.Add(new Snapshot(t0, 10, 40, 13, 31.9, null, Array.Empty<ProcUsage>(), Array.Empty<ProcUsage>()));
    blocked.Flush();
    Check.That(true, "an unwritable log directory is swallowed, not thrown");
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: FAIL — `Rollup` does not exist.

- [ ] **Step 3: Implement `SampleLog.cs`**

`Aggregate` averages and maxes over the window, skipping `null` CPU and temperature readings rather than treating them as zero, and averages each named process's percentage across the samples it appears in. `ToJsonLine` writes the compact shape from spec §10.1 with top **5** entries (display uses `topCount`, the log does not).

`Add` buffers snapshots and closes a window when `rollupSeconds` have elapsed since its first sample: append the line, flush the stream. The header is written whenever a file is created, including after a day rotation; the file name is `samples-{local date}.jsonl`. Crossing local midnight closes the current window, starts a new file, and runs `PurgeOlderThan`. Every file operation is wrapped so a write failure logs once and is otherwise swallowed — the overlay keeps running.

- [ ] **Step 4: Run to verify it passes**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: PASS, exit 0.

- [ ] **Step 5: Commit**

```bash
git add src/VitalsCPU/Logging/SampleLog.cs src/VitalsCPU/SelfCheck.cs
git commit -m "feat: jsonl sample log with rollup, rotation and retention"
```

---

### Task 7: Daily digest

The log's whole reason to exist. This task owns the 4 KB anti-goal.

**Files:**
- Create: `src/VitalsCPU/Logging/DailyDigest.cs`
- Modify: `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: `LogHeader`, `Rollup.ToJsonLine` output shape (Task 6).
- Produces: `static class DailyDigest` with `string Build(IEnumerable<string> jsonlLines, DateOnly day)` and `string WriteFor(string logDirectory, DateOnly day)`.

- [ ] **Step 1: Write the failing tests**

```csharp
static void DailyDigestTests()
{
    var day = new DateOnly(2026, 11, 28);
    var header = "{\"h\":1,\"totalGb\":31.9,\"cores\":16,\"tz\":\"-03:00\",\"app\":\"0.1.0\"}";
    string W(int minute, double cpuAvg, double cpuMax, double chromeCpu) =>
        $"{{\"t\":\"2026-11-28T{10 + minute / 60:00}:{minute % 60:00}:00-03:00\"," +
        $"\"cpu\":{{\"avg\":{cpuAvg},\"max\":{cpuMax}}},\"mem\":{{\"avg\":40,\"max\":42,\"usedGb\":13.4}}," +
        $"\"temp\":{{\"avg\":58,\"max\":71}}," +
        $"\"cpuTop\":[[\"chrome\",{chromeCpu}],[\"Code\",5]],\"memTop\":[[\"chrome\",4.2],[\"Code\",1.8]]}}";

    // four 15 s windows = 60 s of coverage; chrome holds 25% throughout => 15 cpu-seconds
    var lines = new[] { header, W(0, 25, 30, 25), W(1, 25, 30, 25), W(2, 25, 30, 25), W(3, 25, 90, 25) };
    var md = DailyDigest.Build(lines, day);

    Check.That(md.Contains("2026-11-28"), "the digest names its day");
    Check.That(md.Contains("1.0 min") || md.Contains("1 min"), "coverage is reported in measured time, not wall clock");
    Check.That(md.Contains("31.9"), "total RAM from the header reaches the digest");
    Check.That(md.Contains("chrome"), "the top table names the heaviest process");
    Check.That(md.Contains("15"), "chrome's 25% across 60 s is reported as 15 cpu-seconds");
    Check.That(md.Contains("90"), "the worst spike of the day is listed");
    Check.That(md.IndexOf("chrome", StringComparison.Ordinal) < md.IndexOf("Code", StringComparison.Ordinal),
        "the table is ordered by consumption, heaviest first");
    Check.That(md.Contains('|'), "the tables are markdown tables");

    // Review Focus 4 — a truncated line must not cost the whole day
    var torn = new[] { header, W(0, 25, 30, 25), "{\"t\":\"2026-11-28T10:01:00-03:00\",\"cpu\":{\"av" };
    var recovered = DailyDigest.Build(torn, day);
    Check.That(recovered.Contains("chrome"), "a truncated final line is skipped and the day still summarises");

    Check.That(DailyDigest.Build(new[] { header }, day).Contains("no samples"),
        "a day with only a header says so instead of printing empty tables");

    // the 4 KB ceiling, on a full day with far more processes than a real one
    var names = Enumerable.Range(0, 40).Select(i => $"process{i}").ToArray();
    var fullDay = new List<string> { header };
    for (var i = 0; i < 5760; i++)
    {
        var tops = string.Join(",", names.Take(5).Select((n, k) => $"[\"{names[(i + k) % 40]}\",{20 - k}]"));
        fullDay.Add($"{{\"t\":\"2026-11-28T{i * 15 / 3600 % 24:00}:{i * 15 / 60 % 60:00}:{i * 15 % 60:00}-03:00\"," +
            $"\"cpu\":{{\"avg\":30,\"max\":{40 + i % 50}}},\"mem\":{{\"avg\":40,\"max\":42,\"usedGb\":13.4}}," +
            $"\"temp\":{{\"avg\":58,\"max\":71}},\"cpuTop\":[{tops}],\"memTop\":[{tops}]}}");
    }
    var size = System.Text.Encoding.UTF8.GetByteCount(DailyDigest.Build(fullDay, day));
    Check.That(size <= 4096, $"a full 24 h day with 40 processes digests to {size} bytes, within the 4 KB ceiling");
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: FAIL — `DailyDigest` does not exist.

- [ ] **Step 3: Implement `DailyDigest.cs`**

Parse each line with `JsonDocument`; skip any line that fails to parse or lacks `t`. Read `totalGb` / `cores` from the header line when present.

Derived values:
- **coverage** = `windowCount × rollupSeconds` inferred from the median gap between consecutive `t` values; report in minutes.
- **cpu-seconds** for a process = `Σ (percent/100 × windowSeconds × cores)`.
- **p95** over the per-window `cpu.avg` values, nearest-rank.
- **spikes** = the 5 windows with the highest `cpu.max`, each with its hour and the leading process in that window.

Emit, in order: a one-line header declaring units so the file needs no explaining prompt; coverage; totals (CPU avg/p95/max, memory avg/max/peak GB, temperature avg/max or `unavailable`); a top-12 table by cpu-seconds with columns processo / cpu-s / % of measured total / peak % / minutes present; a top-12 table by memory with peak GB / average GB; the five spikes. The 12-row cap and short column headers are what keep the output under 4 KB — if the size assert fails, cut rows, never columns.

`WriteFor` reads `samples-{day}.jsonl` from the directory and writes `daily-{day}.md` beside it, returning the path.

- [ ] **Step 4: Run to verify it passes**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: PASS, exit 0.

- [ ] **Step 5: Commit**

```bash
git add src/VitalsCPU/Logging/DailyDigest.cs src/VitalsCPU/SelfCheck.cs
git commit -m "feat: daily markdown digest under 4kb"
```

---

### Task 8: Overlay window and Win32 interop

**Files:**
- Create: `src/VitalsCPU/OverlayWindow.xaml`, `src/VitalsCPU/OverlayWindow.xaml.cs`, `src/VitalsCPU/Interop/WindowChrome.cs`, `src/VitalsCPU/Placement.cs`
- Modify: `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: `Config` (Task 2).
- Produces:
  - `static class Placement` with `(double Left, double Top) Compute(Rectangle workingArea, double width, double height, string corner, int offsetX, int offsetY)` and `Rectangle ResolveMonitor(int index)`
  - `static class WindowChrome` with `void MakeClickThrough(IntPtr hwnd)`, `void ApplyAcrylic(IntPtr hwnd, byte tintAlpha)`, `void RoundCorners(IntPtr hwnd)`
  - `sealed partial class OverlayWindow : Window` with `void Apply(Config config)` and `void Update(Snapshot snapshot)`

- [ ] **Step 1: Write the failing tests**

```csharp
static void PlacementTests()
{
    var area = new System.Drawing.Rectangle(0, 0, 1920, 1040);   // 1080 minus a taskbar

    Check.Equal((16.0, 16.0), Placement.Compute(area, 200, 128, "topLeft", 16, 16), "top left");
    Check.Equal((1704.0, 16.0), Placement.Compute(area, 200, 128, "topRight", 16, 16), "top right");
    Check.Equal((16.0, 896.0), Placement.Compute(area, 200, 128, "bottomLeft", 16, 16), "bottom left");
    Check.Equal((1704.0, 896.0), Placement.Compute(area, 200, 128, "bottomRight", 16, 16), "bottom right");
    Check.Equal((860.0, 16.0), Placement.Compute(area, 200, 128, "top", 16, 16), "top is horizontally centred");

    var offset = new System.Drawing.Rectangle(-1920, 200, 1920, 1040);   // a monitor left of primary
    Check.Equal((-1904.0, 216.0), Placement.Compute(offset, 200, 128, "topLeft", 16, 16),
        "placement is relative to the monitor, not the desktop origin");

    // Review Focus 5 — a window wider than the screen, and offsets that would push it off
    var tiny = new System.Drawing.Rectangle(0, 0, 100, 100);
    var (l, t) = Placement.Compute(tiny, 420, 22, "topRight", 16, 16);
    Check.That(l >= tiny.Left && t >= tiny.Top, "a window too wide for the screen is clamped into view");

    // Review Focus 5 — a monitor index that does not exist
    var resolved = Placement.ResolveMonitor(99);
    Check.Equal(System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea, resolved,
        "an absent monitor falls back to primary instead of placing the overlay off-screen");
    Check.That(Placement.ResolveMonitor(0).Width > 0, "monitor zero resolves to something real");
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: FAIL — `Placement` does not exist.

- [ ] **Step 3: Implement placement, interop and the window**

`Placement.Compute` resolves the corner against the working area, applies the offsets inward, then clamps so the window never starts outside the area. `ResolveMonitor` indexes `Screen.AllScreens` and falls back to `Screen.PrimaryScreen.WorkingArea`.

`OverlayWindow.xaml`: `WindowStyle="None"`, `AllowsTransparency="False"`, `ResizeMode="NoResize"`, `ShowInTaskbar="False"`, `Topmost="True"`, `SizeToContent="WidthAndHeight"`, a named root `Grid` whose `Opacity` the config drives, and a `ContentControl` whose template is swapped by layout.

`WindowChrome` runs on the `SourceInitialized` handle:
- `MakeClickThrough` ORs `WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` into `GWL_EXSTYLE`.
- `ApplyAcrylic` calls `SetWindowCompositionAttribute` with `ACCENT_ENABLE_ACRYLICBLURBEHIND` and `tintAlpha` in the high byte of `GradientColor`; on Windows 10 it falls back to `ACCENT_ENABLE_BLURBEHIND`, and on anything older it leaves a flat translucent brush in place.
- `RoundCorners` calls `DwmSetWindowAttribute(DWMWA_WINDOW_CORNER_PREFERENCE=33, DWMWCP_ROUND=2)` and ignores the failure on Windows 10.

`Apply(config)` is where the **two-pronged opacity** lives, and it is the one thing in this task most likely to be got wrong: `Window.Opacity` does nothing with `AllowsTransparency="False"`. Drive the root `Grid.Opacity` **and** pass `(byte)(config.Opacity * 255)` as the acrylic tint alpha. Changing only one leaves ghost numbers on opaque glass.

- [ ] **Step 4: Run to verify it passes**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: PASS, exit 0.

- [ ] **Step 5: Verify by hand — these cannot be asserted**

Run: `dotnet run --project src/VitalsCPU`
Confirm, and write the results in the commit message:
1. clicking where the overlay sits activates the window underneath it;
2. the overlay does not appear in Alt+Tab;
3. it never takes focus (the caret stays in whatever you were typing);
4. `opacity: 0.3` in config fades the glass *and* the numbers together;
5. dragging it between two monitors with different scaling keeps the text sharp;
6. `corner` and `monitor` changes land it where they claim.

- [ ] **Step 6: Commit**

```bash
git add src/VitalsCPU/OverlayWindow.xaml src/VitalsCPU/OverlayWindow.xaml.cs src/VitalsCPU/Interop/WindowChrome.cs src/VitalsCPU/Placement.cs src/VitalsCPU/SelfCheck.cs
git commit -m "feat: click-through acrylic overlay window with monitor placement"
```

---

### Task 9: The two layouts

**Files:**
- Create: `src/VitalsCPU/Views/CardLayout.xaml`, `src/VitalsCPU/Views/StripLayout.xaml`, `src/VitalsCPU/Views/Sparkline.cs`, `src/VitalsCPU/Views/OverlayViewModel.cs`
- Modify: `src/VitalsCPU/OverlayWindow.xaml.cs`, `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: `Snapshot`, `ProcUsage`, `Config` (Task 2); `OverlayWindow.Update` (Task 8).
- Produces: `sealed class OverlayViewModel : INotifyPropertyChanged` with constructor `OverlayViewModel(Config config)` and `void Apply(Snapshot snapshot)`, exposing `string Cpu`, `string Memory`, `string Temperature`, `bool CpuHot`, `bool MemoryHot`, `bool TemperatureHot`, `IReadOnlyList<ProcUsage> TopCpu`, `IReadOnlyList<ProcUsage> TopMemory`, `IReadOnlyList<double> CpuHistory`, and `static string Format(double? value, string unit)`; `sealed class Sparkline : FrameworkElement` with a `Values` dependency property.

- [ ] **Step 1: Write the failing tests**

```csharp
static void ViewModelTests()
{
    Check.Equal("—", OverlayViewModel.Format(null, "°C"), "an absent reading renders as an em dash, never zero");
    Check.Equal("23", OverlayViewModel.Format(23.4, "%"), "percentages render without decimals");
    Check.Equal("100", OverlayViewModel.Format(99.6, "%"), "rounding does not produce a three-and-a-half digit jitter");

    var vm = new OverlayViewModel(new Config { Thresholds = new Thresholds { Cpu = 85, Temperature = 80 } });
    vm.Apply(new Snapshot(DateTimeOffset.Now, 90, 40, 13, 31.9, 58,
        Array.Empty<ProcUsage>(), Array.Empty<ProcUsage>()));
    Check.That(vm.CpuHot, "cpu above its threshold is flagged hot");
    Check.That(!vm.TemperatureHot, "temperature below its threshold is not flagged");
    Check.That(!vm.MemoryHot, "memory below its threshold is not flagged");

    vm.Apply(new Snapshot(DateTimeOffset.Now, 10, 40, 13, 31.9, null,
        Array.Empty<ProcUsage>(), Array.Empty<ProcUsage>()));
    Check.That(!vm.CpuHot, "the hot flag clears when the value comes back down");
    Check.Equal("—", vm.Temperature, "a null temperature shows the dash");
    Check.That(!vm.TemperatureHot, "a null temperature is never hot");

    for (var i = 0; i < 100; i++)
        vm.Apply(new Snapshot(DateTimeOffset.Now, i, 40, 13, 31.9, null,
            Array.Empty<ProcUsage>(), Array.Empty<ProcUsage>()));
    Check.Equal(60, vm.CpuHistory.Count, "the sparkline ring holds 60 samples and no more");
    Check.Near(99.0, vm.CpuHistory[^1], 1e-9, "the newest sample is last");
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: FAIL — `OverlayViewModel` does not exist.

- [ ] **Step 3: Implement the view model, the sparkline and both layouts**

`OverlayViewModel.Apply(Snapshot)` formats the strings, sets the hot flags against `Thresholds` (a null reading is never hot), and pushes CPU into a 60-slot ring.

`Sparkline` is a `FrameworkElement` that draws one 1 px polyline from `Values` in `OnRender`, scaled to 0–100, at opacity 0.5. Not a chart control — one `StreamGeometry`.

Both layouts set `Typography.NumeralAlignment="Tabular"` on every numeric run, or the digits shift on each update. Values and labels follow spec §7.1 and §7.2: Segoe UI Variable for the big numbers, Cascadia Mono for labels and the top lists, labels at `0.15em` tracking, process names with `TextTrimming="CharacterEllipsis"`. The hot flags bind to a brush that resolves to `#E8A33D`; nothing else in either layout may use that colour.

`CardLayout` shows both top lists and three sparklines. `StripLayout` shows CPU top only and no sparkline. `OverlayWindow` picks the template from `config.Layout`.

- [ ] **Step 4: Run to verify it passes**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: PASS, exit 0.

- [ ] **Step 5: Verify both layouts by eye against the approved mockup**

Run: `dotnet run --project src/VitalsCPU` once per layout.
Reference: <https://claude.ai/code/artifact/0f705226-7194-4cba-b8c6-6d8291b4e52e>
Confirm: the card is near 196 × 128 px at 100 % DPI and the strip near 420 × 22 px; digits do not shift as values change; a process with a long name ellipsises instead of resizing the window; amber appears only on a crossed threshold.

- [ ] **Step 6: Commit**

```bash
git add src/VitalsCPU/Views src/VitalsCPU/OverlayWindow.xaml.cs src/VitalsCPU/SelfCheck.cs
git commit -m "feat: card and strip layouts"
```

---

### Task 10: Tray, wiring and startup

The task that turns the parts into a running program.

**Files:**
- Create: `src/VitalsCPU/Tray.cs`, `src/VitalsCPU/StartupRegistration.cs`, `src/VitalsCPU/Log.cs`
- Modify: `src/VitalsCPU/App.xaml.cs`, `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: everything from Tasks 2–9.
- Produces: `static class StartupRegistration` with `void Set(bool enabled, string exePath)` and `bool IsEnabled(string exePath)`; `static class Log` with `void Once(string key, string message)`, `void Error(string message, Exception? ex)` and `int Count(string key)` (how many times a once-key has been written — exists so the harness can prove the suppression works); `sealed class Tray : IDisposable`.

- [ ] **Step 1: Write the failing tests**

```csharp
static void StartupRegistrationTests()
{
    var fake = @"C:\nowhere\VitalsCPU-selfcheck.exe";
    StartupRegistration.Set(false, fake);
    Check.That(!StartupRegistration.IsEnabled(fake), "absent means disabled");
    StartupRegistration.Set(true, fake);
    Check.That(StartupRegistration.IsEnabled(fake), "enabling writes the HKCU Run value");
    StartupRegistration.Set(true, fake);
    Check.That(StartupRegistration.IsEnabled(fake), "enabling twice is idempotent");
    StartupRegistration.Set(false, fake);
    Check.That(!StartupRegistration.IsEnabled(fake), "disabling removes it");
}

static void LogOnceTests()
{
    var before = Log.Count("selfcheck-key");
    Log.Once("selfcheck-key", "first");
    Log.Once("selfcheck-key", "second");
    Check.Equal(before + 1, Log.Count("selfcheck-key"), "a once-key logs one time however often it is hit");
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: FAIL — `StartupRegistration` does not exist.

- [ ] **Step 3: Implement the wiring**

`Log` writes to `%LOCALAPPDATA%\VitalsCPU\vitalscpu.log`, truncating the file when it passes 1 MB, and keeps a `HashSet<string>` of once-keys so a failing sensor cannot fill the disk one line per second.

`StartupRegistration` writes the value `VitalsCPU` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. No scheduled task, no admin.

`App.xaml.cs` after the `--selfcheck` branch: acquire a named `Mutex` and exit immediately if it is already held; load the config; build samplers, window and `SampleLog`; start a `DispatcherTimer` at `sampleIntervalMs` and a second at 2000 ms for temperature; each tick assembles a `Snapshot`, calls `window.Update` and `log.Add`. `PurgeOlderThan` runs once at startup. On exit: `log.Flush()`, dispose the sensor and the tray.

`Tray` owns a `NotifyIcon` with the spec §11 menu: Show/Hide, Layout, Opacity (25/50/75/100), Corner, Monitor, Interval, Modules, Open config.json, Open logs folder, Build today's digest, Start with Windows, Exit. Every change goes through `ConfigStore.Save` and the same reload path a hand edit takes, so there is one way for config to reach the UI. A `FileSystemWatcher` on the config file reloads on a 300 ms debounce. **Hiding the window must not stop logging** — hide is a window operation; `logging.enabled` is the only off switch.

- [ ] **Step 4: Run to verify it passes**

Run: `dotnet run --project src/VitalsCPU -- --selfcheck`
Expected: PASS, exit 0.

- [ ] **Step 5: Verify the live loop by hand**

Run: `dotnet run --project src/VitalsCPU`
Confirm: launching a second instance exits without a second overlay; every menu item does what it says; hand-editing `config.json` moves the overlay within about a second; hiding the overlay keeps `samples-*.jsonl` growing; "Build today's digest" produces a `daily-*.md` you can read; opening a browser makes it climb the CPU list within a few seconds and the list does not flicker between neighbours.

- [ ] **Step 6: Commit**

```bash
git add src/VitalsCPU/Tray.cs src/VitalsCPU/StartupRegistration.cs src/VitalsCPU/Log.cs src/VitalsCPU/App.xaml.cs src/VitalsCPU/SelfCheck.cs
git commit -m "feat: tray menu, config hot reload and the sampling loop"
```

---

### Task 11: Measure the budget, then ship it

The performance numbers in the README must be measured, not asserted from the design doc.

**Files:**
- Create: `README.md`, `.github/workflows/build.yml`
- Modify: `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: everything.
- Produces: nothing downstream.

- [ ] **Step 1: Write the failing test**

```csharp
static void SampleCostTests()
{
    var cfg = new Config();
    var system = new SystemSampler();
    var processes = new ProcessSampler();
    system.SampleCpuPercent();
    processes.Sample(cfg);                       // prime both deltas
    Thread.Sleep(200);

    var sw = System.Diagnostics.Stopwatch.StartNew();
    for (var i = 0; i < 20; i++) { system.SampleCpuPercent(); system.ReadMemory(); processes.Sample(cfg); }
    var perSample = sw.Elapsed.TotalMilliseconds / 20;
    Check.That(perSample <= 5.0, $"a full sample costs {perSample:F2} ms, budget is 5 ms");
}
```

- [ ] **Step 2: Run it and record the real number**

Run: `dotnet run --project src/VitalsCPU -c Release -- --selfcheck`
If it exceeds 5 ms, fix the sampler before continuing — do not relax the budget. Note the measured figure.

- [ ] **Step 3: Measure working set and self CPU over 10 minutes**

```powershell
dotnet publish src/VitalsCPU -c Release -r win-x64 --self-contained -o publish
./publish/VitalsCPU.exe
# after 10 minutes of normal use:
Get-Process VitalsCPU | Select-Object WorkingSet64, CPU
```
Working set must be ≤ 80 MB and `CPU` seconds ≤ 3 s over 600 s (0.5 %). Record both.

- [ ] **Step 4: Write the README with the measured numbers**

In English. Screenshot of both layouts; what it does; portable-zip install; the config reference; **a prominent section on why temperature may show `—`** (kernel driver, administrator, HVCI, anti-cheat) written so a reader understands it is a Windows limitation and not a bug; the log format and the daily digest, including that the digest is meant to be pasted into a chat with an AI; the measured performance numbers from steps 2–3 as measurements with the machine they came from, not as promises; MIT licence and the `LibreHardwareMonitorLib` MPL-2.0 attribution; and a known-limitations list carrying both honest ones — exclusive-fullscreen games cover any overlay, and another always-on-top window can end up above this one (spec §9 leaves that unfixed on purpose rather than adding a timer that re-asserts topmost).

- [ ] **Step 5: Add CI and verify it passes**

`.github/workflows/build.yml` on `windows-latest`: checkout, setup-dotnet 10, `dotnet build -c Release`, run `--selfcheck` and fail the job on a non-zero exit, `dotnet publish -c Release -r win-x64 --self-contained`, upload the artifact; on a `v*.*.*` tag, zip the publish folder and attach it to the release.

Run: `git push` and confirm the run is green.

- [ ] **Step 6: Commit and tag**

```bash
git add README.md .github/workflows/build.yml src/VitalsCPU/SelfCheck.cs
git commit -m "docs: readme with measured performance, ci and release workflow"
git tag v0.1.0
```

---

## Notes for whoever implements this

- `smoothingAlpha`, the three thresholds and `sampleIntervalMs` are calibration knobs. The defaults are an informed guess and will probably want changing once you watch it run for a day. Keeping them configurable is the requirement; the defaults being right is not.
- Sensor naming varies by CPU vendor. The order in Task 5 is a starting point, not the truth — if your CPU exposes something the three rules miss, add a rule rather than hard-coding your own chip.
- The tray icon is yours to design.
