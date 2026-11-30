namespace VitalsCPU;

/// <summary>Where the overlay ended up after a drag, in the terms the config stores.</summary>
public readonly record struct OverlayPosition(int Monitor, string Corner, int OffsetX, int OffsetY);

/// <summary>
/// Where the overlay sits. Everything here is in physical pixels, matching
/// <c>Screen.WorkingArea</c>; the window converts to and from DIPs itself.
/// </summary>
public static class Placement
{
    public static (double Left, double Top) Compute(
        Rectangle workingArea,
        double width,
        double height,
        string corner,
        int offsetX,
        int offsetY)
    {
        var key = corner?.ToLowerInvariant() ?? "topright";

        var left = key switch
        {
            "topright" or "bottomright" => workingArea.Right - width - offsetX,
            "top" => workingArea.Left + (workingArea.Width - width) / 2.0,
            _ => workingArea.Left + offsetX,
        };

        var top = key switch
        {
            "bottomleft" or "bottomright" => workingArea.Bottom - height - offsetY,
            _ => workingArea.Top + offsetY,
        };

        // Clamped into the monitor on purpose: clicks pass through this window, so one placed
        // off-screen is both invisible and impossible to grab back.
        return (Math.Max(workingArea.Left, left), Math.Max(workingArea.Top, top));
    }

    /// <summary>
    /// Turns a dropped position back into the corner-plus-offset the config stores.
    ///
    /// Dragging could have been stored as raw coordinates, but corner anchoring is what keeps
    /// the widget in place when the resolution changes or a monitor is unplugged — throwing
    /// that away to support dragging would trade a rare annoyance for a common one. So a drop
    /// is recorded as "this far in from the nearest corner" instead.
    /// </summary>
    public static (string Corner, int OffsetX, int OffsetY) NearestCorner(
        Rectangle workingArea, double left, double top, double width, double height)
    {
        var fromLeft = left - workingArea.Left;
        var fromRight = workingArea.Right - (left + width);
        var fromTop = top - workingArea.Top;
        var fromBottom = workingArea.Bottom - (top + height);

        var right = fromRight < fromLeft;
        var bottom = fromBottom < fromTop;

        var corner = (right, bottom) switch
        {
            (false, false) => "topLeft",
            (true, false) => "topRight",
            (false, true) => "bottomLeft",
            (true, true) => "bottomRight",
        };

        // Never negative: a widget dropped half off the screen would otherwise be pushed
        // further off every time the position is recomputed from the config.
        return (
            corner,
            (int)Math.Round(Math.Max(0, right ? fromRight : fromLeft)),
            (int)Math.Round(Math.Max(0, bottom ? fromBottom : fromTop)));
    }

    /// <summary>Index of the monitor containing a point, so a drag across displays sticks.</summary>
    public static int MonitorIndexAt(double x, double y)
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        var point = new System.Drawing.Point((int)x, (int)y);

        for (var i = 0; i < screens.Length; i++)
        {
            if (screens[i].Bounds.Contains(point))
            {
                return i;
            }
        }

        return Math.Max(0, Array.FindIndex(screens, s => s.Primary));
    }

    /// <summary>Falls back to the primary monitor when the configured one is gone.</summary>
    public static Rectangle ResolveMonitor(int index)
    {
        var screens = System.Windows.Forms.Screen.AllScreens;

        return index >= 0 && index < screens.Length
            ? screens[index].WorkingArea
            : System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
    }
}
