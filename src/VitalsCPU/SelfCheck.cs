using System.Text;
using VitalsCPU.Interop;
using VitalsCPU.Logging;
using VitalsCPU.Metrics;
using VitalsCPU.Views;

namespace VitalsCPU;

/// <summary>
/// Assertion harness for <c>VitalsCPU.exe --selfcheck</c>. There is no test framework on
/// purpose: the checks run inside the shipped executable, so CI needs one command and no
/// extra dependency.
/// </summary>
internal static class Check
{
    private static int _passed;
    private static int _failed;

    internal static void That(bool ok, string label)
    {
        if (ok)
        {
            _passed++;
            return;
        }

        _failed++;
        Console.WriteLine($"FAIL {label}");
    }

    internal static void Equal<T>(T expected, T actual, string label)
    {
        if (EqualityComparer<T>.Default.Equals(expected, actual))
        {
            _passed++;
            return;
        }

        _failed++;
        Console.WriteLine($"FAIL {label} — expected {Describe(expected)}, got {Describe(actual)}");
    }

    internal static void Near(double expected, double actual, double tolerance, string label)
    {
        if (Math.Abs(expected - actual) <= tolerance)
        {
            _passed++;
            return;
        }

        _failed++;
        Console.WriteLine(
            $"FAIL {label} — expected {expected}, got {actual} (tolerance {tolerance})");
    }

    internal static int Run(params Action[] tests)
    {
        foreach (var test in tests)
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine($"FAIL {test.Method.Name} threw {ex.GetType().Name}: {ex.Message}");
            }
        }

        Console.WriteLine(_failed == 0
            ? $"{_passed} checks passed"
            : $"{_passed} passed, {_failed} FAILED");

        return _failed == 0 ? 0 : 1;
    }

    private static string Describe<T>(T value) => value?.ToString() ?? "null";
}

internal static class SelfCheck
{
    internal static int RunAll() => Check.Run(
        HarnessSanity,
        ConfigTests,
        CpuMathTests,
        MemoryTests,
        ProcessMathTests,
        ProcessSamplerLiveTests,
        LogOnceTests,
        AppIconTests,
        StartMenuShortcutTests,
        SensorPickTests,
        AcpiPickTests,
        SteadyReadingTests,
        TemperatureSensorTests,
        RollupTests,
        SampleLogTests,
        DailyDigestTests,
        PlacementTests,
        NearestCornerTests,
        ViewModelTests,
        HitTestTests,
        SettingsWindowTests,
        StartupRegistrationTests,
        SampleCostTests);

    private static void HarnessSanity()
    {
        Check.Equal(2, 1 + 1, "arithmetic");
        Check.Near(0.3, 0.1 + 0.2, 1e-9, "float tolerance");
    }

    private static void ConfigTests()
    {
        // defaults
        Check.Equal("card", new Config().Layout, "default layout");
        Check.Near(0.85, new Config().Opacity, 1e-9, "default opacity");
        Check.Equal(15, new Config().Logging.RollupSeconds, "default rollup");

        // Normalize clamps and falls back
        Check.Near(1.0, ConfigStore.Normalize(new Config { Opacity = 4.0 }).Opacity, 1e-9,
            "opacity clamped high");
        Check.Near(0.1, ConfigStore.Normalize(new Config { Opacity = -1 }).Opacity, 1e-9,
            "opacity clamped low");
        Check.Equal("card", ConfigStore.Normalize(new Config { Layout = "hologram" }).Layout,
            "unknown layout falls back");
        Check.Equal("topRight", ConfigStore.Normalize(new Config { Corner = "middle" }).Corner,
            "unknown corner falls back");
        Check.Equal(250, ConfigStore.Normalize(new Config { SampleIntervalMs = 5 }).SampleIntervalMs,
            "interval floor");
        Check.Equal(10, ConfigStore.Normalize(new Config { TopCount = 99 }).TopCount,
            "topCount ceiling");

        // round trip
        var tmp = Path.Combine(Path.GetTempPath(), "vitalscpu-selfcheck", "config.json");
        var original = new Config { Layout = "strip", Opacity = 0.4, TopCount = 5 };
        ConfigStore.SaveTo(tmp, original);
        Check.Equal("strip", ConfigStore.LoadFrom(tmp).Layout, "round trip layout");
        Check.Equal(5, ConfigStore.LoadFrom(tmp).TopCount, "round trip topCount");

        // Review Focus 1 — corrupt and absent files both yield defaults, never throw
        File.WriteAllText(tmp, "{ this is not json");
        Check.Equal("card", ConfigStore.LoadFrom(tmp).Layout,
            "corrupt json falls back to defaults");
        File.WriteAllText(tmp, "{\"opacity\": \"not a number\"}");
        Check.Near(0.85, ConfigStore.LoadFrom(tmp).Opacity, 1e-9,
            "wrong-typed value falls back");
        File.Delete(tmp);
        Check.Equal("card", ConfigStore.LoadFrom(tmp).Layout, "missing file yields defaults");

        // scale
        Check.Near(1.0, ConfigStore.ScaleFactor("normal"), 1e-9, "normal is unscaled");
        Check.Near(0.85, ConfigStore.ScaleFactor("compact"), 1e-9, "compact");
        Check.Near(1.25, ConfigStore.ScaleFactor("large"), 1e-9, "large");
        Check.Near(1.0, ConfigStore.ScaleFactor("enormous"), 1e-9,
            "an unknown scale renders at 1x, never 0x");
        Check.Equal("normal", new Config().Scale, "default scale");
        Check.Equal("normal", ConfigStore.Normalize(new Config { Scale = "enormous" }).Scale,
            "unknown scale falls back");
        Check.Equal("compact", ConfigStore.Normalize(new Config { Scale = "COMPACT" }).Scale,
            "scale matching ignores case");

        // Click-through is off by default: a plain click-drag moves the widget from anywhere,
        // which is what it costs to not need a modifier. Turning it on restores the overlay
        // that clicks fall through, and drags then come from the top band or Alt.
        Check.That(!new Config().ClickThrough, "clicks do not pass through by default");
        Check.That(ConfigStore.Normalize(new Config { ClickThrough = true }).ClickThrough,
            "the setting survives normalisation");
    }

    private static void CpuMathTests()
    {
        var a = new SystemTimes(1000, 1000, 0);
        Check.That(CpuMath.Percent(null, a) is null, "first sample has no delta");

        // kernel includes idle: total = kernel + user, busy = total - idle
        var b = new SystemTimes(1500, 2000, 0);            // +500 idle of +1000 total => 50%
        Check.Near(50.0, CpuMath.Percent(a, b)!.Value, 1e-6, "half busy");

        var idleOnly = new SystemTimes(2000, 2500, 0);     // +500 idle of +500 total => 0%
        Check.Near(0.0, CpuMath.Percent(b, idleOnly)!.Value, 1e-6, "fully idle");

        // idle unchanged at 1500, so +0 idle out of +1000 total => 100%
        var busyOnly = new SystemTimes(1500, 2500, 500);
        Check.Near(100.0, CpuMath.Percent(b, busyOnly)!.Value, 1e-6, "fully busy");

        Check.That(CpuMath.Percent(a, a) is null,
            "zero elapsed yields no value, not a division by zero");

        var wrapped = new SystemTimes(0, 0, 0);            // counters moved backwards
        Check.That(CpuMath.Percent(b, wrapped) is null, "backwards counters yield no value");

        var p = CpuMath.Percent(a, new SystemTimes(1000, 2000, 500));
        Check.That(p!.Value is >= 0 and <= 100, "result stays inside 0..100");
    }

    private static void MemoryTests()
    {
        var (used, total, percent) = new SystemSampler().ReadMemory();
        Check.That(total > 0.5, "total RAM is plausible");
        Check.That(used > 0 && used < total, "used RAM is between zero and total");
        Check.Near(used / total * 100.0, percent, 0.5, "percent agrees with used/total");
    }

    private static void ProcessMathTests()
    {
        const ulong oneGib = 1_073_741_824;
        const ulong twoGib = 2_147_483_648;

        // 1 s elapsed, 4 cores => 4 s of CPU time available => 1 s of CPU time is 25%
        var prev = new Dictionary<int, RawProc>
        {
            [1] = new("chrome", 1, 5_000_000, oneGib),
            [2] = new("chrome", 2, 5_000_000, twoGib),
            [0] = new("Idle", 0, 0, 0),
        };
        var curr = new List<RawProc>
        {
            new("chrome.exe", 1, 15_000_000, oneGib),   // +1 s of CPU  => 25%
            new("CHROME.exe", 2, 10_000_000, twoGib),   // +0.5 s       => 12.5%
            new("Idle", 0, 40_000_000, 0),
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

        var recycled = new List<RawProc> { new("chrome.exe", 1, 1_000_000, oneGib) };
        Check.Near(0.0, ProcessMath.Compute(prev, recycled, 1.0, 4, true)[0].CpuPercent, 1e-6,
            "a backwards counter reports zero, never a negative percent");

        Check.Equal(0, ProcessMath.Compute(prev, new List<RawProc>(), 1.0, 4, true).Count,
            "every process gone yields an empty list, not an exception");
        Check.Equal(0, ProcessMath.Compute(prev, curr, 0.0, 4, true).Count,
            "zero elapsed yields an empty list, not a division by zero");

        // smoothing and ordering
        var first = new List<ProcUsage> { new("a", 100, 1), new("b", 0, 1) };
        var second = new List<ProcUsage> { new("a", 0, 1), new("b", 100, 1) };
        var smoothed = ProcessMath.Smooth(first, second, 0.3);
        Check.Near(70.0, smoothed.Single(p => p.Name == "a").CpuPercent, 1e-6,
            "ema keeps 70% of the old value");
        Check.Near(30.0, smoothed.Single(p => p.Name == "b").CpuPercent, 1e-6,
            "ema takes 30% of the new value");
        Check.Equal("a", ProcessMath.Top(smoothed, 1, byCpu: true)[0].Name,
            "ordering follows the smoothed value, so the list does not jump on one spike");
        Check.Equal(2, ProcessMath.Top(smoothed, 5, byCpu: true).Count,
            "top caps at what exists");
    }

    private static void ProcessSamplerLiveTests()
    {
        using var sampler = new ProcessSampler();

        var raw = sampler.Enumerate();
        Check.That(raw.Count > 10, $"the live process table has plausible size, got {raw.Count}");
        Check.That(raw.Any(p => p.Pid == Environment.ProcessId),
            "the live table contains this very process");
        Check.That(raw.All(p => p.Name.Length > 0), "every entry has a name");

        var cfg = new Config();
        sampler.Sample(cfg);
        Thread.Sleep(300);
        var (cpu, mem) = sampler.Sample(cfg);
        Check.Equal(cfg.TopCount, mem.Count, "memory top honours topCount on a real machine");
        Check.That(cpu.All(p => p.CpuPercent is >= 0 and <= 100),
            "live cpu percentages are in range");
        Check.That(mem.SequenceEqual(mem.OrderByDescending(p => p.MemoryGb)),
            "memory top is sorted descending");
    }

    private static void LogOnceTests()
    {
        var before = Log.Count("selfcheck-key");
        Log.Once("selfcheck-key", "first");
        Log.Once("selfcheck-key", "second");
        Check.Equal(before + 1, Log.Count("selfcheck-key"),
            "a once-key logs one time however often it is hit");
    }

    private static void SensorPickTests()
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

    private static void AppIconTests()
    {
        // The tray loads the icon by resource name. Drop the EmbeddedResource line from the
        // csproj and nothing fails until a user launches it and gets a blank tray slot.
        using var stream = typeof(Tray).Assembly.GetManifestResourceStream("VitalsCPU.VitalsCPU.ico");
        Check.That(stream is not null, "the app icon is embedded where the tray looks for it");

        using var small = new System.Drawing.Icon(stream!, new System.Drawing.Size(16, 16));
        Check.Equal(16, small.Width, "with a real 16 px frame rather than a scaled 256");

        // The directory is read by hand rather than through System.Drawing, which silently
        // skips PNG-compressed frames — and the 256 one is PNG in every .ico on the system,
        // because storing it as a bitmap would cost 256 KB on its own.
        stream!.Position = 0;
        var header = new byte[6];
        stream.ReadExactly(header);

        var count = BitConverter.ToUInt16(header, 4);
        var widths = new List<int>();

        for (var i = 0; i < count; i++)
        {
            var entry = new byte[16];
            stream.ReadExactly(entry);
            widths.Add(entry[0] == 0 ? 256 : entry[0]);  // a width byte of 0 means 256
        }

        Check.Equal(7, count, "one frame per size Windows asks for");
        Check.That(widths.Contains(16) && widths.Contains(32), "the sizes the tray draws at");
        Check.That(widths.Contains(256), "and the one Explorer's large view wants");
    }

    private static void StartMenuShortcutTests()
    {
        Check.That(StartMenuShortcut.Path.EndsWith(@"\VitalsCPU.lnk", StringComparison.OrdinalIgnoreCase),
            "the shortcut is named after the app");
        Check.That(StartMenuShortcut.Path.Contains("Start Menu", StringComparison.OrdinalIgnoreCase),
            "and goes to the Start menu, not next to the exe");

        // The COM write itself, against a temp path — running the suite must not plant a
        // shortcut in the Start menu of whoever is running it.
        var temp = Path.Combine(Path.GetTempPath(), $"VitalsCPU-selfcheck-{Environment.ProcessId}.lnk");
        var target = Environment.ProcessPath ?? @"C:\Windows\System32\notepad.exe";

        try
        {
            StartMenuShortcut.Set(true, target, temp);
            Check.That(File.Exists(temp), "asking for a shortcut writes a .lnk");

            StartMenuShortcut.Set(false, target, temp);
            Check.That(!File.Exists(temp), "clearing it takes the file away again");

            // Removing one that was never there is the normal case on most launches.
            StartMenuShortcut.Set(false, target, temp);
            Check.That(!File.Exists(temp), "and removing a missing one is not an error");
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static void AcpiPickTests()
    {
        // 3682 tenths of a Kelvin is 368.2 K, which is 95.05 °C — the reading an i7-10750H
        // under load actually produced on the machine this fallback was written for.
        Check.Near(95.05, AcpiPick.Choose(new uint[] { 3682 })!.Value, 1e-9,
            "tenths of a Kelvin become Celsius");

        Check.Near(95.05, AcpiPick.Choose(new uint[] { 2982, 3682, 3182 })!.Value, 1e-9,
            "the hottest zone wins");

        Check.That(AcpiPick.Choose(new uint[] { 2732 }) is null,
            "a zone pinned at 0 C is a zone that is not wired to anything");
        Check.That(AcpiPick.Choose(new uint[] { 0 }) is null, "zero is not a temperature");
        Check.That(AcpiPick.Choose(new uint[] { 9000 }) is null, "627 C is not a temperature");
        Check.That(AcpiPick.Choose(Array.Empty<uint>()) is null, "no zones, no reading");

        Check.Near(25.05, AcpiPick.Choose(new uint[] { 0, 2982, 9000 })!.Value, 1e-9,
            "one good zone among dead ones still reads");
    }

    private static void SteadyReadingTests()
    {
        // The case this exists for: the laptop that reported 95.1 forever. Plausible on its
        // face, constant in fact, and the overlay would have pulsed amber at it all day.
        var stuck = new SteadyReadingFilter();
        for (var i = 0; i < 20; i++)
        {
            Check.That(stuck.Accept(95.1) is null, "a zone that only ever says one thing says nothing");
        }

        var live = new SteadyReadingFilter();
        Check.That(live.Accept(61.0) is null, "the first reading has nothing to be compared against");
        Check.That(live.Accept(61.0) is null, "nor does a repeat of it");

        var moved = live.Accept(62.0);
        Check.That(moved is not null, "a reading that moves is a reading");
        Check.Near(62.0, moved!.Value, 1e-9, "and it is reported as it came");

        // Proven once, trusted after. A real sensor holding steady for a while must not fall
        // back to silence just because two consecutive samples matched.
        Check.Near(62.0, live.Accept(62.0)!.Value, 1e-9, "a proven zone keeps reporting");
        Check.Near(61.0, live.Accept(61.0)!.Value, 1e-9, "including when it returns to where it began");

        // Direction does not matter, only change.
        var cooling = new SteadyReadingFilter();
        cooling.Accept(70.0);
        Check.Near(69.0, cooling.Accept(69.0)!.Value, 1e-9, "falling counts as moving");
    }

    private static void TemperatureSensorTests()
    {
        // Review Focus 3 — construction must never throw, whatever the driver does
        using var sensor = new TemperatureSensor();
        var reading = sensor.Read();

        if (sensor.Available)
        {
            // Printed rather than asserted: the read runs on the UI thread every two seconds,
            // and the ACPI path goes through WMI, which is an order of magnitude dearer than
            // the two syscalls a sample costs. A number here is what tells anyone whether
            // that cadence is still honest on their machine.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 5; i++)
            {
                sensor.Read();
            }

            Console.WriteLine($"  (temperature {reading:N1} C, {clock.Elapsed.TotalMilliseconds / 5:N1} ms per read)");
        }
        else
        {
            Console.WriteLine($"  (temperature sensor unavailable: {sensor.UnavailableReason})");
        }

        if (sensor.Available)
        {
            // Null is allowed here, and only here: an available ACPI zone withholds its first
            // reading until it has a second one to compare against. Never a wrong number
            // though — if something comes back, it is a temperature.
            Check.That(reading is null or (> 0 and < 150),
                $"a plausible temperature or none at all, got {reading}");
            Check.That(sensor.UnavailableReason is null, "an available sensor has no reason text");
        }
        else
        {
            Check.That(reading is null, "an unavailable sensor reads null, not zero");
            Check.That(!string.IsNullOrWhiteSpace(sensor.UnavailableReason),
                "unavailable explains itself");
            Check.That(sensor.Read() is null, "an unavailable sensor stays null on re-read");
        }
    }

    private static void RollupTests()
    {
        var t0 = new DateTimeOffset(2026, 11, 28, 14, 3, 15, TimeSpan.FromHours(-3));

        Snapshot S(int second, double cpu, double memPct, double usedGb, double? temp, double chromeCpu) =>
            new(t0.AddSeconds(second), cpu, memPct, usedGb, 31.9, temp,
                new[] { new ProcUsage("chrome", chromeCpu, 4.2) },
                new[] { new ProcUsage("chrome", chromeCpu, 4.2) });

        var w = Rollup.Aggregate(new[] { S(0, 10, 40, 13.0, 50, 10), S(1, 30, 42, 13.4, 70, 20) });
        Check.Equal(t0, w.Start, "the window is stamped with its first sample");
        Check.Near(20.0, w.CpuAvg, 1e-6, "cpu average");
        Check.Near(30.0, w.CpuMax, 1e-6, "cpu max");
        Check.Near(13.4, w.MemUsedGbMax, 1e-6, "usedGb is the window max, not its average");
        Check.Near(60.0, w.TempAvg!.Value, 1e-6, "temp average");
        Check.Near(15.0, w.CpuTop[0].CpuPercent, 1e-6,
            "process percentages are averaged over the window");

        // a snapshot with no cpu reading (the very first one) must not poison the window
        var partial = Rollup.Aggregate(new[]
        {
            S(0, 0, 40, 13.0, null, 5) with { CpuPercent = null },
            S(1, 20, 40, 13.0, null, 5),
        });
        Check.Near(20.0, partial.CpuAvg, 1e-6, "null cpu readings are skipped, not counted as zero");
        Check.That(partial.TempAvg is null, "a window with no temperature reports null");

        Check.That(Rollup.ToJsonLine(w).Contains("\"cpuTop\""), "the json line carries the top lists");
        Check.That(!Rollup.ToJsonLine(w).Contains('\n'), "a json line is exactly one line");
    }

    private static void SampleLogTests()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vitalscpu-selfcheck-logs");
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, true);
        }

        Directory.CreateDirectory(dir);

        var cfg = new Config { Logging = new LoggingOptions { RollupSeconds = 2 } };
        var log = new SampleLog(dir, cfg);
        var t0 = DateTimeOffset.Now;

        for (var i = 0; i < 5; i++)
        {
            log.Add(new Snapshot(t0.AddSeconds(i), 10, 40, 13, 31.9, null,
                Array.Empty<ProcUsage>(), Array.Empty<ProcUsage>()));
        }

        log.Flush();

        var file = Directory.GetFiles(dir, "samples-*.jsonl").Single();
        var lines = File.ReadAllLines(file);
        Check.That(lines[0].Contains("\"h\":1"), "the first line of the file is the header record");
        Check.That(lines[0].Contains("\"totalGb\""),
            "the header carries total RAM so the digest can convert");
        Check.That(lines[0].Contains("\"cores\""), "the header carries the core count");
        Check.Equal(3, lines.Length - 1,
            "five samples at a 2 s window produce two closed windows plus the flushed one");
        Check.That(lines[1].StartsWith("{\"t\":"), "sample lines start with their timestamp");

        // retention
        var old = Path.Combine(dir, "samples-2020-01-01.jsonl");
        File.WriteAllText(old, "{}");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-90));
        Check.Equal(1, SampleLog.PurgeOlderThan(dir, 30, DateTimeOffset.Now),
            "one stale file removed");
        Check.That(!File.Exists(old), "the stale file is gone");
        Check.That(File.Exists(file), "today's file survived");

        // an unwritable directory must not take the app down
        var blocked = new SampleLog(Path.Combine(dir, "nul", "impossible"), cfg);
        blocked.Add(new Snapshot(t0, 10, 40, 13, 31.9, null,
            Array.Empty<ProcUsage>(), Array.Empty<ProcUsage>()));
        blocked.Flush();
        Check.That(true, "an unwritable log directory is swallowed, not thrown");
    }

    private static void DailyDigestTests()
    {
        var day = new DateOnly(2026, 11, 28);
        const string header =
            "{\"h\":1,\"totalGb\":31.9,\"cores\":16,\"tz\":\"-03:00\",\"app\":\"0.1.0\"}";

        // 15 s windows, matching the real rollupSeconds, so the inferred window length is 15
        string W(int index, double cpuAvg, double cpuMax, double chromeCpu) =>
            $"{{\"t\":\"2026-11-28T10:00:{index * 15:00}-03:00\"," +
            $"\"cpu\":{{\"avg\":{cpuAvg},\"max\":{cpuMax}}}," +
            "\"mem\":{\"avg\":40,\"max\":42,\"usedGb\":13.4}," +
            "\"temp\":{\"avg\":58,\"max\":71}," +
            $"\"cpuTop\":[[\"chrome\",{chromeCpu}],[\"Code\",5]]," +
            "\"memTop\":[[\"chrome\",4.2],[\"Code\",1.8]]}";

        static string Row(string markdown, string process) =>
            markdown.Split('\n').FirstOrDefault(l => l.StartsWith($"| {process} ")) ?? "(no row)";

        // four 15 s windows = 60 s of coverage; chrome holds 25% of a 16-core machine
        // throughout => 0.25 * 15 * 16 * 4 = 240 core-seconds
        var lines = new[] { header, W(0, 25, 30, 25), W(1, 25, 30, 25), W(2, 25, 30, 25), W(3, 25, 90, 25) };
        var md = DailyDigest.Build(lines, day);

        Check.That(md.Contains("2026-11-28"), "the digest names its day");
        Check.That(md.Contains("1.0 min"), "coverage is reported in measured time, not wall clock");
        Check.That(md.Contains("31.9"), "total RAM from the header reaches the digest");
        Check.That(md.Contains("16 cores"), "the core count from the header reaches the digest");

        var chromeRow = Row(md, "chrome");
        Check.That(chromeRow.Contains(" 240 "), $"chrome's cpu-seconds, got row: {chromeRow}");
        Check.That(chromeRow.Contains(" 25.0 "), $"chrome's share of the measured total, got: {chromeRow}");
        Check.That(Row(md, "Code").Contains(" 48 "), "Code's 5% comes to 48 core-seconds");

        Check.That(md.Contains("90"), "the worst spike of the day is listed");
        Check.That(md.IndexOf("chrome", StringComparison.Ordinal)
                   < md.IndexOf("Code", StringComparison.Ordinal),
            "the table is ordered by consumption, heaviest first");
        Check.That(md.Contains('|'), "the tables are markdown tables");

        // Review Focus 4 — a truncated line must not cost the whole day
        var torn = new[] { header, W(0, 25, 30, 25), "{\"t\":\"2026-11-28T10:01:00-03:00\",\"cpu\":{\"av" };
        Check.That(DailyDigest.Build(torn, day).Contains("chrome"),
            "a truncated final line is skipped and the day still summarises");

        Check.That(DailyDigest.Build(new[] { header }, day).Contains("no samples"),
            "a day with only a header says so instead of printing empty tables");

        // the 4 KB ceiling, on a full day with far more processes than a real one
        var names = Enumerable.Range(0, 40).Select(i => $"process{i}").ToArray();
        var fullDay = new List<string> { header };
        for (var i = 0; i < 5760; i++)
        {
            var tops = string.Join(",",
                Enumerable.Range(0, 5).Select(k => $"[\"{names[(i + k) % 40]}\",{20 - k}]"));
            fullDay.Add(
                $"{{\"t\":\"2026-11-28T{i * 15 / 3600 % 24:00}:{i * 15 / 60 % 60:00}:{i * 15 % 60:00}-03:00\"," +
                $"\"cpu\":{{\"avg\":30,\"max\":{40 + i % 50}}}," +
                "\"mem\":{\"avg\":40,\"max\":42,\"usedGb\":13.4}," +
                "\"temp\":{\"avg\":58,\"max\":71}," +
                $"\"cpuTop\":[{tops}],\"memTop\":[{tops}]}}");
        }

        var size = Encoding.UTF8.GetByteCount(DailyDigest.Build(fullDay, day));
        Check.That(size <= 4096,
            $"a full 24 h day with 40 processes digests to {size} bytes, within the 4 KB ceiling");
    }

    private static void PlacementTests()
    {
        var area = new Rectangle(0, 0, 1920, 1040);   // 1080 minus a taskbar

        Check.Equal((16.0, 16.0), Placement.Compute(area, 200, 128, "topLeft", 16, 16), "top left");
        Check.Equal((1704.0, 16.0), Placement.Compute(area, 200, 128, "topRight", 16, 16), "top right");
        Check.Equal((16.0, 896.0), Placement.Compute(area, 200, 128, "bottomLeft", 16, 16), "bottom left");
        Check.Equal((1704.0, 896.0), Placement.Compute(area, 200, 128, "bottomRight", 16, 16), "bottom right");
        Check.Equal((860.0, 16.0), Placement.Compute(area, 200, 128, "top", 16, 16),
            "top is horizontally centred");

        var offset = new Rectangle(-1920, 200, 1920, 1040);   // a monitor left of primary
        Check.Equal((-1904.0, 216.0), Placement.Compute(offset, 200, 128, "topLeft", 16, 16),
            "placement is relative to the monitor, not the desktop origin");

        // Review Focus 5 — a window wider than the screen, and offsets that would push it off
        var tiny = new Rectangle(0, 0, 100, 100);
        var (left, top) = Placement.Compute(tiny, 420, 22, "topRight", 16, 16);
        Check.That(left >= tiny.Left && top >= tiny.Top,
            "a window too wide for the screen is clamped into view");

        // Review Focus 5 — a monitor index that does not exist
        Check.Equal(System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea,
            Placement.ResolveMonitor(99),
            "an absent monitor falls back to primary instead of placing the overlay off-screen");
        Check.That(Placement.ResolveMonitor(0).Width > 0, "monitor zero resolves to something real");
    }

    private static void NearestCornerTests()
    {
        var area = new Rectangle(0, 0, 1920, 1040);

        // dropped back where it started: the anchor it came from is the anchor it keeps
        Check.Equal(("topLeft", 16, 16), Placement.NearestCorner(area, 16, 16, 200, 128),
            "top left round trips");
        Check.Equal(("topRight", 16, 16), Placement.NearestCorner(area, 1704, 16, 200, 128),
            "top right round trips");
        Check.Equal(("bottomLeft", 16, 16), Placement.NearestCorner(area, 16, 896, 200, 128),
            "bottom left round trips");
        Check.Equal(("bottomRight", 16, 16), Placement.NearestCorner(area, 1704, 896, 200, 128),
            "bottom right round trips");

        // dropped in open space: anchored to whichever corner it is nearest
        Check.Equal(("topLeft", 500, 300), Placement.NearestCorner(area, 500, 300, 200, 128),
            "a drop nearer the top left anchors there");
        Check.Equal("bottomRight", Placement.NearestCorner(area, 1500, 800, 200, 128).Corner,
            "a drop nearer the bottom right anchors there");

        // a monitor that does not start at the desktop origin
        var second = new Rectangle(-1920, 200, 1920, 1040);
        Check.Equal(("topLeft", 16, 16), Placement.NearestCorner(second, -1904, 216, 200, 128),
            "offsets are relative to the monitor, not the desktop");

        // dragged partly off the edge — a negative offset would fling it further off next
        // time the position is recomputed
        var (corner, x, y) = Placement.NearestCorner(area, -30, -20, 200, 128);
        Check.Equal("topLeft", corner, "a drop past the top left still anchors there");
        Check.That(x >= 0 && y >= 0, $"offsets never go negative, got {x},{y}");
    }

    private static void ViewModelTests()
    {
        Check.Equal("—", OverlayViewModel.Format(null),
            "an absent reading renders as an em dash, never zero");
        Check.Equal("23", OverlayViewModel.Format(23.4), "percentages render without decimals");
        Check.Equal("100", OverlayViewModel.Format(99.6),
            "rounding does not produce a three-and-a-half digit jitter");

        var vm = new OverlayViewModel(new Config
        {
            Thresholds = new Thresholds { Cpu = 85, Temperature = 80 },
        });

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
        {
            vm.Apply(new Snapshot(DateTimeOffset.Now, i, 40, 13, 31.9, null,
                Array.Empty<ProcUsage>(), Array.Empty<ProcUsage>()));
        }

        Check.Equal(60, vm.CpuHistory.Count, "the sparkline ring holds 60 samples and no more");
        Check.Near(99.0, vm.CpuHistory[^1], 1e-9, "the newest sample is last");

        // Settings arrive through the same view model rather than a replacement one, so
        // nudging the opacity does not blank the sparkline you were watching.
        vm.Config = new Config { Thresholds = new Thresholds { Cpu = 5 } };
        Check.Equal(60, vm.CpuHistory.Count,
            "changing settings keeps the sparkline history");
        vm.Apply(new Snapshot(DateTimeOffset.Now, 10, 40, 13, 31.9, null,
            Array.Empty<ProcUsage>(), Array.Empty<ProcUsage>()));
        Check.That(vm.CpuHot, "a lowered threshold takes effect on the next sample");
    }

    private static void HitTestTests()
    {
        // Two 18 dip squares inset 4 dip from the top-right of a 196x147 card: close is
        // outermost (where Windows trains everyone to look), settings sits to its left.
        Check.Equal(OverlayButton.Close, HitTest.At(183, 12, 196, 147), "dead centre of close");
        Check.Equal(OverlayButton.Close, HitTest.At(174, 4, 196, 147), "close's top-left corner");
        Check.Equal(OverlayButton.Settings, HitTest.At(161, 12, 196, 147), "dead centre of the gear");

        Check.Equal(OverlayButton.None, HitTest.At(172, 12, 196, 147),
            "the gap between the two buttons is still click-through");
        Check.Equal(OverlayButton.None, HitTest.At(100, 70, 196, 147),
            "the middle of the card is click-through");
        Check.Equal(OverlayButton.None, HitTest.At(150, 12, 196, 147),
            "just left of the gear is click-through");
        Check.Equal(OverlayButton.None, HitTest.At(183, 40, 196, 147),
            "below the buttons is click-through");
        Check.Equal(OverlayButton.None, HitTest.At(183, 2, 196, 147),
            "above the buttons is click-through");

        Check.Equal(OverlayButton.Close, HitTest.At(407, 12, 420, 22),
            "the strip puts them at its right end too");

        // the hotspots are derived from the live size, so scaling moves them
        Check.Equal(OverlayButton.Close, HitTest.At(232, 12, 245, 184),
            "a large-scale card has its buttons further right");
        Check.Equal(OverlayButton.None, HitTest.At(183, 12, 245, 184),
            "the normal-scale close position is click-through once scaled up");

        // The top band is a title bar you can grab with no modifier — but only the part of
        // it that is not a button, or grabbing to drag would quit the app.
        Check.That(HitTest.IsOnDragBand(60, 12, 196, 147), "the top band drags");
        Check.That(HitTest.IsOnDragBand(4, 4, 196, 147), "its top-left corner drags");
        Check.That(HitTest.IsOnDragBand(172, 12, 196, 147), "the gap between buttons drags");
        Check.That(!HitTest.IsOnDragBand(183, 12, 196, 147), "the close button is not a drag handle");
        Check.That(!HitTest.IsOnDragBand(161, 12, 196, 147), "the gear is not a drag handle");
        Check.That(!HitTest.IsOnDragBand(60, 40, 196, 147), "below the band nothing drags");
        // The band reaches the very top edge rather than starting at the button inset —
        // otherwise the outermost 4 px would be click-through and grabbing the edge of the
        // widget, which is exactly where a hand aims, would catch nothing.
        Check.That(HitTest.IsOnDragBand(60, 1, 196, 147), "the top edge itself drags");
    }

    private static void SettingsWindowTests()
    {
        var saved = 0;

        // Review Focus 3 — the gear and the tray both open settings; one window either way
        var first = SettingsWindow.Open(() => new Config(), _ => saved++);
        var second = SettingsWindow.Open(() => new Config(), _ => saved++);
        Check.That(ReferenceEquals(first, second), "opening settings twice reuses the one window");

        // Review Focus 4 — merely opening the window must not write the config, or the act of
        // looking at your settings would restart the file watcher and reset the overlay.
        Check.Equal(0, saved, "opening the window saves nothing on its own");

        first.Close();
        var third = SettingsWindow.Open(() => new Config(), _ => saved++);
        Check.That(!ReferenceEquals(first, third), "after closing, opening builds a fresh window");
        third.Close();

        // A change made here must not carry a stale copy of everything else back out. The
        // tray and a hand-edited config.json can both move a setting while this window sits
        // open; writing the whole snapshot it loaded with would silently revert them.
        var live = new Config();
        var window = SettingsWindow.Open(() => live, c => live = c);
        live = live with { Opacity = 0.5 };          // something else changes it meanwhile
        window.ScaleLarge.IsChecked = true;          // and now the user picks a size here
        Check.Equal("large", live.Scale, "the setting the user changed is applied");
        Check.Near(0.5, live.Opacity, 1e-9,
            "a setting changed elsewhere survives a change made in the window");
        window.Close();
    }

    private static void StartupRegistrationTests()
    {
        const string fake = @"C:\nowhere\VitalsCPU-selfcheck.exe";

        StartupRegistration.Set(false, fake);
        Check.That(!StartupRegistration.IsEnabled(fake), "absent means disabled");

        StartupRegistration.Set(true, fake);
        Check.That(StartupRegistration.IsEnabled(fake), "enabling writes the HKCU Run value");

        StartupRegistration.Set(true, fake);
        Check.That(StartupRegistration.IsEnabled(fake), "enabling twice is idempotent");

        StartupRegistration.Set(false, fake);
        Check.That(!StartupRegistration.IsEnabled(fake), "disabling removes it");
    }

    private static void SampleCostTests()
    {
        var config = new Config();
        var system = new SystemSampler();
        using var processes = new ProcessSampler();

        system.SampleCpuPercent();
        processes.Sample(config);          // prime both deltas
        Thread.Sleep(200);

        // Medians, not means, and measured per iteration. This runs on a developer's loaded
        // machine, where one preemption in twenty iterations moves a mean by milliseconds —
        // the first version of this test reported a *negative* cost for the reduce step by
        // subtracting two means taken at different moments.
        const int iterations = 50;
        var enumerateTimes = new double[iterations];
        var sampleTimes = new double[iterations];
        var processCount = 0;

        for (var i = 0; i < iterations; i++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            processCount = processes.Enumerate().Count;
            enumerateTimes[i] = watch.Elapsed.TotalMilliseconds;

            watch.Restart();
            system.SampleCpuPercent();
            system.ReadMemory();
            processes.Sample(config);
            sampleTimes[i] = watch.Elapsed.TotalMilliseconds;
        }

        Array.Sort(enumerateTimes);
        Array.Sort(sampleTimes);

        // Asserted on the MINIMUM, not the median. This runs on whatever machine happens to
        // be building, and contention only ever adds time — the fastest of 50 iterations is
        // the closest thing to the uncontended cost, which is the only thing a regression
        // test can meaningfully hold steady. Measured here: ~6 ms quiet, ~20 ms median while
        // a publish was running. Asserting the median means failing because the machine was
        // busy, which teaches everyone to ignore the test.
        var enumerate = enumerateTimes[0];
        var perSample = sampleTimes[0];
        var median = sampleTimes[iterations / 2];

        // The budget is 15 ms, not the 5 ms the design doc guessed at before anything was
        // measured. On a 410-process machine a full sample costs ~7 ms, and ~6.5 ms of that
        // is NtQuerySystemInformation itself — the kernel walks every process *and every
        // thread* to build that table, and no caller-side change touches it. (Reading six
        // fields instead of marshalling all 34 was worth doing and is still in; it just was
        // not where the time went.)
        //
        // What the 5 ms was protecting is the real criterion: 7 ms once a second is 0.7% of
        // one core, and the end-to-end measurement puts the whole app at 0.2% of the machine
        // against a 0.5% ceiling. 15 ms keeps 2x headroom over what was measured, which still
        // catches an order-of-magnitude regression, while not flaking on a loaded machine.
        // Per process, not per sample. The cost is dominated by the kernel walking the process
        // table, so a machine running 490 processes inherently pays twice what one running 250
        // pays — a fixed millisecond budget would just encode how busy the author's machine
        // was that day. Measured ~16 µs/process in a quiet Release build and ~23 µs/process in
        // a loaded Debug one; 40 µs leaves room for both while still catching a 2x regression.
        const double budgetMicrosecondsPerProcess = 40.0;
        var perProcess = perSample * 1000.0 / Math.Max(processCount, 1);

        Console.WriteLine(
            $"  (sample: best {perSample:F2} ms (enumerate {enumerate:F2}), median {median:F2}, "
            + $"worst {sampleTimes[^1]:F2}, over {processCount} processes "
            + $"=> {perProcess:F1} µs/process; budget {budgetMicrosecondsPerProcess})");
        Check.That(perProcess <= budgetMicrosecondsPerProcess,
            $"the cheapest full sample costs {perProcess:F1} µs per process, "
            + $"budget is {budgetMicrosecondsPerProcess}");
    }
}
