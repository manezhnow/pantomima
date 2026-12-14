using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Testkit;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS.Contract;

/// Rule 4 for AX (as PR 106 did for COM): every AXError and every .NET failure of an AX call becomes a
/// PlatformException that names the call. Pure: runs on every OS.
public sealed class AxTranslationTests
{
    private static readonly object[] Cases =
    [
        new object[] { (int)AXError.CannotComplete, PlatformFailure.Busy },
        new object[] { (int)AXError.InvalidUIElement, PlatformFailure.Gone },
        new object[] { (int)AXError.IllegalArgument, PlatformFailure.Gone },
        new object[] { (int)AXError.APIDisabled, PlatformFailure.PermissionDenied },
        new object[] { (int)AXError.ActionUnsupported, PlatformFailure.NoSemanticRoute },
        new object[] { (int)AXError.AttributeUnsupported, PlatformFailure.NoSemanticRoute },
        new object[] { (int)AXError.NotImplemented, PlatformFailure.NoSemanticRoute },
        new object[] { (int)AXError.ParameterizedAttributeUnsupported, PlatformFailure.NoSemanticRoute },
        new object[] { (int)AXError.NoValue, PlatformFailure.NoSemanticRoute },
        new object[] { (int)AXError.Failure, PlatformFailure.Other },
        new object[] { (int)AXError.InvalidUIElementObserver, PlatformFailure.Other },
        new object[] { (int)AXError.NotificationUnsupported, PlatformFailure.Other },
        new object[] { (int)AXError.NotEnoughPrecision, PlatformFailure.Other },
        new object[] { (int)(AXError)(-1), PlatformFailure.Other },
    ];

    [TestCaseSource(nameof(Cases))]
    [Fact("mac.ax.cannot-complete-busy")]
    public void Every_AXError_is_a_port_failure_that_names_the_call(int code, PlatformFailure expected)
    {
        var e = Assert.Throws<PlatformException>(() => Ax.Call("AXSomething", () => (AXError)code));
        Assert.Multiple(() =>
        {
            Assert.That(e!.Failure, Is.EqualTo(expected));
            Assert.That(e.Message, Does.StartWith("AXSomething: "));
        });
    }

    [Test]
    public void A_process_without_Accessibility_gets_a_hint_that_names_the_responsible_app()
    {
        var e = Ax.Translate("AXWindows", AXError.APIDisabled);
        Assert.That(e.Hint, Does.Contain("Privacy & Security > Accessibility").And.Contain("Terminal"));
    }

    [Test]
    public void Success_is_no_failure_and_Code_hands_back_the_AXError()
    {
        Assert.DoesNotThrow(() => Ax.Call("AXSomething", () => AXError.Success));
        Assert.That(Ax.Code("AXSomething", () => AXError.NoValue), Is.EqualTo(AXError.NoValue));
    }

    [Test]
    public void A_released_handle_is_Gone_and_any_other_exception_is_Other()
    {
        var released = Assert.Throws<PlatformException>(() => Ax.Code("AXRole", () => throw new ObjectDisposedException("CFRef")));
        var other = Assert.Throws<PlatformException>(() => Ax.Code("AXRole", () => throw new ArgumentException("bad")));
        Assert.Multiple(() =>
        {
            Assert.That(released!.Failure, Is.EqualTo(PlatformFailure.Gone));
            Assert.That(other!.Failure, Is.EqualTo(PlatformFailure.Other));
            Assert.That(other.Message, Does.Contain("AXRole").And.Contain("ArgumentException"));
        });
    }

    [TestCase("AXButton", null, Role.Button)]
    [TestCase("AXPopUpButton", null, Role.Combobox)]
    [TestCase("AXCheckBox", null, Role.Checkbox)]
    [TestCase("AXRadioButton", "AXTabButton", Role.Tabitem)]
    [TestCase("AXRadioButton", null, Role.Other)]
    [TestCase("AXStaticText", null, Role.Text)]
    [TestCase("AXScrollArea", null, Role.Group)]
    [TestCase("AXNoSuchRole", null, Role.Other)]
    public void Roles_follow_the_scene_parity_table(string axRole, string? axSubrole, Role expected) =>
        Assert.That(AxRoles.Map(axRole, axSubrole), Is.EqualTo(expected));

    /// Fact mac.role.listitem as check.py has it: the parent decides.
    [TestCase("AXGroup", null, "AXList", false, Role.Listitem)]
    [TestCase("AXStaticText", null, "AXList", false, Role.Listitem)]
    [TestCase("AXRow", "AXTableRow", "AXTable", true, Role.Listitem)]
    [TestCase("AXRow", "AXTableRow", "AXTable", false, Role.Row)]
    [TestCase("AXRow", "AXOutlineRow", "AXOutline", false, Role.Row)]
    [TestCase("AXRow", "AXOutlineRow", "AXOutline", true, Role.Row)]
    [TestCase("AXCell", null, "AXRow", false, Role.Cell)]
    [TestCase("AXButton", null, "AXGroup", true, Role.Button)]
    [Fact("mac.role.listitem")]
    public void The_parent_decides_list_items(string axRole, string? axSubrole, string parentRole, bool oneColumnNoHeader, Role expected) =>
        Assert.That(AxRoles.Map(axRole, axSubrole, AxRoles.ContextOf(parentRole, oneColumnNoHeader)), Is.EqualTo(expected));

    /// NSCollectionView: AXCollectionList, then an AXSectionList with a zero frame, then the items with real frames.
    /// The section stays a list, and its items are the list items (cTrader's TradeWatch and order panel tabs).
    [TestCase("AXList", "AXSectionList", "AXList", Role.List)]
    [TestCase("AXGroup", null, "AXList", Role.Listitem)]
    [Fact("mac.ax.collection-sections")]
    public void A_collection_section_is_a_list_and_its_children_are_items(string axRole, string? axSubrole, string parentRole, Role expected) =>
        Assert.That(AxRoles.Map(axRole, axSubrole, AxRoles.ContextOf(parentRole, false)), Is.EqualTo(expected));

    /// The element at the point is the target, below it, an ancestor of it (AppKit stopped above it), or something else.
    [TestCase(0, false, HitKind.Target)]
    [TestCase(2, false, HitKind.Inside)]
    [TestCase(null, true, HitKind.Inside)]
    [TestCase(null, false, HitKind.Other)]
    [Fact("mac.ax.hit-test-ancestor")]
    public void A_hit_test_that_stops_at_an_ancestor_is_on_the_target(int? onTargetAt, bool hitIsAncestor, HitKind expected) =>
        Assert.That(MacPlatform.Classify(onTargetAt, hitIsAncestor), Is.EqualTo(expected));

    [Test]
    public void The_title_bar_buttons_are_window_chrome()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AxRoles.IsWindowChrome("AXButton", "AXCloseButton"), Is.True);
            Assert.That(AxRoles.IsWindowChrome("AXButton", "AXZoomButton"), Is.True);
            Assert.That(AxRoles.IsWindowChrome("AXButton", null), Is.False);
        });
    }

    [Test]
    public void Visibility_is_the_frame_clipped_by_the_window_and_its_scroll_areas()
    {
        var window = AxTreeReader.Clip.None.Narrow(new Bounds(0, 0, 400, 400));
        var scroll = window.Narrow(new Bounds(10, 10, 200, 200));
        Assert.Multiple(() =>
        {
            Assert.That(scroll.Hides(new Bounds(20, 20, 50, 20)), Is.False, "inside");
            Assert.That(scroll.Hides(new Bounds(20, 300, 50, 20)), Is.True, "scrolled out of its scroll area, still inside the window");
            Assert.That(window.Hides(new Bounds(20, 300, 50, 20)), Is.False);
            Assert.That(scroll.Hides(new Bounds(20, 20, 0, 0)), Is.True, "empty frame");
            Assert.That(scroll.Hides(null), Is.Null, "frame not read");
        });
    }
}
