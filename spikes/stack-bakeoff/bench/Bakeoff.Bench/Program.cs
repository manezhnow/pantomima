using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bakeoff.Client;

// Bake-off harness. Same code drives both stacks; run them alternately on the same machine.
//   bench fixture --driver <exe> --app <fixture> [--reps 100] [--other <exe or .app>] --out result.json
//   bench ctrader --driver <exe> --pid <cTrader pid> --scenario ctrader.json [--reps 20] --out result.json
var a = ParseArgs(args);
var mode = args.Length > 0 ? args[0] : "fixture";
var result = new JsonObject { ["mode"] = mode, ["startedAt"] = DateTime.UtcNow.ToString("O"), ["machine"] = Environment.MachineName };

// Cold start: process start until hello answers.
var coldStarts = new List<double>();
for (var i = 0; i < 5; i++)
{
    var sw = Stopwatch.StartNew();
    await using var d0 = Driver.Start(a["driver"]);
    var h = await d0.HelloAsync();
    coldStarts.Add(sw.Elapsed.TotalMilliseconds);
    result["stack"] = h!["stack"]!.DeepClone();
    result["platform"] = h["platform"]!.DeepClone();
    result["driverVersion"] = h["version"]?.DeepClone();
}
result["coldStartMs"] = Stats(coldStarts);
Progress("cold starts done");
result["driverBytes"] = new FileInfo(a["driver"]).Length;

await using var driver = Driver.Start(a["driver"]);
var platform = result["platform"]!.GetValue<string>();
var reps = int.Parse(a.GetValueOrDefault("reps", mode == "fixture" ? "100" : "20"));

if (mode == "fixture") await Fixture();
else await CTrader();

result["finishedAt"] = DateTime.UtcNow.ToString("O");
var json = result.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
File.WriteAllText(a.GetValueOrDefault("out", "result.json"), json);
Console.WriteLine(json);
return 0;

async Task Fixture()
{
    var launchSw = Stopwatch.StartNew();
    var app = await driver.LaunchAsync(a["app"]);
    result["launchMs"] = launchSw.Elapsed.TotalMilliseconds;
    await app.GetByTestId("save").ToBeVisibleAsync(10000);
    Progress("fixture launched");

    // Latency per operation.
    var ops = new JsonObject();
    ops["snapshot_full"] = await Time(30, () => app.SnapshotAsync());
    ops["snapshot_roles_only"] = await Time(30, () => app.SnapshotAsync(props: []));
    Progress("snapshots timed");
    ops["fill"] = await Time(50, () => app.GetByTestId("editor").FillAsync("abc " + Random.Shared.Next()));
    ops["click_save"] = await Time(50, () => app.GetByTestId("save").ClickAsync());
    ops["toggle_wrap"] = await Time(50, () => app.GetByTestId("wrap").ClickAsync());
    ops["expect_visible"] = await Time(50, () => app.GetByTestId("save").ToBeVisibleAsync());
    ops["count_buttons"] = await Time(50, () => app.GetByRole("button").CountAsync());
    ops["screenshot"] = await Time(10, () => app.ScreenshotAsync());
    Progress("small ops done");
    try
    {
        var rows = platform == "windows" ? new Selector(Role: "listitem", Text: "Part ") : new Selector(Role: "row");
        if (platform == "windows") await app.Locator(new Selector(Role: "tabitem", Name: "Catalog")).ClickAsync();
        else await app.GetByTestId("catalog-toggle").ClickAsync();
        Progress("catalog open");
        await app.Locator(rows).ToHaveCountAsync(1500, 60000);
        Progress("catalog has 1500 rows");
        ops["count_catalog_1500"] = await Time(5, () => app.Locator(rows).CountAsync());
        Progress("catalog count timed");
        ops["expect_count_1500"] = await Time(5, () => app.Locator(rows).ToHaveCountAsync(1500, 60000));
        Progress("catalog expect timed");
        ops["snapshot_full_with_catalog"] = await Time(3, () => app.SnapshotAsync());
        Progress("catalog snapshot timed");
    }
    catch (Exception e) { ops["catalog_error"] = e.Message; Progress("catalog error: " + e.Message); }
    var closeSw = Stopwatch.StartNew();
    try
    {
        if (platform == "windows") await app.Locator(new Selector(Role: "tabitem", Name: "General")).ClickAsync(60000);
        else await app.GetByTestId("catalog-toggle").ClickAsync(60000);
        ops["close_catalog_ms"] = closeSw.Elapsed.TotalMilliseconds;
    }
    catch (Exception e) { ops["close_catalog_error"] = e.Message; }
    Progress("catalog closed");
    result["latencyMs"] = ops;

    // Reliability: the scenario repeated; every failure kept with its error kind.
    var failures = new JsonArray();
    var passed = 0;
    for (var i = 0; i < reps; i++)
    {
        try
        {
            var text = $"run {i} {Guid.NewGuid():N}";
            await app.GetByTestId("editor").FillAsync(text);
            await app.GetByTestId("save").ClickAsync();
            await app.GetByTestId("status").ToHaveTextAsync("Saved: " + text);
            await app.GetByTestId("wrap").ClickAsync();
            await app.GetByTestId("wrap").ClickAsync();
            await app.GetByTestId("publish").ClickAsync();
            await app.GetByTestId("status").ToHaveTextAsync("Published");
            passed++;
        }
        catch (Exception e) { failures.Add(new JsonObject { ["rep"] = i, ["error"] = e.Message, ["kind"] = (e as DriverException)?.Kind }); }
    }
    Progress($"reliability done: {passed}/{reps}");
    result["reliability"] = new JsonObject { ["reps"] = reps, ["passed"] = passed, ["failures"] = failures };

    // Relaunch reliability: launch + first action + close, 10 times.
    var relaunchOk = 0;
    var relaunchTimes = new List<double>();
    for (var i = 0; i < 10; i++)
    {
        try
        {
            var sw = Stopwatch.StartNew();
            var x = await driver.LaunchAsync(a["app"]);
            await x.GetByTestId("editor").FillAsync("relaunch");
            await x.CloseAsync();
            relaunchTimes.Add(sw.Elapsed.TotalMilliseconds);
            relaunchOk++;
        }
        catch (Exception e) { failures.Add(new JsonObject { ["relaunch"] = i, ["error"] = e.Message }); }
    }
    Progress($"relaunch done: {relaunchOk}/10");
    result["relaunch"] = new JsonObject { ["ok"] = relaunchOk, ["of"] = 10, ["ms"] = Stats(relaunchTimes) };

    // Background: another app in front; actions on the fixture must not change foreground or cursor.
    if (a.TryGetValue("other", out var other))
    {
        var otherApp = await driver.LaunchAsync(other);
        await Task.Delay(1500);
        var before = await driver.ForegroundAsync();
        var stolen = 0; var moved = 0; var actions = 0;
        var byAction = new JsonObject { ["fill"] = 0, ["click"] = 0, ["toggle"] = 0 };
        var seen = new JsonArray();
        async Task Check(string action)
        {
            actions++;
            var now = await driver.ForegroundAsync();
            if (now.Pid != before.Pid)
            {
                stolen++;
                byAction[action] = byAction[action]!.GetValue<int>() + 1;
                if (seen.Count < 5) seen.Add(new JsonObject { ["after"] = action, ["pid"] = now.Pid, ["title"] = now.Title });
            }
            if ((now.X, now.Y) != (before.X, before.Y)) moved++;
        }
        for (var i = 0; i < 20; i++)
        {
            await app.GetByTestId("editor").FillAsync("bg " + i);
            await Check("fill");
            await app.GetByTestId("save").ClickAsync();
            await Check("click");
            await app.GetByTestId("wrap").ClickAsync();
            await Check("toggle");
        }
        var statusOk = true;
        try { await app.GetByTestId("status").ToHaveTextAsync("Saved: bg 19"); } catch { statusOk = false; }
        result["background"] = new JsonObject
        {
            ["foregroundPid"] = before.Pid, ["foregroundTitle"] = before.Title, ["drivenPid"] = app.Pid, ["otherPid"] = otherApp.Pid, ["actions"] = actions,
            ["stolenByAction"] = byAction, ["stolenSamples"] = seen,
            ["focusChangedAfterActions"] = stolen, ["cursorMovedAfterActions"] = moved, ["effectsLanded"] = statusOk,
        };
        try { await otherApp.CloseAsync(); } catch { /* ignore */ }
    }

    Progress("background done");
    // Leak: 1000 snapshots.
    var rss0 = await driver.RssBytesAsync();
    var leakSw = Stopwatch.StartNew();
    for (var i = 0; i < 1000; i++) await app.SnapshotAsync();
    var rss1 = await driver.RssBytesAsync();
    result["leak"] = new JsonObject { ["snapshots"] = 1000, ["rssBeforeBytes"] = rss0, ["rssAfterBytes"] = rss1, ["seconds"] = leakSw.Elapsed.TotalSeconds };
    Progress("leak done");
    result["failuresTotal"] = failures.Count;
    await app.CloseAsync();
}

async Task CTrader()
{
    // Scenario file: { "steps": [ { "op": "click"|"fill"|"expect"|"count"|"snapshot", "selector": {...}, "value": "...", "condition": "...", "expected": "..." } ], "warmup": [...] }
    var scenario = JsonNode.Parse(File.ReadAllText(a["scenario"]))!;
    var app = await driver.AttachAsync(int.Parse(a["pid"]));
    var perStep = new Dictionary<string, List<double>>();
    var failures = new JsonArray();
    var passed = 0;
    for (var i = 0; i < reps; i++)
    {
        var ok = true;
        foreach (var (step, idx) in scenario["steps"]!.AsArray().Select((s, k) => (s!, k)))
        {
            var key = $"{idx:D2}_{step["op"]}_{step["label"] ?? ""}";
            var sw = Stopwatch.StartNew();
            try { await Run(app, step); }
            catch (Exception e)
            {
                failures.Add(new JsonObject { ["rep"] = i, ["step"] = key, ["error"] = e.Message, ["kind"] = (e as DriverException)?.Kind });
                ok = false;
                break;
            }
            (perStep.TryGetValue(key, out var l) ? l : perStep[key] = []).Add(sw.Elapsed.TotalMilliseconds);
        }
        if (ok) passed++;
    }
    result["reliability"] = new JsonObject { ["reps"] = reps, ["passed"] = passed, ["failures"] = failures };
    var lat = new JsonObject();
    foreach (var (k, v) in perStep) lat[k] = Stats(v);
    result["latencyMs"] = lat;
    var snaps = new List<double>();
    for (var i = 0; i < 20; i++) { var sw = Stopwatch.StartNew(); await app.SnapshotAsync(); snaps.Add(sw.Elapsed.TotalMilliseconds); }
    result["snapshotMs"] = Stats(snaps);
    var rss0 = await driver.RssBytesAsync();
    for (var i = 0; i < 200; i++) await app.SnapshotAsync();
    result["leak"] = new JsonObject { ["snapshots"] = 200, ["rssBeforeBytes"] = rss0, ["rssAfterBytes"] = await driver.RssBytesAsync() };
}

static async Task Run(App app, JsonNode step)
{
    var sel = step["selector"] is JsonObject s
        ? new Selector(s["role"]?.GetValue<string>(), s["name"]?.GetValue<string>(), s["testId"]?.GetValue<string>(), s["text"]?.GetValue<string>())
        : null;
    var timeout = step["timeoutMs"]?.GetValue<int>() ?? 10000;
    switch (step["op"]!.GetValue<string>())
    {
        case "click": await app.Locator(sel!).ClickAsync(timeout); break;
        case "fill": await app.Locator(sel!).FillAsync(step["value"]!.GetValue<string>(), timeout); break;
        case "expect": await app.Locator(sel!).ExpectAsync(step["condition"]!.GetValue<string>(), step["expected"]?.GetValue<string>(), timeout); break;
        case "count": await app.Locator(sel!).CountAsync(); break;
        case "snapshot": await app.SnapshotAsync(); break;
        default: throw new InvalidOperationException("unknown op " + step["op"]);
    }
}

static void Progress(string what) => Console.Error.WriteLine($"[bench {DateTime.UtcNow:HH:mm:ss}] {what}");

static async Task<JsonObject> Time(int n, Func<Task> op)
{
    var xs = new List<double>();
    string? error = null;
    for (var i = 0; i < n; i++)
    {
        var sw = Stopwatch.StartNew();
        try { await op(); xs.Add(sw.Elapsed.TotalMilliseconds); }
        catch (Exception e) { error = e.Message; }
    }
    var o = Stats(xs);
    o["errors"] = n - xs.Count;
    if (error is not null) o["lastError"] = error;
    return o;
}

static JsonObject Stats(List<double> xs)
{
    if (xs.Count == 0) return new JsonObject { ["n"] = 0 };
    var s = xs.OrderBy(x => x).ToList();
    double P(double p) => s[Math.Min(s.Count - 1, (int)Math.Ceiling(p * s.Count) - 1)];
    return new JsonObject
    {
        ["n"] = s.Count, ["p50"] = Math.Round(P(0.5), 2), ["p95"] = Math.Round(P(0.95), 2),
        ["min"] = Math.Round(s[0], 2), ["max"] = Math.Round(s[^1], 2), ["mean"] = Math.Round(s.Average(), 2),
    };
}

static Dictionary<string, string> ParseArgs(string[] args)
{
    var d = new Dictionary<string, string>();
    for (var i = 1; i < args.Length - 1; i++)
        if (args[i].StartsWith("--")) d[args[i][2..]] = args[++i];
    return d;
}
