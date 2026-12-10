using System.Text.Json;
using NUnit.Framework;
using Pantomima.Testkit;

namespace Pantomima.Platform.MacOS.Contract;

/// The AX facts of docs/platform-facts/macos.md that the AppKit scene's quirks screen injects, checked
/// through the driver as a client sees them.
[TestFixture]
public sealed class MacFactTests
{
    private DriverSession _s = null!;

    [OneTimeSetUp]
    public void RequireMacOS() => _ = E2E.Driver + E2E.Scene;

    [SetUp]
    public void OpenSession() => _s = E2E.Session();

    [TearDown]
    public void CloseSession() => _s.Dispose();

    private string Launch(string screen = "quirks") => _s.Call("app.launch", E2E.LaunchParams(screen)).GetProperty("appId").GetString()!;

    private JsonElement Click(string app, string selector, int timeoutMs = 10_000) =>
        _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{{{selector}}},"via":"semantic","timeoutMs":{{{timeoutMs}}}}""");

    private void ExpectStatus(string app, string text, int timeoutMs = 5000) =>
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":{{{JsonSerializer.Serialize(text)}}},"timeoutMs":{{{timeoutMs}}}}""");

    private int Count(string app, string selector) =>
        _s.Call("locator.count", $$$"""{"appId":"{{{app}}}","selector":{{{selector}}}}""").GetProperty("count").GetInt32();

    /// Waits for the alert's OK button (NSAlert lays out its own buttons: they are found by role and name);
    /// on a timeout prints the tree, so a failed run shows where the sheet or modal went.
    private void ExpectOk(string app)
    {
        try
        {
            _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"role":"button","name":"OK"},"condition":"visible","timeoutMs":5000}""");
        }
        catch (RpcErrorException)
        {
            TestContext.Out.WriteLine(_s.Call("snapshot", $$$"""{"appId":"{{{app}}}"}""").GetProperty("tree").ToString());
            throw;
        }
    }

    /// An AXPress that opens a sheet or runs a modal may come back with -25204 or -25205: the press
    /// happened all the same. The click is a success with the press route, and the window it opened is
    /// there; three times each, without a second press.
    [Test]
    [Fact("mac.ax.press-unknown-outcome")]
    public void A_press_that_opens_a_sheet_or_a_modal_is_a_press_that_happened()
    {
        var app = Launch();
        for (var i = 0; i < 3; i++)
        {
            Assert.That(Click(app, """{"testId":"open-sheet"}""").GetProperty("route").GetString(), Is.EqualTo("press"), $"sheet, round {i + 1}");
            ExpectStatus(app, "Sheet open");
            ExpectOk(app);
            Assert.That(Count(app, """{"role":"button","name":"OK"}"""), Is.EqualTo(1), "the sheet opened once");
            Click(app, """{"role":"button","name":"OK"}""");
            ExpectStatus(app, "Sheet closed");

            Assert.That(Click(app, """{"testId":"open-modal"}""").GetProperty("route").GetString(), Is.EqualTo("press"), $"modal, round {i + 1}");
            ExpectStatus(app, "Modal open");
            ExpectOk(app);
            Assert.That(Count(app, """{"role":"button","name":"OK"}"""), Is.EqualTo(1), "the modal opened once");
            Click(app, """{"role":"button","name":"OK"}""");
            ExpectStatus(app, "Modal closed");
        }
    }

    /// AXPress answers success and nothing happens: the engine does not take the code for an effect.
    [Test]
    [Fact("mac.ax.press-silent-noop")]
    public void A_press_that_does_nothing_is_not_reported_as_an_effect()
    {
        var app = Launch();
        var r = Click(app, """{"testId":"silent"}""", 5000);
        Assert.That((r.GetProperty("route").GetString(), r.GetProperty("effect").GetString()), Is.EqualTo(("press", "unverified")));
        ExpectStatus(app, "Ready", 1000);
    }

    /// An item without AX actions (no AXPress) whose AXSelected takes a write and changes nothing: the
    /// route is select, and the proof (AXSelected read back) does not hold.
    [Test]
    [Fact("mac.ax.no-action-items")]
    public void An_item_without_actions_is_selected_without_effect()
    {
        var app = Launch("effects");
        var r = Click(app, """{"testId":"pick-alpha"}""", 5000);
        Assert.That((r.GetProperty("route").GetString(), r.GetProperty("effect").GetString()), Is.EqualTo(("select", "unverified")));
        ExpectStatus(app, "Ready", 1000);
    }

    /// A write of AXValue changes the field (the proof reads it back). In an AppKit NSTextField it reaches the
    /// app's handler of text changes too; the cTrader field whose handler it does not reach stays a
    /// dogfood check of the fact.
    [Test]
    [Fact("mac.ax.value-fill")]
    public void A_fill_of_an_appkit_field_reaches_its_change_handler()
    {
        var app = Launch();
        var r = _s.Call("locator.fill", $$$"""{"appId":"{{{app}}}","selector":{"testId":"filter"},"value":"abc","timeoutMs":5000}""");
        Assert.That((r.GetProperty("route").GetString(), r.GetProperty("effect").GetString()), Is.EqualTo(("value", "confirmed")));
        ExpectStatus(app, "Filter: abc", 1000);
    }

    /// Rows go while the tree is read: a vanished row is left out, never a failed snapshot.
    [Test]
    [Fact("mac.ax.nodes-vanish")]
    public void Snapshots_of_a_table_that_changes_all_the_time_do_not_fail()
    {
        var app = Launch();
        for (var i = 0; i < 100; i++)
        {
            var snapshot = _s.Call("snapshot", $$$"""{"appId":"{{{app}}}"}""");
            Assert.That(snapshot.GetProperty("nodeCount").GetInt32(), Is.GreaterThan(0), $"snapshot {i + 1}");
        }
    }

    /// Two elements share one AXIdentifier: a selector by the test id alone is strict and names both; the
    /// name tells them apart.
    [Test]
    [Fact("mac.ax.identifier-not-unique")]
    public void A_test_id_that_two_elements_share_is_strict_and_the_name_tells_them_apart()
    {
        var app = Launch();
        var reply = _s.Raw($$$"""{"jsonrpc":"2.0","id":900,"method":"locator.click","params":{"appId":"{{{app}}}","selector":{"testId":"twin"},"via":"semantic","timeoutMs":2000}}""");
        var data = reply.GetProperty("error").GetProperty("data");
        Assert.That(data.GetProperty("kind").GetString(), Is.EqualTo("strict"));
        Assert.That(data.GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("name").GetString()), Is.EquivalentTo(new[] { "Twin A", "Twin B" }));
        Click(app, """{"testId":"twin","name":"Twin B"}""");
        ExpectStatus(app, "Twin B");
    }

    /// Runs `step`; on a failure prints the tree, so a failed run shows where the menu went.
    private void WithTree(string app, Action step)
    {
        try
        {
            step();
        }
        catch (Exception)
        {
            TestContext.Out.WriteLine(_s.Call("snapshot", $$$"""{"appId":"{{{app}}}"}""").GetProperty("tree").ToString());
            throw;
        }
    }

    private void ExpectCount(string app, string selector, int count, int timeoutMs = 5000) =>
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{{{selector}}},"condition":"count","expected":"{{{count}}}","timeoutMs":{{{timeoutMs}}}}""");

    /// The menu bar hangs on the app, not on a window: it is a root of its own, its closed menus are not
    /// read, and an item of it is found by role and name and executed.
    [Test]
    [Fact("mac.menu.bar-on-app")]
    public void An_item_of_the_menu_bar_is_found_and_executed()
    {
        var app = Launch();
        WithTree(app, () =>
        {
            Assert.That(Count(app, """{"role":"menubar"}"""), Is.EqualTo(1), "the menu bar is a root of the app");
            Assert.That(Count(app, """{"role":"menuitem","name":"Marks"}"""), Is.EqualTo(1), "its menus are items of it");
            Assert.That(Count(app, """{"role":"menuitem","name":"Mark window"}"""), Is.Zero, "a closed menu is not read");
            Click(app, """{"role":"menuitem","name":"Marks"}""");
            Click(app, """{"role":"menuitem","name":"Mark window"}""");
            _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"role":"window","name":"Pantomima Scene: quirks (marked)"},"condition":"visible","timeoutMs":5000}""");
            ExpectCount(app, """{"role":"menuitem","name":"Mark window"}""", 0);
        });
    }

    /// A pop-up menu is a window of layer 101 and an AXMenu of the app: while it is open, the app's
    /// roots have it, and its items are found and executed; closed, they are gone.
    [Test]
    [Fact("mac.menu.layer-101")]
    public void An_open_pop_up_menu_is_seen_and_its_items_are_executed()
    {
        var app = Launch();
        WithTree(app, () =>
        {
            Assert.That(Count(app, """{"role":"menuitem","name":"Mark A"}"""), Is.Zero, "no menu is open");
            Click(app, """{"testId":"open-menu"}""");
            _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"role":"menuitem","name":"Mark A"},"condition":"visible","timeoutMs":5000}""");
            Click(app, """{"role":"menuitem","name":"Mark B"}""");
            ExpectStatus(app, "Menu: Mark B");
            ExpectCount(app, """{"role":"menuitem","name":"Mark A"}""", 0);
        });
    }

    /// A press of a menu bar item (it opens the menu) and of an item of an open menu (it runs and closes
    /// it) runs AppKit's menu tracking inside AXPress: each comes back within a second, not at the end of
    /// the call's timeout, and does what it should, once.
    [Test]
    [Fact("mac.menu.press-tracks")]
    public void Presses_in_menus_come_back_within_a_second()
    {
        const int BudgetMs = 1000;
        var app = Launch();
        WithTree(app, () =>
        {
            double Timed(string what, string selector)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var reply = Click(app, selector);
                var ms = watch.Elapsed.TotalMilliseconds;
                TestContext.Out.WriteLine($"{what}: {ms:0} ms, route {reply.GetProperty("route").GetString()}, effect {reply.GetProperty("effect").GetString()}");
                return ms;
            }
            var open = Timed("open-menu button", """{"testId":"open-menu"}""");
            _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"role":"menuitem","name":"Mark A"},"condition":"visible","timeoutMs":5000}""");
            var item = Timed("pop-up menu item", """{"role":"menuitem","name":"Mark A"}""");
            ExpectStatus(app, "Menu: Mark A");
            var bar = Timed("menu bar item", """{"role":"menuitem","name":"Marks"}""");
            var barItem = Timed("menu bar menu item", """{"role":"menuitem","name":"Mark window"}""");
            _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"role":"window","name":"Pantomima Scene: quirks (marked)"},"condition":"visible","timeoutMs":5000}""");
            ExpectCount(app, """{"role":"menuitem","name":"Mark window"}""", 0);
            Assert.That(new[] { open, item, bar, barItem }, Has.All.LessThan(BudgetMs));
        });
    }
}
