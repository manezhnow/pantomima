using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Bakeoff.Client;
using NUnit.Framework;

namespace Bakeoff.Conformance;

/// The one suite both spike drivers must pass. Needs BAKEOFF_DRIVER (driver executable) and
/// BAKEOFF_APP (the WPF fixture .exe on Windows, the AppKit fixture .app on macOS).
/// Without them every test is reported as failed, never silently skipped (ADR 0006 rule 13).
[TestFixture, NonParallelizable]
public sealed class ConformanceTests
{
    private static string DriverPath => Environment.GetEnvironmentVariable("BAKEOFF_DRIVER")
        ?? throw new InvalidOperationException("BAKEOFF_DRIVER is not set");
    private static string AppPath => Environment.GetEnvironmentVariable("BAKEOFF_APP")
        ?? throw new InvalidOperationException("BAKEOFF_APP is not set");

    private Driver _driver = null!;
    private App _app = null!;
    private string _platform = "";

    [SetUp]
    public async Task SetUp()
    {
        _driver = Driver.Start(DriverPath);
        _platform = (await _driver.HelloAsync())!["platform"]!.GetValue<string>();
        _app = await _driver.LaunchAsync(AppPath);
    }

    [TearDown]
    public async Task TearDown()
    {
        try { await _app.CloseAsync(); } catch (Exception e) when (e is DriverException or ObjectDisposedException or InvalidOperationException) { /* a test may have closed it or its driver */ }
        await _driver.DisposeAsync();
    }

    private static async Task<DriverException> Fails(Func<Task> action)
    {
        try { await action(); }
        catch (DriverException e) { return e; }
        throw new AssertionException("expected a driver error");
    }

    private static IEnumerable<JsonObject> Walk(JsonNode node)
    {
        yield return node.AsObject();
        foreach (var c in node["children"]?.AsArray() ?? []) foreach (var n in Walk(c!)) yield return n;
    }

    [Test]
    public async Task Hello_names_the_stack_and_platform()
    {
        var h = (await _driver.HelloAsync())!;
        Assert.That(h["stack"]!.GetValue<string>(), Is.AnyOf("rust", "dotnet"));
        Assert.That(_platform, Is.AnyOf("windows", "macos"));
        var caps = h["capabilities"]!.AsArray().Select(c => c!.GetValue<string>()).ToList();
        Assert.That(caps, Is.SupersetOf(new[] { "snapshot", "locator.click", "locator.fill", "locator.expect" }));
    }

    [Test]
    public async Task Snapshot_has_the_window_and_the_editor()
    {
        var snap = await _app.SnapshotAsync();
        var nodes = Walk(snap["tree"]!).ToList();
        Assert.That(snap["tree"]!["role"]!.GetValue<string>(), Is.EqualTo("application"));
        Assert.That(nodes.Any(n => n["role"]?.GetValue<string>() == "window" && n["name"]?.GetValue<string>() == "Pantomima Test App"));
        var editor = nodes.Single(n => n["testId"]?.GetValue<string>() == "editor");
        Assert.That(editor["role"]!.GetValue<string>(), Is.EqualTo("textbox"));
        Assert.That(editor["ref"]!.GetValue<string>(), Does.StartWith("e"));
        Assert.That(snap["nodeCount"]!.GetValue<int>(), Is.EqualTo(nodes.Count));
    }

    [Test]
    public async Task Snapshot_reads_only_the_asked_properties()
    {
        var snap = await _app.SnapshotAsync(props: []);
        foreach (var n in Walk(snap["tree"]!).Skip(1))
            Assert.That(n.Select(kv => kv.Key), Is.SubsetOf(new[] { "ref", "role", "children" }), n.ToJsonString());
    }

    [Test]
    public async Task Fill_then_click_save_updates_the_status()
    {
        var fill = await _app.GetByTestId("editor").FillAsync("hello bake-off");
        Assert.That(fill.Route, Is.EqualTo("value"));
        Assert.That(fill.Effect, Is.EqualTo("confirmed"));
        await _app.GetByTestId("save").ClickAsync();
        await _app.GetByTestId("status").ToHaveTextAsync("Saved: hello bake-off");
    }

    [Test]
    public async Task Click_waits_for_a_button_that_turns_on_later()
    {
        // Publish is enabled 800 ms after launch.
        var sw = Stopwatch.StartNew();
        var r = await _app.GetByTestId("publish").ClickAsync(5000);
        Assert.That(r.Route, Is.AnyOf("invoke", "press"));
        await _app.GetByTestId("status").ToHaveTextAsync("Published");
        Assert.That(sw.ElapsedMilliseconds, Is.LessThan(5000));
    }

    [Test]
    public async Task Click_on_a_disabled_button_times_out_at_the_deadline()
    {
        var sw = Stopwatch.StartNew();
        var e = await Fails(() => _app.GetByTestId("cancel").ClickAsync(1000));
        Assert.That(e.Kind, Is.EqualTo("timeout"));
        Assert.That(sw.ElapsedMilliseconds, Is.InRange(900, 2000));
    }

    [Test]
    public async Task Strict_violation_fails_at_once_with_candidates()
    {
        var sw = Stopwatch.StartNew();
        var e = await Fails(() => _app.GetByRole("button").ClickAsync(5000));
        Assert.That(e.Kind, Is.EqualTo("strict"));
        Assert.That(sw.ElapsedMilliseconds, Is.LessThan(1500));
        Assert.That(e.Data!["candidates"]!.AsArray().Count, Is.GreaterThan(1));
    }

    [Test]
    public async Task Click_on_a_checkbox_toggles_and_confirms()
    {
        var r = await _app.GetByTestId("wrap").ClickAsync();
        Assert.That(r.Route, Is.AnyOf("toggle", "press"));
        Assert.That(r.Effect, Is.EqualTo("confirmed"));
        var wrap = Walk((await _app.SnapshotAsync())["tree"]!).Single(n => n["testId"]?.GetValue<string>() == "wrap");
        Assert.That(wrap["checked"]!.GetValue<bool>(), Is.True);
    }

    [Test]
    public async Task Count_reads_a_long_list()
    {
        // Windows: the WPF Catalog tab (a non-virtualized ListBox). macOS: the Catalog window's NSTableView rows, opened on demand.
        // Most rows are offscreen, so wait on the count, not on the last row being visible.
        Selector rows;
        if (_platform == "windows")
        {
            await _app.Locator(new Selector(Role: "tabitem", Name: "Catalog")).ClickAsync();
            rows = new Selector(Role: "listitem", Text: "Part ");
        }
        else
        {
            await _app.GetByTestId("catalog-toggle").ClickAsync();
            rows = new Selector(Role: "row");
        }
        await _app.Locator(rows).ToHaveCountAsync(1500, 15000);
        Assert.That(await _app.Locator(rows).CountAsync(), Is.EqualTo(1500));
    }

    [Test]
    public async Task Expect_hidden_and_visible()
    {
        var sw = Stopwatch.StartNew();
        await _app.GetByTestId("no-such-thing").ToBeHiddenAsync(2000);
        Assert.That(sw.ElapsedMilliseconds, Is.LessThan(1000));
        var e = await Fails(() => _app.GetByTestId("no-such-thing").ToBeVisibleAsync(500));
        Assert.That(e.Kind, Is.EqualTo("timeout"));
        await _app.GetByTestId("save").ToBeVisibleAsync();
        await _app.GetByTestId("save").ToHaveCountAsync(1);
    }

    [Test]
    public async Task Actions_do_not_move_the_cursor()
    {
        var before = await _driver.ForegroundAsync();
        await _app.GetByTestId("editor").FillAsync("x");
        await _app.GetByTestId("save").ClickAsync();
        await _app.GetByTestId("wrap").ClickAsync();
        var after = await _driver.ForegroundAsync();
        Assert.That((after.X, after.Y), Is.EqualTo((before.X, before.Y)));
        Assert.That(after.Pid, Is.EqualTo(before.Pid));
    }

    [Test]
    public async Task Screenshot_is_a_png()
    {
        var png = await _app.ScreenshotAsync();
        Assert.That(png.Take(8), Is.EqualTo(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
        Assert.That(png.Length, Is.GreaterThan(1000));
    }

    [Test]
    public async Task Bad_input_is_a_protocol_error_not_a_crash()
    {
        var reply = await _driver.RawAsync(Encoding.UTF8.GetBytes("{not json"));
        Assert.That(JsonNode.Parse(reply!)!["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32700));
        reply = await _driver.RawAsync([0x7B, 0xFF, 0xFE, 0x7D]);
        Assert.That(JsonNode.Parse(reply!)!["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32700));
        var e = await Fails(() => _driver.CallAsync("no.such.method"));
        Assert.That(e.Code, Is.EqualTo(-32601));
        Assert.That(_driver.HasExited, Is.False);
        await _driver.HelloAsync();
    }

    [Test]
    public async Task Close_ends_the_app_and_attach_does_not_own_it()
    {
        var pid = _app.Pid;
        await _app.CloseAsync();
        await Task.Delay(500);
        Assert.That(() => Process.GetProcessById(pid).HasExited, Throws.TypeOf<ArgumentException>().Or.True);

        // A second copy, started outside the driver: attach works, close is refused.
        var outside = Process.Start(new ProcessStartInfo(_platform == "macos" && AppPath.EndsWith(".app")
            ? Path.Combine(AppPath, "Contents", "MacOS", Path.GetFileNameWithoutExtension(AppPath))
            : AppPath) { UseShellExecute = false })!;
        try
        {
            await Task.Delay(2000);
            var attached = await _driver.AttachAsync(outside.Id);
            await attached.GetByTestId("save").ToBeVisibleAsync(10000);
            var e = await Fails(() => attached.CloseAsync());
            Assert.That(e.Kind, Is.EqualTo("not_owned"));
            _app = attached; // TearDown's close then fails quietly
        }
        finally { outside.Kill(); }
    }

    [Test]
    public async Task Closing_stdin_closes_launched_apps()
    {
        var pid = _app.Pid;
        await _driver.DisposeAsync();
        await Task.Delay(1500);
        bool alive;
        try { alive = !Process.GetProcessById(pid).HasExited; } catch (ArgumentException) { alive = false; }
        Assert.That(alive, Is.False);
        Assert.That(_driver.ExitCode, Is.EqualTo(0));
        _driver = Driver.Start(DriverPath); // for TearDown
    }
}
