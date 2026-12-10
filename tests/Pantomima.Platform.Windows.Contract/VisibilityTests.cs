using Pantomima.Model;
using Pantomima.Platform.Windows.Native;
using Pantomima.Testkit;

namespace Pantomima.Platform.Windows.Contract;

/// Visibility from bounds (fact win.uia.raw-view-only-content): UIA's IsOffscreen is not trusted.
[TestFixture]
[Fact("win.uia.raw-view-only-content")]
public sealed class VisibilityTests
{
    private static UiaRect R(int l, int t, int r, int b) => new() { Left = l, Top = t, Right = r, Bottom = b };

    private static readonly UiaRect Window = R(100, 100, 500, 400);

    [Test]
    public void Bounds_inside_the_window_are_on_screen() => Assert.That(Visibility.IsOffscreen(R(120, 140, 200, 160), Window), Is.False);

    [Test]
    public void Bounds_partly_inside_the_window_are_on_screen() => Assert.That(Visibility.IsOffscreen(R(450, 380, 600, 450), Window), Is.False);

    [Test]
    public void Empty_bounds_are_hidden_copies() => Assert.That(Visibility.IsOffscreen(R(0, 0, 0, 0), Window), Is.True);

    [Test]
    public void Bounds_outside_the_window_are_offscreen() => Assert.That(Visibility.IsOffscreen(R(600, 100, 700, 130), Window), Is.True);

    [Test]
    public void Bounds_that_only_touch_the_window_edge_are_offscreen() => Assert.That(Visibility.IsOffscreen(R(500, 100, 600, 130), Window), Is.True);

    [Test]
    public void Unread_bounds_are_unknown() => Assert.That(Visibility.IsOffscreen(null, Window), Is.Null);

    [Test]
    public void Without_a_window_only_empty_bounds_are_offscreen()
    {
        Assert.That(Visibility.IsOffscreen(R(10, 10, 20, 20), null), Is.False);
        Assert.That(Visibility.IsOffscreen(R(10, 10, 10, 20), null), Is.True);
    }

    /// cTrader's order window after Escape: hidden by WPF, still under its owner in UIA with its bounds and
    /// IsOffscreen = false, so its Place order button looked visible and the next order window made every
    /// selector of it strict (cTrader scenario S26).
    [Test]
    [Fact("win.wpf.hidden-owned-window")]
    public void Bounds_inside_a_window_that_Win32_does_not_show_are_offscreen() =>
        Assert.That(Visibility.IsOffscreen(R(120, 140, 200, 160), Window, windowShown: false), Is.True);

    /// cTrader's folded sidebar: the panel shrinks to its 39 px strip of app icons, its content keeps its full
    /// bounds and IsOffscreen = false, so the Market Watch search looked visible and a pointer click on its
    /// centre landed on the chart beside the strip (cTrader scenarios S19, S03, S12).
    [Test]
    [Fact("win.wpf.clipped-by-ancestor")]
    public void Bounds_whose_centre_is_outside_an_ancestor_are_offscreen() =>
        Assert.That(Visibility.IsOffscreen(R(105, 195, 340, 214), Window, clip: R(100, 100, 139, 400)), Is.True);

    [Test]
    public void Bounds_whose_centre_is_inside_every_ancestor_are_on_screen() =>
        Assert.That(Visibility.IsOffscreen(R(105, 195, 340, 214), Window, clip: R(100, 100, 480, 400)), Is.False);

    /// A WPF tab item's UIA children are its page, below the header the item's bounds cover (cTrader's Positions
    /// grid under PositionsTab_AId), so only layout containers clip; a header-like item does not.
    [Test]
    [Fact("win.wpf.clipped-by-ancestor")]
    public void Only_layout_containers_clip_their_children()
    {
        Assert.That(Visibility.ClipsChildren(Role.Other), Is.True);
        Assert.That(Visibility.ClipsChildren(Role.Group), Is.True);
        Assert.That(Visibility.ClipsChildren(Role.Tabitem), Is.False);
        Assert.That(Visibility.ClipsChildren(Role.Menuitem), Is.False);
        Assert.That(Visibility.ClipsChildren(Role.Combobox), Is.False);
        Assert.That(Visibility.ClipsChildren(Role.Window), Is.False);
    }
}
