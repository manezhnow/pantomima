using System.Diagnostics;
using Allure.Net.Commons;
using Pantomima.Client.NUnit;
using Pantomima.Model;

namespace Pantomima.Client.CTrader;

/// Runs one scenario body and records its time, result and focus (G7: the foreground window must not change).
/// The body is one Allure step named after the UITest, every client call in it a sub-step; when it fails, the
/// report gets cTrader's tree and a screenshot taken at that moment, before the tear-down goes back to Trade
/// (<see cref="PantomimaTest"/>).
public abstract class Scenario : PantomimaTest
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    protected static App App => CTrader.App;

    protected override App? AppUnderTest => CTrader.App;

    protected async Task Run(string id, string title, Func<Task> body)
    {
        AllureApi.AddTestParameter("UITest", id);
        AllureApi.AddLabel("feature", "cTrader gate (read-only, demo)");
        var before = await CTrader.Desktop.ForegroundAsync();
        var sw = Stopwatch.StartNew();
        string outcome = "pass";
        string? error = null;
        try
        {
            await Step(title, body);
        }
        catch (IgnoreException)
        {
            outcome = "skipped"; // S30 without its switch: not run, never a pass
            throw;
        }
        catch (Exception e)
        {
            outcome = e is InconclusiveException ? "blocked" : "fail";
            error = e is PantomimaException p ? $"{p.Kind}: {p.Message}" : e.Message;
            throw;
        }
        finally
        {
            sw.Stop();
            var after = await CTrader.Desktop.ForegroundAsync();
            CTrader.Recorder.Add(new()
            {
                ["id"] = id,
                ["title"] = title,
                ["outcome"] = outcome,
                ["seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 3),
                ["error"] = error,
                ["foregroundBefore"] = $"{before.Pid} {before.Title}",
                ["foregroundAfter"] = $"{after.Pid} {after.Title}",
                ["focusStolen"] = before.Pid != after.Pid,
                ["cursorMoved"] = before.CursorX != after.CursorX || before.CursorY != after.CursorY,
            });
        }
    }

    protected static Locator Id(string testId) => App.GetByTestId(testId);

    /// The order window, by its title (see <see cref="BehaviourIds.OrderWindowTitle"/>). A closed one stays in the
    /// tree hidden (fact win.wpf.hidden-owned-window), offscreen, so the open one is the only match on screen.
    protected static Locator OrderWindow =>
        App.Locator(new Selector(Role: Role.Window, Text: BehaviourIds.OrderWindowTitle));

    /// Whether an order window shows: a visible window other than the main one with a visible Place order.
    protected static bool OrderWindowOpen(Node t) => Tree.All(t).Any(w =>
        w.Role == Role.Window && w.TestId != BehaviourIds.MainWindow && Tree.Visible(w)
        && Tree.All(w).Any(n => n.TestId == BehaviourIds.PlaceOrder && Tree.Visible(n)));

    protected static Locator Id(string testId, string name) => App.Locator(new Selector(TestId: testId, Name: name));

    protected static Task<ActionResult> Click(Locator l) => Safety.Click(l);

    protected static Task<ActionResult> Fill(Locator l, string value) => Safety.Fill(l, value);

    protected static async Task<Node> Read() => (await App.SnapshotAsync()).Tree;

    /// The view every scenario starts from: Trade with its sidebar open, Watchlists and Positions. A click on Trade
    /// while Trade is already open folds the sidebar (5.12), so Trade is clicked only from another app, and a folded
    /// sidebar is opened by its toggle.
    protected static async Task BackToTradeAsync()
    {
        var t = await Read();
        if (!Tree.ById(t, Ids.PositionsTab).Any(Tree.Visible))
        {
            await Click(Id(Ids.TradeTab));
            await Id(Ids.PositionsTab).ExpectVisibleAsync(Timeout);
            t = await Read();
        }
        if (Tree.Text(t, Ids.SidebarToggle) == Ids.SidebarClosed)
        {
            await Click(Id(Ids.SidebarToggle));
            await ReadUntil(x => Tree.Text(x, Ids.SidebarToggle) == Ids.SidebarOpen);
        }
        await Click(Id(Ids.Watchlists));
        await Click(Id(Ids.PositionsTab));
    }

    /// Reads the tree until <paramref name="ok"/> holds or the timeout passes, and returns the last tree. The engine
    /// has no wait for "a visible match among hidden copies" or "more than N", so this one wait lives in the suite.
    /// In the report it is one step with the number of reads, not a step per snapshot.
    protected static async Task<Node> ReadUntil(Func<Node, bool> ok, TimeSpan? timeout = null)
    {
        var limit = timeout ?? Timeout;
        Node last = null!;
        await Report.Step($"read the tree until it holds (up to {limit.TotalSeconds:0.#} s)", async () =>
        {
            var end = DateTime.UtcNow + limit;
            var reads = 0;
            using (AllureSteps.Mute())
            {
                while (true)
                {
                    last = await Read();
                    reads++;
                    if (ok(last) || DateTime.UtcNow >= end) break;
                    await Task.Delay(100);
                }
            }
            if (Report.InAllureTest) AllureLifecycle.Instance.UpdateStep(s => s.parameters.Add(new Parameter { name = "reads", value = reads.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
        });
        return last;
    }

    /// Mean luminance of the window, 0..255: the theme has no text in the tree, so the theme scenario compares pixels.
    protected static async Task<double> Luminance()
    {
        var shot = await App.ScreenshotAsync();
        return Png.MeanLuminance(Convert.FromBase64String(shot.PngBase64));
    }
}

/// Keys go through the E client (keyboard.press: SendInput or CGEvent into the focused window, refused without the
/// focus). Safety: no chord here may trade; the suite sends only Escape, Control+Q (show or hide the main menu; on the
/// Mac Command+Shift+M), and Control+A (Command+A) and Backspace, which <see cref="Safety.Fill"/> and the behaviour scenarios press only into a text field.
public static class Keys
{
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Escape", "Control+Q", "Control+A", "Backspace", MacMenu, "Meta+A" };

    /// cTrader for Mac's default "Show/hide left-side menu" (Settings → Hotkeys), the twin of Control+Q.
    public const string MacMenu = "Meta+Shift+M";

    /// Select all in a text field: Command+A on the Mac.
    public static string SelectAll => OperatingSystem.IsMacOS() ? "Meta+A" : "Control+A";

    public static async Task<ActionResult> Press(App app, string chord)
    {
        if (!Allowed.Contains(chord)) Assert.Fail($"{chord}: not on the suite's list of harmless keys");
        await Safety.RequireDemoAsync(Safety.Recheck);
        return await app.PressAsync(chord);
    }

    /// Clicks the target and, for a text field, waits until the tree shows it focused; one more click if not. Keys
    /// go to whatever has the focus, so a click that missed (a folded panel, a click before the view settled) would
    /// send them to the chart, whose hotkeys change its period: without the focus the test fails and no key goes
    /// out. A tab item takes no keyboard focus in cTrader, so a click on one is only a click.
    public static async Task ClickToFocus(Locator locator, TimeSpan? timeout = null)
    {
        var id = locator.Selector.TestId!;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await Safety.Click(locator, timeout);
            Node first;
            using (AllureSteps.Mute())
                first = (await CTrader.App.SnapshotAsync()).Tree;
            if (!Tree.ById(first, id).Any(n => n.Role == Role.Textbox)) return;
            var end = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            do
            {
                Node tree;
                using (AllureSteps.Mute())
                    tree = (await CTrader.App.SnapshotAsync()).Tree;
                if (Tree.ById(tree, id).Any(n => Tree.Visible(n) && n.Focused == true)) return;
            }
            while (DateTime.UtcNow < end);
        }
        Assert.Fail($"{locator}: two clicks did not give it the keyboard focus; no keys were sent");
    }

    /// Gives <paramref name="target"/> the focus as a user does, by a pointer click (<see cref="Safety.Click"/>), then
    /// presses. The target must be one whose click changes nothing else: a text field, the tab already shown.
    public static async Task<ActionResult> PressOn(Locator target, string chord)
    {
        if (!Allowed.Contains(chord)) Assert.Fail($"{chord}: not on the suite's list of harmless keys");
        await ClickToFocus(target);
        return await Press(CTrader.App, chord);
    }
}
