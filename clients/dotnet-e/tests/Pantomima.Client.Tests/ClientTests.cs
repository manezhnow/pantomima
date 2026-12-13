using System.Text.Json;
using Pantomima.Model;
using Pantomima.Protocol;

namespace Pantomima.Client.Tests;

/// The walking skeleton from the client's side (ADR 0006, phase 1): C# client, stdio, JSON-RPC,
/// engine and platform port, on the fake scene.
public sealed class ClientTests
{
    private Desktop _desktop = null!;
    private App _app = null!;

    [SetUp]
    public async Task Open()
    {
        _desktop = await TestHost.LaunchAsync();
        _app = await _desktop.LaunchAppAsync(TestHost.Scene);
    }

    [TearDown]
    public async Task Close() => await _desktop.DisposeAsync();

    [Test]
    public void Hello_tells_the_platform_and_the_capabilities()
    {
        Assert.That(_desktop.Driver.Platform, Is.EqualTo("fake"));
        Assert.That(_desktop.Driver.Capabilities, Does.Contain("locator.click"));
    }

    [Test]
    public async Task Click_goes_through_every_ring_and_its_effect_shows_in_the_scene()
    {
        await _app.GetByTestId("editor").FillAsync("hello");
        var click = await _app.GetByRole(Role.Button, "Save").ClickAsync();
        Assert.That(click.Route, Is.EqualTo(Route.Invoke));
        await _app.GetByTestId("status").ExpectTextAsync("Saved: hello");
    }

    /// Rule 15: the builder makes the selectors of the shared corpus (protocol/selectors.corpus.json),
    /// and a scoped locator acts through the engine.
    [Test]
    public async Task Scoped_locators_build_the_corpus_selectors_and_act()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Pantomima.E.slnx"))) root = root.Parent!;
        using var corpus = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "protocol", "selectors.corpus.json")));
        string Text(string name) => corpus.RootElement.GetProperty("cases").EnumerateArray()
            .Single(c => c.GetProperty("name").GetString() == name).GetProperty("text").GetString()!;

        Assert.That(_app.Locator(new Selector(TestId: "chart", Name: "GBPUSD")).GetByTestId("tf").Selector.ToString(), Is.EqualTo(Text("within one chart")));
        Assert.That(_app.Locator(new Selector(TestId: "chart", Name: "GBPUSD")).GetByTestId("dialog").GetByTestId("ok").Selector.ToString(),
            Is.EqualTo(Text("within chains")));
        Assert.That(_app.GetByRole(Role.Group).GetByTestId("x").Selector.Within, Is.EqualTo(new Selector(Role: Role.Group)));
        Assert.That(_app.GetByName("ChartContainerViewModel").Has(new Selector(TestId: "sym", Name: "GBPUSD")).GetByTestId("tf").Selector.ToString(),
            Is.EqualTo(Text("has: the chart whose symbol is GBPUSD")));

        var click = await _app.GetByRole(Role.Window).GetByTestId("wrap").ClickAsync();
        Assert.That(click, Is.EqualTo(new ActionResult(Route.Toggle, Effect.Confirmed)));
    }

    [Test]
    public async Task Click_on_a_checkbox_is_confirmed_by_the_engine()
    {
        var click = await _app.GetByTestId("wrap").ClickAsync();
        Assert.That(click, Is.EqualTo(new ActionResult(Route.Toggle, Effect.Confirmed)));
        await _app.GetByTestId("status").ExpectTextAsync("Word wrap: on");
    }

    [Test]
    public async Task Click_waits_in_the_engine_until_the_button_is_enabled()
    {
        await _app.GetByName("Publish").ClickAsync(TimeSpan.FromSeconds(5));
        await _app.GetByTestId("status").ExpectTextAsync("Published");
    }

    [Test]
    public async Task Keys_go_to_the_focused_editor_and_a_bad_key_is_a_protocol_error()
    {
        var editor = _app.GetByTestId("editor");
        Assert.That(await editor.TypeAsync("hello"), Is.EqualTo(new ActionResult(Route.Keys, Effect.Unverified)));
        await editor.PressAsync("Mod+A");
        await _app.TypeAsync("bye");
        await _app.PressAsync("Backspace");
        await editor.ExpectTextAsync("by");
        var e = Assert.ThrowsAsync<PantomimaException>(() => _app.PressAsync("ф"));
        Assert.That(e!.Code, Is.EqualTo(-32602));
    }

    [Test]
    public async Task Count_and_expect_count()
    {
        Assert.That(await _app.GetByRole(Role.Button).CountAsync(), Is.EqualTo(3));
        await _app.GetByRole(Role.Button).ExpectCountAsync(3);
        await _app.GetByTestId("save").ExpectVisibleAsync();
        await _app.GetByTestId("save").ExpectEnabledAsync();
        await _app.GetByTestId("no-such-element").ExpectHiddenAsync();
    }

    [Test]
    public async Task Snapshot_screenshot_foreground_and_stats()
    {
        var snapshot = await _app.SnapshotAsync();
        Assert.That(All(snapshot.Tree).Select(n => n.TestId), Does.Contain("save"));
        var png = await _app.ScreenshotAsync();
        Assert.That(Convert.FromBase64String(png.PngBase64)[1..4], Is.EqualTo("PNG"u8.ToArray()));
        Assert.That((await _desktop.ForegroundAsync()).Pid, Is.EqualTo(_app.Pid));
        Assert.That(await _desktop.StatsAsync(), Is.Not.Null);
    }

    [Test]
    public async Task A_domain_error_is_an_exception_with_its_kind_and_what_the_engine_saw()
    {
        var e = Assert.ThrowsAsync<PantomimaException>(() => _app.GetByTestId("cancel").ClickAsync(TimeSpan.FromMilliseconds(300)));
        Assert.That(e!.Code, Is.EqualTo(PantomimaException.DomainError));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.Timeout));
        Assert.That(e.Method, Is.EqualTo("locator.click"));
        Assert.That(e.Last, Is.Not.Null);
        Assert.That(e.Message, Does.StartWith("locator.click: "));
        await Task.CompletedTask;
    }

    [Test]
    public void A_failed_expect_is_an_exception_not_a_false()
    {
        var e = Assert.ThrowsAsync<PantomimaException>(() => _app.GetByTestId("status").ExpectTextAsync("never", TimeSpan.FromMilliseconds(200)));
        Assert.That(e!.Kind, Is.EqualTo(ErrorKind.Timeout));
    }

    [Test]
    public void A_missing_app_is_app_not_found()
    {
        var e = Assert.ThrowsAsync<PantomimaException>(() => _desktop.LaunchAppAsync("/no/such/pantomima-app"));
        Assert.That(e!.Kind, Is.EqualTo(ErrorKind.AppNotFound));
    }

    [Test]
    public async Task A_closed_app_is_gone()
    {
        await _app.CloseAsync();
        var e = Assert.ThrowsAsync<PantomimaException>(() => _app.GetByTestId("save").CountAsync());
        Assert.That(e!.Kind, Is.EqualTo(ErrorKind.AppNotFound));
    }

    [Test]
    public void An_invalid_selector_reaches_the_test_as_an_exception()
    {
        var e = Assert.ThrowsAsync<PantomimaException>(() => _app.Locator(new Selector()).ClickAsync());
        Assert.That(e!.Code, Is.EqualTo(-32602));
        Assert.That(e.Kind, Is.Null);
        Assert.That(e.Message, Does.Contain("selector"));
    }

    [Test]
    public async Task Calls_may_overlap_and_each_gets_its_own_reply()
    {
        var calls = Enumerable.Range(0, 20).Select(i => i % 2 == 0 ? _app.GetByRole(Role.Button).CountAsync() : _app.GetByTestId("save").CountAsync());
        var counts = await Task.WhenAll(calls);
        Assert.That(counts.Where((_, i) => i % 2 == 0), Is.All.EqualTo(3));
        Assert.That(counts.Where((_, i) => i % 2 == 1), Is.All.EqualTo(1));
    }

    /// A cancelled call is cancelled in the driver too ($/cancel): the engine runs one call at a time, so a wait
    /// that went on there would hold every later call until its own timeout (found by cTrader scenario S18).
    [Test]
    public async Task A_cancelled_wait_stops_in_the_driver_and_the_next_call_answers_at_once()
    {
        await using var desktop = await TestHost.LaunchAsync("--real-clock");
        var app = await desktop.LaunchAppAsync(TestHost.Scene);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // Awaited, not Assert.CatchAsync: that one blocks a pool thread, and on a busy runner the cancellation
        // callback then waits for a thread (2.25 s on windows-latest). The bounds only have to be far below the 30 s
        // wait that a call left running in the driver would cost.
        try
        {
            await app.GetByTestId("no-such-element").ExpectVisibleAsync(TimeSpan.FromSeconds(30), cts.Token);
            Assert.Fail("the wait was not cancelled");
        }
        catch (OperationCanceledException)
        {
        }
        Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)), "the client returns when the token fires");
        sw.Restart();
        Assert.That(await app.GetByTestId("save").CountAsync(), Is.EqualTo(1));
        Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)), "the next call is not queued behind the cancelled 30 s wait");
    }

    private static IEnumerable<Node> All(Node n) => n.Children.SelectMany(All).Prepend(n);

    /// The driver leaves null fields out; the strict reader must still accept what it wrote.
    [Test]
    public void Results_with_null_fields_survive_the_wire()
    {
        var stats = new StatsResult(1, null);
        Assert.That(JsonSerializer.Deserialize(JsonSerializer.Serialize(stats, ProtocolJson.Default.StatsResult), ProtocolJson.Default.StatsResult), Is.EqualTo(stats));
        var data = new ErrorData(ErrorKind.Strict, "two matches") { Candidates = [new Candidate(Role.Button, null, null)] };
        var back = JsonSerializer.Deserialize(JsonSerializer.Serialize(data, ProtocolJson.Default.ErrorData), ProtocolJson.Default.ErrorData)!;
        Assert.That(back.Candidates![0], Is.EqualTo(data.Candidates[0]));
    }

    [Test]
    public void The_client_covers_every_method_of_the_registry() =>
        Assert.That(Wire.All.Select(m => m.Name), Is.EquivalentTo(Registry.Methods.Select(m => m.Name)));
}

/// The driver process itself: start, failure to start, exit.
public sealed class DriverProcessTests
{
    [Test]
    public void A_missing_driver_says_how_to_point_at_one()
    {
        var e = Assert.ThrowsAsync<DriverConnectionException>(() => Desktop.LaunchAsync(new DriverOptions { Path = "/no/such/pantomima-driver" }));
        Assert.That(e!.Message, Does.Contain("PANTOMIMA_DRIVER"));
    }

    [Test]
    public void A_driver_that_exits_fails_the_call_with_its_exit_code_and_log()
    {
        var e = Assert.ThrowsAsync<DriverConnectionException>(() => TestHost.LaunchAsync("exit"));
        Assert.That(e!.Message, Does.Contain("hello").And.Contain("code 3").And.Contain("asked to exit"));
    }

    [Test]
    public async Task Dispose_closes_the_driver_and_later_calls_fail_without_hanging()
    {
        var desktop = await TestHost.LaunchAsync();
        var app = await desktop.LaunchAppAsync(TestHost.Scene);
        await desktop.DisposeAsync();
        Assert.ThrowsAsync<DriverConnectionException>(() => app.GetByTestId("save").CountAsync());
        await desktop.DisposeAsync();
    }

    [Test]
    public async Task An_observer_sees_each_call_with_its_selector_and_how_it_ended()
    {
        await using var desktop = await TestHost.LaunchAsync();
        var app = await desktop.LaunchAppAsync(TestHost.Scene);
        var seen = new Recording();
        desktop.Observer = seen;
        await app.GetByTestId("save").ClickAsync();
        Assert.ThrowsAsync<PantomimaException>(() => app.GetByTestId("cancel").ClickAsync(TimeSpan.FromMilliseconds(100)));
        await app.SnapshotAsync();
        desktop.Observer = null;
        await app.SnapshotAsync();

        Assert.That(seen.Calls, Is.EqualTo(new[]
        {
            "locator.click {testId=\"save\"} ActionResult",
            "locator.click {testId=\"cancel\"} PantomimaException",
            "snapshot  SnapshotResult",
        }));
    }

    private sealed class Recording : ICallObserver
    {
        public List<string> Calls { get; } = [];

        public ICallScope Started(MethodSpec method, object request, Selector? target) => new Scope(this, $"{method.Name} {target}");

        private sealed class Scope(Recording r, string call) : ICallScope
        {
            public void Succeeded(object result) => r.Calls.Add($"{call} {result.GetType().Name}");

            public void Failed(Exception exception) => r.Calls.Add($"{call} {exception.GetType().Name}");
        }
    }

    [Test]
    public async Task A_cancelled_call_does_not_break_the_connection()
    {
        await using var desktop = await TestHost.LaunchAsync();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        Assert.CatchAsync<OperationCanceledException>(() => desktop.StatsAsync(cts.Token));
        Assert.That((await desktop.LaunchAppAsync(TestHost.Scene)).Id, Is.Not.Empty);
    }
}
