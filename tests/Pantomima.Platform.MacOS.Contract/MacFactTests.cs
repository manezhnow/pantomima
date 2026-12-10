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
            Assert.That(Count(app, """{"testId":"sheet-ok"}"""), Is.EqualTo(1), "the sheet opened once");
            Click(app, """{"testId":"sheet-ok"}""");
            ExpectStatus(app, "Sheet closed");

            Assert.That(Click(app, """{"testId":"open-modal"}""").GetProperty("route").GetString(), Is.EqualTo("press"), $"modal, round {i + 1}");
            ExpectStatus(app, "Modal open");
            Assert.That(Count(app, """{"testId":"modal-ok"}"""), Is.EqualTo(1), "the modal opened once");
            Click(app, """{"testId":"modal-ok"}""");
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

    /// A write of AXValue changes the field (the proof reads it back) but does not reach the app's
    /// handler of text changes.
    [Test]
    [Fact("mac.ax.value-fill")]
    public void A_fill_changes_the_value_but_not_the_apps_change_handler()
    {
        var app = Launch();
        var r = _s.Call("locator.fill", $$$"""{"appId":"{{{app}}}","selector":{"testId":"filter"},"value":"abc","timeoutMs":5000}""");
        Assert.That((r.GetProperty("route").GetString(), r.GetProperty("effect").GetString()), Is.EqualTo(("value", "confirmed")));
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"filter"},"condition":"text","expected":"abc","timeoutMs":1000}""");
        ExpectStatus(app, "Ready", 1000);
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
        var e = Assert.Throws<RpcErrorException>(() => Click(app, """{"testId":"twin"}""", 2000));
        Assert.That(e!.Kind, Is.EqualTo("strict"));
        Assert.That(e.Message, Does.Contain("Twin A").And.Contain("Twin B"));
        Click(app, """{"testId":"twin","name":"Twin B"}""");
        ExpectStatus(app, "Twin B");
    }
}
