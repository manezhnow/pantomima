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
        catch (Exception e) when (e is not IgnoreException)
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

    protected static Locator Id(string testId, string name) => App.Locator(new Selector(TestId: testId, Name: name));

    protected static Task<ActionResult> Click(Locator l) => Safety.Click(l);

    protected static Task<ActionResult> Fill(Locator l, string value) => Safety.Fill(l, value);

    /// For controls whose Invoke succeeds and does nothing (fact: the Algo item of the side menu).
    protected static Task<ActionResult> PointerClick(Locator l) => Safety.Click(l, ClickVia.Pointer);

    protected static async Task<Node> Read() => (await App.SnapshotAsync()).Tree;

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

/// Keys go through the E client (keyboard.press, focus-confirmed). Safety: no chord here may trade; the
/// suite sends only Escape, Control+Q (show or hide the main menu), and Control+A and Backspace, which the
/// behaviour scenarios press only into the Market Watch search field.
public static class Keys
{
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Escape", "Control+Q", "Control+A", "Backspace" };

    public static async Task<ActionResult> Press(App app, string chord)
    {
        if (!Allowed.Contains(chord)) Assert.Fail($"{chord}: not on the suite's list of harmless keys");
        await Safety.RequireDemoAsync(Safety.Recheck);
        return await app.PressAsync(chord);
    }

    /// Focuses <paramref name="target"/> (an AutomationId the deny-list allows), then presses.
    public static async Task<ActionResult> PressOn(Locator target, string chord)
    {
        if (!Allowed.Contains(chord)) Assert.Fail($"{chord}: not on the suite's list of harmless keys");
        if (target.Selector.TestId is not { } id || Safety.Forbidden.Contains(id) || Safety.AccountControls.Contains(id))
            Assert.Fail($"{target}: not a harmless focus target");
        await Safety.RequireDemoAsync(Safety.Recheck);
        return await target.PressAsync(chord, Scenario.Timeout);
    }
}
