using System.Runtime.InteropServices;

namespace VitalsCPU.Interop;

/// <summary>
/// The Win32 side of the overlay: a window that never takes focus, never joins Alt+Tab, and
/// has rounded corners where Windows supports them. Every call here is best-effort — an
/// older Windows simply gets less chrome, never an error.
///
/// There used to be acrylic here. It was dropped: acrylic blurs what is behind and blends it
/// with a tint, so the opacity setting could only ever make the widget paler, never actually
/// see-through. Transparency now comes from a plain translucent fill that DWM composites,
/// which is what the setting claims to do.
/// </summary>
internal static class WindowChrome
{
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    private const int VkMenu = 0x12;

    /// <summary>
    /// The window never takes focus and stays out of Alt+Tab.
    ///
    /// Note what is NOT set here: <c>WS_EX_TRANSPARENT</c>. It would make clicks fall through
    /// the whole window, but it also stops the window receiving any mouse message at all,
    /// which would make the buttons unclickable and dragging impossible. Click-through is
    /// instead answered per pixel in <c>WM_NCHITTEST</c>.
    /// </summary>
    internal static void MakeClickThrough(IntPtr hwnd)
    {
        var style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        style |= WsExNoActivate | WsExToolWindow;
        SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(style));
    }

    /// <summary>
    /// Is either Alt key physically down right now?
    ///
    /// GetAsyncKeyState, not GetKeyState: the latter reports the key state as of the last
    /// message this thread processed, and this window is WS_EX_NOACTIVATE — it never has
    /// focus, so it never receives key messages and GetKeyState would always say no.
    /// </summary>
    internal static bool IsAltDown() => (GetAsyncKeyState(VkMenu) & 0x8000) != 0;

    /// <summary>Windows 11 rounded corners. A no-op everywhere else.</summary>
    internal static void RoundCorners(IntPtr hwnd)
    {
        try
        {
            var preference = DwmwcpRound;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int));
        }
        catch (Exception ex)
        {
            Log.Once("rounded-corners", $"rounded corners unavailable: {ex.Message}");
        }
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd, int attribute, ref int value, int size);
}
