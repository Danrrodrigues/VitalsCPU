using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using VitalsCPU.Logging;
using VitalsCPU.Metrics;
using VitalsCPU.Views;

namespace VitalsCPU;

public partial class App : Application
{
    private const uint AttachParentProcess = 0xFFFFFFFF;

    private static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VitalsCPU");

    private readonly SystemSampler _system = new();
    private readonly ProcessSampler _processes = new();

    private Mutex? _instance;
    private Config _config = new();
    private OverlayWindow? _window;
    private Tray? _tray;
    private TemperatureSensor? _sensor;
    private SampleLog? _log;
    private DispatcherTimer? _sampleTimer;
    private DispatcherTimer? _temperatureTimer;
    private DispatcherTimer? _reloadDebounce;
    private FileSystemWatcher? _configWatcher;
    private double? _temperature;
    private DateOnly _today = DateOnly.FromDateTime(DateTime.Now);

    private static string LogDirectory => Path.Combine(DataDirectory, "logs");

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr process);

    protected override void OnStartup(StartupEventArgs e)
    {
        // The selfcheck branch comes before everything else: the app is a WinExe, so without
        // AttachConsole the assertion output goes nowhere, and it must not be blocked by the
        // single-instance mutex below.
        if (e.Args.Contains("--selfcheck"))
        {
            AttachConsole(AttachParentProcess);
            Shutdown(SelfCheck.RunAll());
            return;
        }

        // Writes a day's digest and exits. The point of the log is to be handed to an AI, so
        // being able to produce one from a scheduled task — without the tray — is part of the
        // job. Defaults to today; takes an optional yyyy-MM-dd.
        if (e.Args.Contains("--digest"))
        {
            AttachConsole(AttachParentProcess);

            var requested = e.Args.SkipWhile(a => a != "--digest").Skip(1).FirstOrDefault();
            var day = DateOnly.TryParse(requested, out var parsed)
                ? parsed
                : DateOnly.FromDateTime(DateTime.Now);

            try
            {
                Console.WriteLine(DailyDigest.WriteFor(LogDirectory, day));
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"could not write the digest: {ex.Message}");
                Shutdown(1);
            }

            return;
        }

        _instance = new Mutex(true, @"Local\VitalsCPU.SingleInstance", out var isFirst);
        if (!isFirst)
        {
            // Two stacked overlays would be the first bug anyone reported.
            Shutdown(0);
            return;
        }

        base.OnStartup(e);

        // Asked before Load, because Load writes the defaults file the first time and would
        // erase the only evidence that this is a first run. No extra config field for it:
        // the absence of the file is the fact, and a user who wipes their settings folder is
        // starting over in every other sense too.
        var firstRun = !File.Exists(ConfigStore.Path);

        _config = ConfigStore.Load();
        _log = new SampleLog(LogDirectory, _config);
        SampleLog.PurgeOlderThan(LogDirectory, _config.Logging.RetentionDays, DateTimeOffset.Now);

        _window = new OverlayWindow();
        _window.GearClicked += (_, _) => OpenSettings();
        // Close means quit, not hide — hiding is the tray's job. Nothing is lost by quitting:
        // OnExit flushes the sample log before the process goes.
        _window.CloseClicked += (_, _) => Shutdown();
        _window.Moved += (_, position) => ConfigStore.Save(_config with
        {
            Monitor = position.Monitor,
            Corner = position.Corner,
            Offset = new Offset { X = position.OffsetX, Y = position.OffsetY },
        });
        _window.Apply(_config);
        _window.Show();

        _sensor = new TemperatureSensor();
        _temperature = _sensor.Read();

        _tray = new Tray
        {
            GetConfig = () => _config,
            SetConfig = ConfigStore.Save,
            IsOverlayVisible = () => _window?.IsVisible ?? false,
            ToggleOverlay = ToggleOverlay,
            OpenSettings = OpenSettings,
            BuildDigest = BuildDigest,
            OpenLogs = () => OpenInShell(LogDirectory),
            OpenConfig = () => OpenInShell(ConfigStore.Path),
            Quit = Shutdown,
        };

        _sampleTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(_config.SampleIntervalMs),
        };
        _sampleTimer.Tick += (_, _) => Sample();
        _sampleTimer.Start();

        // Temperature gets its own slower cadence: LibreHardwareMonitor's Update costs far
        // more than the two syscalls the rest of a sample needs.
        _temperatureTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _temperatureTimer.Tick += (_, _) => _temperature = _sensor.Read();
        _temperatureTimer.Start();

        WatchConfig();
        Sample();

        // Startup leaves a lot of one-shot pages resident — JIT, XAML parsing, the driver
        // probe. Once, five seconds in, they are released back to the system. A widget whose
        // job is to tell you what is eating your memory cannot itself sit at 160 MB in Task
        // Manager. Deliberately not periodic: repeated trimming just causes fault churn.
        var settle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            TrimWorkingSet();
        };
        settle.Start();

        // Deferred to idle rather than shown inline, so startup finishes and the overlay is
        // already on screen with live numbers behind the dialog. "VitalsCPU is running" reads
        // better when it demonstrably is.
        if (firstRun)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                _config = WelcomeWindow.AskAndApply(_config, Environment.ProcessPath ?? string.Empty);
                ConfigStore.Save(_config);
            });
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _sampleTimer?.Stop();
        _temperatureTimer?.Stop();
        _configWatcher?.Dispose();

        _log?.Flush();

        _tray?.Dispose();
        _sensor?.Dispose();
        _processes.Dispose();
        _instance?.Dispose();

        base.OnExit(e);
    }

    private void Sample()
    {
        try
        {
            // Crossing local midnight closes out the day that just ended with its digest.
            var today = DateOnly.FromDateTime(DateTime.Now);
            if (today != _today)
            {
                _log?.Flush();
                WriteDigest(_today);
                _today = today;
            }

            var cpu = _system.SampleCpuPercent();
            var (usedGb, totalGb, memoryPercent) = _system.ReadMemory();
            var (topCpu, topMemory) = _processes.Sample(_config);

            var snapshot = new Snapshot(
                DateTimeOffset.Now,
                cpu,
                memoryPercent,
                usedGb,
                totalGb,
                _config.Modules.Temperature ? _temperature : null,
                topCpu,
                topMemory);

            _window?.Update(snapshot);

            // Hiding the overlay is a window operation. History keeps recording, because a
            // clean screen while you work is exactly when you still want the day measured.
            _log?.Add(snapshot);
        }
        catch (Exception ex)
        {
            // One failed tick must not stop the clock.
            Log.Once("sample-tick", $"a sample failed: {ex.Message}");
        }
    }

    private void ToggleOverlay()
    {
        if (_window is null)
        {
            return;
        }

        if (_window.IsVisible)
        {
            _window.Hide();
        }
        else
        {
            _window.Show();
        }
    }

    /// <summary>
    /// Reached from the overlay's gear and from the tray; <see cref="SettingsWindow.Open"/>
    /// makes sure both land on the same window. Changes go out through ConfigStore.Save and
    /// come back via the file watcher — the same route a hand edit takes, so there is only
    /// ever one way for a setting to reach the overlay.
    /// </summary>
    private void OpenSettings() => SettingsWindow.Open(() => _config, ConfigStore.Save);

    private void BuildDigest()
    {
        _log?.Flush();
        var path = WriteDigest(DateOnly.FromDateTime(DateTime.Now));

        if (path is not null)
        {
            OpenInShell(path);
        }
    }

    private string? WriteDigest(DateOnly day)
    {
        try
        {
            return DailyDigest.WriteFor(LogDirectory, day);
        }
        catch (Exception ex)
        {
            Log.Error($"could not write the digest for {day:yyyy-MM-dd}", ex);
            return null;
        }
    }

    /// <summary>
    /// Watches config.json so a hand edit lands within a second. Debounced because an editor
    /// saving a file raises several Changed events for the one save.
    /// </summary>
    private void WatchConfig()
    {
        var directory = Path.GetDirectoryName(ConfigStore.Path);
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        _reloadDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _reloadDebounce.Tick += (_, _) =>
        {
            _reloadDebounce!.Stop();
            ApplyConfig(ConfigStore.Load());
        };

        try
        {
            _configWatcher = new FileSystemWatcher(directory, Path.GetFileName(ConfigStore.Path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };

            _configWatcher.Changed += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                _reloadDebounce!.Stop();
                _reloadDebounce.Start();
            });
        }
        catch (Exception ex)
        {
            Log.Once("config-watcher", $"config hot reload unavailable: {ex.Message}");
        }
    }

    private void ApplyConfig(Config config)
    {
        _config = config;

        _window?.Apply(config);

        if (_log is not null)
        {
            _log.Config = config;
        }

        if (_sampleTimer is not null)
        {
            _sampleTimer.Interval = TimeSpan.FromMilliseconds(config.SampleIntervalMs);
        }
    }

    private static void TrimWorkingSet()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            EmptyWorkingSet(Process.GetCurrentProcess().Handle);
        }
        catch (Exception ex)
        {
            Log.Once("trim-working-set", $"could not trim the working set: {ex.Message}");
        }
    }

    private static void OpenInShell(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error($"could not open {path}", ex);
        }
    }
}
