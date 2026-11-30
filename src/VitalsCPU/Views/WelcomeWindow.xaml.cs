using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VitalsCPU.Views;

/// <summary>
/// The one dialog this app ever shows uninvited, on the run where there was no config file
/// yet. It asks the two questions a portable exe cannot answer for itself — whether it should
/// come back at logon, and whether it should be findable by name — because guessing either
/// way means writing to the registry or the Start menu behind someone's back.
///
/// Both boxes start unchecked. A pre-ticked box in a dialog that exists to ask is not asking.
/// </summary>
public partial class WelcomeWindow : Window
{
    private readonly int _monitor;

    private WelcomeWindow(int monitor)
    {
        _monitor = monitor;
        InitializeComponent();

        // The same .ico the exe and the tray wear, so the dialog that introduces the app
        // shows the mark the user is about to start recognising in the taskbar.
        using var stream = typeof(WelcomeWindow).Assembly
            .GetManifestResourceStream("VitalsCPU.VitalsCPU.ico");

        if (stream is not null)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.DecodePixelWidth = 128;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            Badge.Source = image;
        }

        Continue.Click += (_, _) => Close();

        // CenterScreen centres on whichever display Windows feels like, which on a two-monitor
        // desk reliably means the one you are not looking at. The widget is the thing this
        // dialog is talking about, so it opens on the widget's monitor. Same fix as
        // SettingsWindow, same reason.
        ContentRendered += (_, _) =>
        {
            var area = Placement.ResolveMonitor(_monitor);
            var dpi = VisualTreeHelper.GetDpi(this);

            Left = (area.Left + (area.Width - ActualWidth * dpi.DpiScaleX) / 2) / dpi.DpiScaleX;
            Top = (area.Top + (area.Height - ActualHeight * dpi.DpiScaleY) / 2) / dpi.DpiScaleY;
            Activate();
        };
    }

    /// <summary>
    /// Shows the dialog and applies whatever was ticked, returning the config with those
    /// choices folded in. Closing with the × is a valid answer — it means no to both.
    /// </summary>
    public static Config AskAndApply(Config config, string exePath)
    {
        var window = new WelcomeWindow(config.Monitor);
        window.ShowDialog();

        var startup = window.StartWithWindowsBox.IsChecked == true;

        if (startup)
        {
            StartupRegistration.Set(true, exePath);
        }

        if (window.StartMenuBox.IsChecked == true)
        {
            StartMenuShortcut.Set(true, exePath);
        }

        return config with { StartWithWindows = startup };
    }
}
