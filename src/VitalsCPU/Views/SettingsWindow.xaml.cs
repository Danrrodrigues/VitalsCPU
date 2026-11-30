using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace VitalsCPU.Views;

public partial class SettingsWindow : Window
{
    private static readonly string[] Corners =
        ["topLeft", "top", "topRight", "bottomLeft", "bottomRight"];

    private static readonly int[] Intervals = [500, 1000, 2000, 5000];

    private static readonly int[] RetentionChoices = [7, 30, 90, 365];

    private static SettingsWindow? _live;

    private readonly Func<Config> _current;
    private readonly Action<Config> _save;
    private readonly Config _config;

    private bool _loading;

    private SettingsWindow(Func<Config> current, Action<Config> save)
    {
        _current = current;
        _config = current();
        _save = save;

        InitializeComponent();
        Load();
        Wire();

        // CenterScreen put this on whichever monitor Windows felt like — observed opening on
        // the second display while the widget sat on the first. It belongs on the monitor the
        // user is actually looking at, which is the one the overlay is configured for.
        ContentRendered += (_, _) => CentreOnOverlayMonitor();
    }

    private void CentreOnOverlayMonitor()
    {
        var area = Placement.ResolveMonitor(_config.Monitor);
        var dpi = VisualTreeHelper.GetDpi(this);

        Left = (area.Left + (area.Width - ActualWidth * dpi.DpiScaleX) / 2) / dpi.DpiScaleX;
        Top = (area.Top + (area.Height - ActualHeight * dpi.DpiScaleY) / 2) / dpi.DpiScaleY;
    }

    /// <summary>
    /// The one settings window, whether it was opened from the gear or from the tray.
    /// Opening it again brings the existing one forward instead of stacking a second.
    /// </summary>
    public static SettingsWindow Open(Func<Config> current, Action<Config> save)
    {
        if (_live is not null)
        {
            _live.Activate();
            return _live;
        }

        _live = new SettingsWindow(current, save);
        _live.Closed += (_, _) => _live = null;
        _live.Show();

        return _live;
    }

    /// <summary>
    /// Fills the controls from the config read when the window opened. Deliberately called
    /// once: the window never re-reads on a file-watcher reload, because every change here
    /// writes the file and the reload would come back and move the control out from under
    /// the hand still dragging it.
    /// </summary>
    private void Load()
    {
        _loading = true;

        ScaleCompact.IsChecked = _config.Scale == "compact";
        ScaleNormal.IsChecked = _config.Scale == "normal";
        ScaleLarge.IsChecked = _config.Scale == "large";

        LayoutCard.IsChecked = _config.Layout == "card";
        LayoutStrip.IsChecked = _config.Layout == "strip";

        OpacitySlider.Value = _config.Opacity;

        CornerBox.ItemsSource = Corners;
        CornerBox.SelectedItem = _config.Corner;

        MonitorBox.ItemsSource = System.Windows.Forms.Screen.AllScreens
            .Select((screen, index) =>
                $"{index}: {screen.Bounds.Width}×{screen.Bounds.Height}"
                + (screen.Primary ? " (primary)" : string.Empty))
            .ToArray();
        MonitorBox.SelectedIndex = Math.Clamp(
            _config.Monitor, 0, System.Windows.Forms.Screen.AllScreens.Length - 1);

        IntervalBox.ItemsSource = Intervals
            .Select(ms => ms < 1000 ? $"{ms} ms" : $"{ms / 1000} s")
            .ToArray();
        IntervalBox.SelectedIndex = Math.Max(0, Array.IndexOf(Intervals, _config.SampleIntervalMs));

        ClickThrough.IsChecked = _config.ClickThrough;

        ModuleCpu.IsChecked = _config.Modules.Cpu;
        ModuleMemory.IsChecked = _config.Modules.Memory;
        ModuleTemperature.IsChecked = _config.Modules.Temperature;

        CpuThreshold.Value = _config.Thresholds.Cpu;
        MemoryThreshold.Value = _config.Thresholds.Memory;
        TemperatureThreshold.Value = _config.Thresholds.Temperature;

        LoggingEnabled.IsChecked = _config.Logging.Enabled;
        RetentionBox.ItemsSource = RetentionChoices.Select(days => $"{days} days").ToArray();
        RetentionBox.SelectedIndex =
            Math.Max(0, Array.IndexOf(RetentionChoices, _config.Logging.RetentionDays));

        StartWithWindows.IsChecked =
            StartupRegistration.IsEnabled(Environment.ProcessPath ?? string.Empty);
        ShowInStartMenu.IsChecked = StartMenuShortcut.IsPresent();

        ShowValues();
        _loading = false;
    }

    private void Wire()
    {
        ScaleCompact.Checked += (_, _) => Apply(c => c with { Scale = "compact" });
        ScaleNormal.Checked += (_, _) => Apply(c => c with { Scale = "normal" });
        ScaleLarge.Checked += (_, _) => Apply(c => c with { Scale = "large" });

        LayoutCard.Checked += (_, _) => Apply(c => c with { Layout = "card" });
        LayoutStrip.Checked += (_, _) => Apply(c => c with { Layout = "strip" });

        OpacitySlider.ValueChanged += (_, _) =>
            Apply(c => c with { Opacity = Math.Round(OpacitySlider.Value, 2) });

        CornerBox.SelectionChanged += (_, _) =>
        {
            if (CornerBox.SelectedItem is string corner)
            {
                Apply(c => c with { Corner = corner });
            }
        };

        MonitorBox.SelectionChanged += (_, _) =>
            Apply(c => c with { Monitor = Math.Max(0, MonitorBox.SelectedIndex) });

        IntervalBox.SelectionChanged += (_, _) =>
            Apply(c => c with { SampleIntervalMs = Intervals[Math.Max(0, IntervalBox.SelectedIndex)] });

        ClickThrough.Click += (_, _) =>
            Apply(c => c with { ClickThrough = ClickThrough.IsChecked == true });

        ModuleCpu.Click += (_, _) => ApplyModules();
        ModuleMemory.Click += (_, _) => ApplyModules();
        ModuleTemperature.Click += (_, _) => ApplyModules();

        CpuThreshold.ValueChanged += (_, _) => ApplyThresholds();
        MemoryThreshold.ValueChanged += (_, _) => ApplyThresholds();
        TemperatureThreshold.ValueChanged += (_, _) => ApplyThresholds();

        LoggingEnabled.Click += (_, _) => Apply(c => c with
        {
            Logging = c.Logging with { Enabled = LoggingEnabled.IsChecked == true },
        });

        RetentionBox.SelectionChanged += (_, _) => Apply(c => c with
        {
            Logging = c.Logging with
            {
                RetentionDays = RetentionChoices[Math.Max(0, RetentionBox.SelectedIndex)],
            },
        });

        // Not part of config.json's job — this one writes a registry value — so it is applied
        // directly rather than through the save path.
        StartWithWindows.Click += (_, _) =>
        {
            if (_loading)
            {
                return;
            }

            var exe = Environment.ProcessPath ?? string.Empty;
            StartupRegistration.Set(StartWithWindows.IsChecked == true, exe);
            Apply(c => c with { StartWithWindows = StartWithWindows.IsChecked == true });
        };

        // Same story, one directory over: the shortcut is a file on disk, not a setting, so
        // the .lnk itself is the state and config.json never hears about it.
        ShowInStartMenu.Click += (_, _) =>
        {
            if (!_loading)
            {
                StartMenuShortcut.Set(
                    ShowInStartMenu.IsChecked == true, Environment.ProcessPath ?? string.Empty);
            }
        };
    }

    private void ApplyModules() => Apply(c => c with
    {
        Modules = new Modules
        {
            Cpu = ModuleCpu.IsChecked == true,
            Memory = ModuleMemory.IsChecked == true,
            Temperature = ModuleTemperature.IsChecked == true,
        },
    });

    private void ApplyThresholds() => Apply(c => c with
    {
        Thresholds = new Thresholds
        {
            Cpu = Math.Round(CpuThreshold.Value),
            Memory = Math.Round(MemoryThreshold.Value),
            Temperature = Math.Round(TemperatureThreshold.Value),
        },
    });

    /// <summary>
    /// Applies one field on top of whatever the config is at this moment, never on top of
    /// the copy this window loaded with. The tray and a hand-edited config.json can both
    /// change a setting while this window sits open; writing back the loaded snapshot would
    /// quietly undo them.
    /// </summary>
    private void Apply(Func<Config, Config> change)
    {
        ShowValues();

        // Filling the controls in Load() fires the same events a click does; without this the
        // window would write the config simply for having been opened.
        if (_loading)
        {
            return;
        }

        _save(change(_current()));
    }

    private void ShowValues()
    {
        OpacityValue.Text = (OpacitySlider.Value * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
        CpuThresholdValue.Text = CpuThreshold.Value.ToString("0", CultureInfo.InvariantCulture) + "%";
        MemoryThresholdValue.Text = MemoryThreshold.Value.ToString("0", CultureInfo.InvariantCulture) + "%";
        TemperatureThresholdValue.Text =
            TemperatureThreshold.Value.ToString("0", CultureInfo.InvariantCulture) + "°";
    }
}
