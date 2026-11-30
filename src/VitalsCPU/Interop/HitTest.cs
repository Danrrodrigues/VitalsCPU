namespace VitalsCPU.Interop;

public enum OverlayButton
{
    None,
    Settings,
    Close,
}

/// <summary>
/// Where the overlay is solid and where it is not. The whole window is click-through except
/// two small squares in its top-right corner, and this is the one place that decides which
/// pixel is which. Pure arithmetic in DIPs so it can be asserted without a window.
/// </summary>
public static class HitTest
{
    /// <summary>Distance of the button row from the top and right edges, in DIPs.</summary>
    public const double Inset = 4;

    /// <summary>Side of each clickable square, in DIPs. Larger than the glyph inside it.</summary>
    public const double ButtonSize = 18;

    /// <summary>Click-through gap between the two buttons, in DIPs.</summary>
    public const double Gap = 4;

    /// <summary>Total width the layouts must keep clear on the right, in DIPs.</summary>
    public const double ReservedWidth = Inset + ButtonSize + Gap + ButtonSize + Inset;

    /// <summary>
    /// Which button, if any, is under this point. Derived from the live window size on every
    /// call rather than cached: changing the scale or the layout resizes the window, and a
    /// stale hotspot would leave the buttons dead while swallowing clicks over empty pixels.
    ///
    /// Close is outermost because that is where Windows has trained everyone to look, and
    /// putting settings there would make a mis-aimed click quit the app.
    /// </summary>
    public static OverlayButton At(double xDip, double yDip, double widthDip, double heightDip)
    {
        if (yDip < Inset || yDip >= Inset + ButtonSize)
        {
            return OverlayButton.None;
        }

        var closeLeft = widthDip - Inset - ButtonSize;
        if (xDip >= closeLeft && xDip < widthDip - Inset)
        {
            return OverlayButton.Close;
        }

        var settingsLeft = closeLeft - Gap - ButtonSize;
        if (xDip >= settingsLeft && xDip < closeLeft - Gap)
        {
            return OverlayButton.Settings;
        }

        return OverlayButton.None;
    }

    /// <summary>
    /// The strip along the top is a title bar: grab it anywhere that is not a button and
    /// drag, no modifier needed. Holding Alt still makes the whole widget draggable, which
    /// is the only option when the band is under the cursor-unfriendly edge of a screen.
    ///
    /// This is the one place click-through is traded away on purpose, and it is a band about
    /// 22 dip tall — everything below it still passes clicks through untouched.
    /// </summary>
    public static bool IsOnDragBand(double xDip, double yDip, double widthDip, double heightDip) =>
        yDip >= 0
        && yDip < Inset + ButtonSize
        && At(xDip, yDip, widthDip, heightDip) == OverlayButton.None;
}
