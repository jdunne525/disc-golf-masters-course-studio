namespace DgmCourseStudioManager;

/// <summary>
/// A page of rows that scrolls. Two things a plain AutoScroll panel does not do for this window:
/// <list type="bullet">
/// <item>the mouse wheel goes to the control that has focus, and a page of rows has none, so the wheel
/// did nothing and the rows below the fold could not be reached;</item>
/// <item>nothing tells the panel how tall its content is, so the page has to be laid out to its own
/// content height - see <see cref="MainForm.SizeRowPages"/>.</item>
/// </list>
/// The wheel and the keys move the same offset a person drags the scroll bar with. WinForms reports that
/// offset as a negative y once the page is scrolled: content moved up 100 px reads -100, so scrolling
/// further down makes the y smaller. The two offset helpers are static pure arithmetic so the window's
/// own self test can check them without a screen.
/// </summary>
public sealed class RowScrollPanel : Panel
{
    public const int WheelNotchPixels = 40;
    public const int KeyStepPixels = 24;

    public RowScrollPanel()
    {
        // Rows, labels and buttons stay unfocusable, so Tab lands on the page and its keys scroll it.
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
    }

    /// <summary>Where the content sits after a wheel notch. <paramref name="wheelDelta"/> is the Windows value: negative scrolls down.</summary>
    public static int WheelOffset(int autoScrollY, int wheelDelta) =>
        autoScrollY + wheelDelta / 120 * WheelNotchPixels;

    /// <summary>
    /// Where the content sits after a key. <paramref name="contentBottom"/> is the most negative offset
    /// there is, which is the content's height past the page; nothing scrolls past it or past the top.
    /// </summary>
    public static int KeyOffset(int autoScrollY, Keys key, int pageSize, int contentBottom)
    {
        var floor = Math.Min(0, contentBottom);
        var halfPage = Math.Max(KeyStepPixels, pageSize / 2);
        var moved = key switch
        {
            Keys.Down => autoScrollY - KeyStepPixels,
            Keys.Up => autoScrollY + KeyStepPixels,
            Keys.PageDown => autoScrollY - halfPage,
            Keys.PageUp => autoScrollY + halfPage,
            Keys.Home => 0,
            Keys.End => floor,
            _ => autoScrollY,
        };
        return Math.Max(floor, Math.Min(0, moved));
    }

    /// <summary>
    /// The most negative offset this page can reach: the height of its content past the page, counted down.
    /// A page whose rows hang 1588 px below the fold has a bottom of -1588, which is where End stops.
    /// </summary>
    public int ContentBottom => Controls.Count > 0 ? ClientSize.Height - Controls[^1].Bounds.Bottom : 0;

    /// <summary>Move the page by a wheel notch, never past the first row or the last one.</summary>
    public void ScrollWheel(int wheelDelta) =>
        AutoScrollPosition = new Point(AutoScrollPosition.X,
            Math.Max(ContentBottom, Math.Min(0, WheelOffset(AutoScrollPosition.Y, wheelDelta))));

    public bool ScrollKey(Keys key)
    {
        var moved = KeyOffset(AutoScrollPosition.Y, key, ClientSize.Height, ContentBottom);
        if (moved == AutoScrollPosition.Y && key is not Keys.Home and not Keys.End) return false;
        AutoScrollPosition = new Point(AutoScrollPosition.X, moved);
        return true;
    }

    /// <summary>Whether the mouse cursor, in screen coordinates, is over this page.</summary>
    public bool HoldsScreenPoint(Point screenPoint) => RectangleToScreen(ClientRectangle).Contains(screenPoint);
}
