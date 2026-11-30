using System.Runtime.InteropServices;
using System.Windows.Forms;
using Drawing = System.Drawing;

namespace VitalsCPU;

/// <summary>
/// The tray icon and its menu. Not decoration: clicks pass through the overlay, so this is
/// the only place the widget can be right-clicked at all.
///
/// Every setting here is written to config.json and comes back through the same file watcher
/// a hand edit uses — one path in, so the menu and the file can never disagree.
/// </summary>
internal sealed class Tray : IDisposable
{
    private readonly NotifyIcon _icon;
    private IntPtr _iconHandle;

    internal Tray()
    {
        _icon = new NotifyIcon
        {
            Icon = CreateIcon(),
            Text = "VitalsCPU",
            Visible = true,
            ContextMenuStrip = new ContextMenuStrip(),
        };

        // Rebuilt on every open so the check marks always reflect the live config, with no
        // second copy of the state to keep in sync.
        _icon.ContextMenuStrip.Opening += (_, _) => BuildMenu();
    }

    internal required Func<Config> GetConfig { get; init; }

    internal required Action<Config> SetConfig { get; init; }

    internal required Func<bool> IsOverlayVisible { get; init; }

    internal required Action ToggleOverlay { get; init; }

    internal required Action OpenSettings { get; init; }

    internal required Action BuildDigest { get; init; }

    internal required Action OpenLogs { get; init; }

    internal required Action OpenConfig { get; init; }

    internal required Action Quit { get; init; }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();

        if (_iconHandle != IntPtr.Zero)
        {
            DestroyIcon(_iconHandle);
            _iconHandle = IntPtr.Zero;
        }
    }

    private void BuildMenu()
    {
        var config = GetConfig();
        var menu = _icon.ContextMenuStrip!;
        menu.Items.Clear();

        menu.Items.Add(Item("Settings…", (_, _) => OpenSettings()));
        menu.Items.Add(Item(IsOverlayVisible() ? "Hide" : "Show", (_, _) => ToggleOverlay()));
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add(SubMenu("Layout",
            Choice("Card", config.Layout == "card", () => SetConfig(config with { Layout = "card" })),
            Choice("Strip", config.Layout == "strip", () => SetConfig(config with { Layout = "strip" }))));

        menu.Items.Add(SubMenu("Opacity",
            new[] { 0.25, 0.50, 0.75, 1.00 }
                .Select(value => Choice(
                    $"{value * 100:0}%",
                    Math.Abs(config.Opacity - value) < 0.01,
                    () => SetConfig(config with { Opacity = value })))
                .ToArray()));

        menu.Items.Add(SubMenu("Corner",
            new[] { "topLeft", "top", "topRight", "bottomLeft", "bottomRight" }
                .Select(corner => Choice(
                    corner,
                    config.Corner == corner,
                    () => SetConfig(config with { Corner = corner })))
                .ToArray()));

        menu.Items.Add(SubMenu("Monitor",
            Screen.AllScreens
                .Select((screen, index) => Choice(
                    $"{index}: {screen.Bounds.Width}×{screen.Bounds.Height}{(screen.Primary ? " (primary)" : string.Empty)}",
                    config.Monitor == index,
                    () => SetConfig(config with { Monitor = index })))
                .ToArray()));

        menu.Items.Add(SubMenu("Interval",
            new[] { 500, 1000, 2000, 5000 }
                .Select(ms => Choice(
                    ms < 1000 ? $"{ms} ms" : $"{ms / 1000} s",
                    config.SampleIntervalMs == ms,
                    () => SetConfig(config with { SampleIntervalMs = ms })))
                .ToArray()));

        menu.Items.Add(SubMenu("Modules",
            Choice("CPU", config.Modules.Cpu,
                () => SetConfig(config with { Modules = config.Modules with { Cpu = !config.Modules.Cpu } })),
            Choice("Memory", config.Modules.Memory,
                () => SetConfig(config with { Modules = config.Modules with { Memory = !config.Modules.Memory } })),
            Choice("Temperature", config.Modules.Temperature,
                () => SetConfig(config with { Modules = config.Modules with { Temperature = !config.Modules.Temperature } }))));

        menu.Items.Add(SubMenu("Logging",
            Choice("Record history", config.Logging.Enabled,
                () => SetConfig(config with
                {
                    Logging = config.Logging with { Enabled = !config.Logging.Enabled },
                }))));

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Build today's digest", (_, _) => BuildDigest()));
        menu.Items.Add(Item("Open logs folder", (_, _) => OpenLogs()));
        menu.Items.Add(Item("Open config.json", (_, _) => OpenConfig()));

        menu.Items.Add(new ToolStripSeparator());

        var exePath = Environment.ProcessPath ?? string.Empty;
        menu.Items.Add(Choice("Start with Windows", StartupRegistration.IsEnabled(exePath), () =>
        {
            var enable = !StartupRegistration.IsEnabled(exePath);
            StartupRegistration.Set(enable, exePath);
            SetConfig(config with { StartWithWindows = enable });
        }));

        menu.Items.Add(Item("Exit", (_, _) => Quit()));
    }

    private static ToolStripMenuItem Item(string text, EventHandler onClick)
    {
        var item = new ToolStripMenuItem(text);
        item.Click += onClick;
        return item;
    }

    private static ToolStripMenuItem Choice(string text, bool selected, Action onClick)
    {
        var item = new ToolStripMenuItem(text) { Checked = selected };
        item.Click += (_, _) => onClick();
        return item;
    }

    private static ToolStripMenuItem SubMenu(string text, params ToolStripMenuItem[] children)
    {
        var item = new ToolStripMenuItem(text);
        item.DropDownItems.AddRange(children);
        return item;
    }

    /// <summary>
    /// Drawn rather than shipped as an .ico: three bars with the tallest in the accent, which
    /// is the widget's own visual language, and nothing binary to review in the repo.
    /// </summary>
    private Drawing.Icon CreateIcon()
    {
        using var bitmap = new Drawing.Bitmap(32, 32);

        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.Clear(Drawing.Color.Transparent);

            using var background = new Drawing.SolidBrush(Drawing.Color.FromArgb(235, 0x12, 0x17, 0x1F));
            using var ink = new Drawing.SolidBrush(Drawing.Color.FromArgb(0xE6, 0xEA, 0xF0));
            using var accent = new Drawing.SolidBrush(Drawing.Color.FromArgb(0xE8, 0xA3, 0x3D));

            graphics.FillEllipse(background, 0, 0, 31, 31);
            graphics.FillRectangle(ink, 8, 18, 4, 8);
            graphics.FillRectangle(ink, 14, 13, 4, 13);
            graphics.FillRectangle(accent, 20, 8, 4, 18);
        }

        _iconHandle = bitmap.GetHicon();
        return Drawing.Icon.FromHandle(_iconHandle);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);
}
