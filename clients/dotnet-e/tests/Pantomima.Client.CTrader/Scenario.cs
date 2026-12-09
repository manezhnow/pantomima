using System.Diagnostics;
using Pantomima.Model;

namespace Pantomima.Client.CTrader;

/// Runs one scenario body and records its time, result and focus (G7: the foreground window must not change).
public abstract class Scenario
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    protected static App App => CTrader.App;

    protected static async Task Run(string id, string title, Func<Task> body)
    {
        var before = await CTrader.Desktop.ForegroundAsync();
        var sw = Stopwatch.StartNew();
        string outcome = "pass";
        string? error = null;
        try
        {
            await body();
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

    /// For controls whose Invoke succeeds and does nothing (fact: the Algo item of the side menu).
    protected static Task<ActionResult> PointerClick(Locator l) => Safety.Click(l, ClickVia.Pointer);

    protected static async Task<Node> Read() => (await App.SnapshotAsync()).Tree;

    /// Reads the tree until <paramref name="ok"/> holds or the timeout passes, and returns the last tree. The engine
    /// has no wait for "a visible match among hidden copies" or "more than N", so this one wait lives in the suite.
    protected static async Task<Node> ReadUntil(Func<Node, bool> ok, TimeSpan? timeout = null)
    {
        var end = DateTime.UtcNow + (timeout ?? Timeout);
        while (true)
        {
            var t = await Read();
            if (ok(t) || DateTime.UtcNow >= end) return t;
            await Task.Delay(100);
        }
    }

    /// Mean luminance of the window, 0..255: the theme has no text in the tree, so the theme scenario compares pixels.
    protected static async Task<double> Luminance()
    {
        var shot = await App.ScreenshotAsync();
        return Png.MeanLuminance(Convert.FromBase64String(shot.PngBase64));
    }
}

/// Keys go through the E client (keyboard.press, focus-confirmed). Safety: no chord here may trade; the
/// suite sends only Escape and Control+Q (show or hide the main menu).
public static class Keys
{
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Escape", "Control+Q" };

    public static Task<ActionResult> Press(App app, string chord)
    {
        if (!Safety.Armed) Assert.Fail("not on a demo account: no keys");
        if (!Allowed.Contains(chord)) Assert.Fail($"{chord}: not on the suite's list of harmless keys");
        return app.PressAsync(chord);
    }

    /// Focuses <paramref name="target"/> (an AutomationId the deny-list allows), then presses.
    public static Task<ActionResult> PressOn(Locator target, string chord)
    {
        if (!Safety.Armed) Assert.Fail("not on a demo account: no keys");
        if (!Allowed.Contains(chord)) Assert.Fail($"{chord}: not on the suite's list of harmless keys");
        if (target.Selector.TestId is not { } id || Safety.Forbidden.Contains(id)) Assert.Fail($"{target}: not a harmless focus target");
        return target.PressAsync(chord, Scenario.Timeout);
    }
}
