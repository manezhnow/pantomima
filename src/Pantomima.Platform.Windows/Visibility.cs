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
    public static bool? IsOffscreen(UiaRect? element, UiaRect? window, bool windowShown = true)
    {
        if (element is not { } e) return null;
        if (!windowShown) return true;
        if (IsEmpty(e)) return true;
        if (window is not { } w || IsEmpty(w)) return false;
        return Math.Max(e.Left, w.Left) >= Math.Min(e.Right, w.Right) || Math.Max(e.Top, w.Top) >= Math.Min(e.Bottom, w.Bottom);
    }

    public static bool IsEmpty(UiaRect r) => r.Right <= r.Left || r.Bottom <= r.Top;
}
