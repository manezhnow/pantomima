using Pantomima.Model;
using Pantomima.Platform.Windows.Native;

namespace Pantomima.Platform.Windows;

/// Whether an element is on screen, from its bounds alone (fact win.uia.raw-view-only-content).
/// UIA's own IsOffscreen is not used: in cTrader's Algo view it is true for elements that are on
/// screen, and the raw view also holds hidden copies of other tabs' lists that report
/// IsOffscreen = false with empty bounds. An element is on screen when its bounds are not empty and
/// overlap its top-level window.
internal static class Visibility
{
    /// True: hidden. False: on screen. Null: the bounds were not read, so the adapter cannot tell.
    /// <paramref name="windowShown"/> false: the element is in an owned window Win32 does not show. WPF hides a
    /// closed dialog instead of destroying it, and UIA keeps it under its owner with its last bounds and
    /// IsOffscreen = false (fact win.wpf.hidden-owned-window: cTrader's order window).
    /// <paramref name="clip"/>: the bounds of the element's ancestors inside its window, intersected. An element whose
    /// centre is outside them is cut off by a parent that shrank (fact win.wpf.clipped-by-ancestor: cTrader's folded
    /// sidebar keeps its content's full bounds), and a click on that centre lands on something else.
    public static bool? IsOffscreen(UiaRect? element, UiaRect? window, bool windowShown = true, UiaRect? clip = null)
    {
        if (element is not { } e) return null;
        if (!windowShown) return true;
        if (IsEmpty(e)) return true;
        if (clip is { } c && !ContainsCentre(c, e)) return true;
        if (window is not { } w || IsEmpty(w)) return false;
        return Math.Max(e.Left, w.Left) >= Math.Min(e.Right, w.Right) || Math.Max(e.Top, w.Top) >= Math.Min(e.Bottom, w.Bottom);
    }

    public static bool IsEmpty(UiaRect r) => r.Right <= r.Left || r.Bottom <= r.Top;

    /// The clip for an element's children: its own bounds intersected with its clip. Empty or unread bounds do not
    /// clip (the raw view has containers with empty bounds around visible content).
    public static UiaRect? Clip(UiaRect? clip, UiaRect? bounds)
    {
        if (bounds is not { } b || IsEmpty(b)) return clip;
        if (clip is not { } c) return b;
        return new UiaRect { Left = Math.Max(c.Left, b.Left), Top = Math.Max(c.Top, b.Top), Right = Math.Min(c.Right, b.Right), Bottom = Math.Min(c.Bottom, b.Bottom) };
    }

    /// Whether a node's bounds clip its children: only layout containers. A WPF tab item's children are its page,
    /// outside the header its bounds cover; a menu item's or a combo box's children are their drop-downs.
    public static bool ClipsChildren(Role role) => role is Role.Other or Role.Group;

    private static bool ContainsCentre(UiaRect clip, UiaRect e)
    {
        var x = e.Left + ((e.Right - e.Left) / 2);
        var y = e.Top + ((e.Bottom - e.Top) / 2);
        return x >= clip.Left && x < clip.Right && y >= clip.Top && y < clip.Bottom;
    }
}
