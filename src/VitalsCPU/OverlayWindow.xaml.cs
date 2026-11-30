using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using VitalsCPU.Interop;
using VitalsCPU.Metrics;
using VitalsCPU.Views;

namespace VitalsCPU;

public partial class OverlayWindow : Window
{
    private static readonly Color Tint = Color.FromRgb(0x12, 0x17, 0x1F);

    private Config _config = new();
    private OverlayViewModel _viewModel = new(new Config());
    private string? _appliedLayout;
    private bool _dragging;

    public OverlayWindow()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Reposition();
    }

    /// <summary>Raised when the settings gear is clicked.</summary>
    public event EventHandler? GearClicked;

    /// <summary>Raised when the close button is clicked. Means quit, not hide.</summary>
    public event EventHandler? CloseClicked;

    /// <summary>Raised when an Alt-drag finishes, with where the widget should now anchor.</summary>
    public event EventHandler<OverlayPosition>? Moved;

    /// <summary>Applies layout, opacity, monitor and corner. Safe to call on every reload.</summary>
    public void Apply(Config config)
    {
        _config = config;

        // The same view model is kept across reloads and simply handed the new settings: it
        // owns the 60-sample sparkline history, which is the one thing here that cannot be
        // rebuilt without waiting another minute. The layout control is likewise only swapped
        // when the layout actually changed.
        _viewModel.Config = config;

        if (_appliedLayout != config.Layout)
        {
            Host.Content = config.Layout == "strip" ? new StripLayout() : new CardLayout();
            _appliedLayout = config.Layout;
        }

        Host.DataContext = _viewModel;

        // One transform over the whole layout. SizeToContent then resizes the window around
        // the scaled content, so the corner placement keeps working at every size.
        var factor = ConfigStore.ScaleFactor(config.Scale);
        Host.LayoutTransform = Math.Abs(factor - 1.0) < 1e-9
            ? Transform.Identity
            : new ScaleTransform(factor, factor);

        // Opaque fill, and Root.Opacity alone decides how much of it you see — fill and text
        // together. That makes the setting literal: 100% is solid, 20% is 20%. Baking a
        // second alpha into the brush would mean "100%" never quite reached opaque.
        // On a layered window this is genuine per-pixel alpha, so at low values the desktop
        // behind reads through sharply rather than being blurred.
        Root.Background = new SolidColorBrush(Tint);
        Root.Opacity = config.Opacity;

        Reposition();
    }

    public void Update(Snapshot snapshot) => _viewModel.Apply(snapshot);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        WindowChrome.MakeClickThrough(hwnd);

        HwndSource.FromHwnd(hwnd)?.AddHook(OnWindowMessage);

        Apply(_config);
    }

    /// <summary>
    /// Answers "what is this pixel?" for every click that lands on the window: a button, a
    /// place to grab and drag, or nothing at all. "Nothing at all" is HTTRANSPARENT, which
    /// sends the click to whatever is underneath — the behaviour the whole overlay depends
    /// on, and the answer for everything below the top band.
    /// </summary>
    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmNcHitTest = 0x0084;
        const int WmLButtonUp = 0x0202;
        const int WmNcLButtonDblClk = 0x00A3;
        const int WmEnterSizeMove = 0x0231;
        const int WmExitSizeMove = 0x0232;
        const int HtTransparent = -1;
        const int HtClient = 1;
        const int HtCaption = 2;

        if (message == WmNcHitTest)
        {
            handled = true;

            // Already dragging: keep saying "caption" until the move loop ends. Windows keeps
            // hit-testing throughout the drag, and the moment this answered HTTRANSPARENT —
            // which it would as soon as the pointer left the top band — the loop lost the
            // window and the widget snapped back. Dragging by the band silently did nothing
            // until this was added; dragging with Alt worked only because Alt answers
            // HTCAPTION everywhere by accident.
            if (_dragging || WindowChrome.IsAltDown())
            {
                return new IntPtr(HtCaption);
            }

            // WM_NCHITTEST carries SCREEN pixels.
            var point = PointFromScreen(PackedPoint(lParam));

            if (ButtonAt(point) != OverlayButton.None)
            {
                return new IntPtr(HtClient);
            }

            // With click-through off, the whole widget is a handle — grab it anywhere and
            // move it, no modifier. That is the trade: Windows asks "is this pixel solid?"
            // before it delivers the click, so a surface cannot both be grabbable and let
            // clicks reach what is behind. Turn clickThrough on to get the overlay back.
            if (!_config.ClickThrough)
            {
                return new IntPtr(HtCaption);
            }

            return HitTest.IsOnDragBand(point.X, point.Y, ActualWidth, ActualHeight)
                ? new IntPtr(HtCaption)
                : new IntPtr(HtTransparent);
        }

        if (message == WmNcLButtonDblClk)
        {
            // Pretending to be a caption invites the double-click-to-maximise behaviour,
            // which on a borderless SizeToContent window just looks broken.
            handled = true;
            return IntPtr.Zero;
        }

        if (message == WmEnterSizeMove)
        {
            _dragging = true;
            return IntPtr.Zero;
        }

        if (message == WmExitSizeMove)
        {
            _dragging = false;
            PersistPosition();
            return IntPtr.Zero;
        }

        if (message == WmLButtonUp)
        {
            // WM_LBUTTONUP carries CLIENT pixels — a different space from the message above,
            // which is an easy and silent way to get this wrong.
            var dpi = VisualTreeHelper.GetDpi(this);
            var client = PackedPoint(lParam);
            var button = ButtonAt(new Point(client.X / dpi.DpiScaleX, client.Y / dpi.DpiScaleY));

            if (button != OverlayButton.None)
            {
                handled = true;

                if (button == OverlayButton.Settings)
                {
                    GearClicked?.Invoke(this, EventArgs.Empty);
                }
                else
                {
                    CloseClicked?.Invoke(this, EventArgs.Empty);
                }
            }

            return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// Takes a point already in this window's DIP space. Re-checking here as well as in the
    /// hit test is deliberate: Windows only delivers a click where the hit test said
    /// HTCLIENT, but relying on that makes this handler depend on the other one being right,
    /// and it is what decides which of the two buttons was hit anyway.
    /// </summary>
    private OverlayButton ButtonAt(Point clientDip) =>
        HitTest.At(clientDip.X, clientDip.Y, ActualWidth, ActualHeight);

    /// <summary>Unpacks the x/y pair Windows packs into lParam. Signed: x can be negative
    /// on a monitor left of the primary one.</summary>
    private static Point PackedPoint(IntPtr lParam)
    {
        var packed = lParam.ToInt32();
        return new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF));
    }

    /// <summary>
    /// Records where a drag ended, as a corner and an offset rather than raw coordinates —
    /// see <see cref="Placement.NearestCorner"/> for why. The config write comes back through
    /// the file watcher and repositions the window, which lands it exactly where it was
    /// dropped because NearestCorner is the inverse of <see cref="Placement.Compute"/>.
    /// </summary>
    private void PersistPosition()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var left = Left * dpi.DpiScaleX;
        var top = Top * dpi.DpiScaleY;
        var width = ActualWidth * dpi.DpiScaleX;
        var height = ActualHeight * dpi.DpiScaleY;

        // Which monitor it landed on is decided by the widget's centre, not its corner, so a
        // drag that straddles a seam goes where it looks like it went.
        var monitor = Placement.MonitorIndexAt(left + (width / 2), top + (height / 2));
        var (corner, offsetX, offsetY) =
            Placement.NearestCorner(Placement.ResolveMonitor(monitor), left, top, width, height);

        Moved?.Invoke(this, new OverlayPosition(monitor, corner, offsetX, offsetY));
    }

    private void Reposition()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        // Placement works in physical pixels because that is what Screen.WorkingArea reports;
        // Left and Top are DIPs. Without this conversion the overlay drifts off the corner on
        // any display that is not at 100%.
        var dpi = VisualTreeHelper.GetDpi(this);
        var area = Placement.ResolveMonitor(_config.Monitor);

        var (left, top) = Placement.Compute(
            area,
            ActualWidth * dpi.DpiScaleX,
            ActualHeight * dpi.DpiScaleY,
            _config.Corner,
            (int)(_config.Offset.X * dpi.DpiScaleX),
            (int)(_config.Offset.Y * dpi.DpiScaleY));

        Left = left / dpi.DpiScaleX;
        Top = top / dpi.DpiScaleY;
    }
}


