using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Pantomima.Driver.Tests;

/// End to end over JSON-RPC: the real executable, the real rpc ring and engine, the fake platform.
[NonParallelizable]
public sealed class RpcSmokeTests
{
    private static JsonObject Sel(string testId) => new() { ["testId"] = testId };

    [Test]
    public async Task Hello_reports_the_dotnet_stack()
    {
        await using var d = DriverProcess.Start();
        var h = await d.ResultAsync("hello");
        Assert.That(h["stack"]!.GetValue<string>(), Is.EqualTo("dotnet"));
        Assert.That(h["capabilities"]!.AsArray().Select(c => c!.GetValue<string>()), Does.Contain("locator.click"));
    }

    [Test]
    public async Task Invalid_json_and_invalid_utf8_are_parse_errors_and_the_driver_lives_on()
    {
        await using var d = DriverProcess.Start();
        // Broken JSON, bytes that are not UTF-8, a truncated UTF-8 sequence inside a string, an unclosed array.
        byte[][] lines = ["{not json"u8.ToArray(), [0x7B, 0xFF, 0xFE, 0x7D], [(byte)'"', 0xC3, 0x28, (byte)'"'], "["u8.ToArray()];
        foreach (var bad in lines)
        {
            var reply = JsonNode.Parse(await d.RawAsync(bad))!;
            Assert.That(reply["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32700), Encoding.Latin1.GetString(bad));
            Assert.That(reply["id"], Is.Null);
        }
        Assert.That(d.HasExited, Is.False);
        await d.ResultAsync("hello");
    }

    [Test]
    public async Task Protocol_errors_have_their_codes()
    {
        await using var d = DriverProcess.Start();
        Assert.That((await d.CallAsync("no.such.method"))["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32601));
        Assert.That((await d.CallAsync("locator.count", new JsonObject { ["appId"] = "x" }))["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32602));
        Assert.That((await d.CallAsync("locator.count", new JsonObject { ["appId"] = "x", ["selector"] = new JsonObject { ["role"] = "nonsense" } }))["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32602));
        var reply = JsonNode.Parse(await d.RawAsync("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"hello\",\"params\":[1]}"u8.ToArray()))!;
        Assert.That(reply["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32602));
        reply = JsonNode.Parse(await d.RawAsync("[{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"hello\"}]"u8.ToArray()))!;
        Assert.That(reply["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32600));
        var domain = await d.CallAsync("app.close", new JsonObject { ["appId"] = "app-99" });
        Assert.That(domain["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32000));
        Assert.That(domain["error"]!["data"]!["kind"]!.GetValue<string>(), Is.EqualTo("app_not_found"));
    }

    [Test]
    public async Task Notifications_get_no_reply()
    {
        await using var d = DriverProcess.Start();
        // A notification (no id) and then a request: the only reply is the request's.
        var reply = await d.RawAsync("{\"jsonrpc\":\"2.0\",\"method\":\"hello\"}\n{\"jsonrpc\":\"2.0\",\"id\":\"x\",\"method\":\"hello\"}"u8.ToArray());
        Assert.That(JsonNode.Parse(reply)!["id"]!.GetValue<string>(), Is.EqualTo("x"));
    }

    [Test]
    public async Task The_fixture_scenario_runs_end_to_end()
    {
        await using var d = DriverProcess.Start();
        var app = await d.ResultAsync("app.launch", new JsonObject { ["path"] = DriverProcess.FakeApp });
        var appId = app["appId"]!.GetValue<string>();
        JsonObject P(JsonObject? sel = null) => new() { ["appId"] = appId, ["selector"] = sel };

        var fill = await d.ResultAsync("locator.fill", new JsonObject { ["appId"] = appId, ["selector"] = Sel("editor"), ["value"] = "hello" });
        Assert.That(fill.ToJsonString(), Is.EqualTo("""{"route":"value","effect":"confirmed"}"""));
        await d.ResultAsync("locator.click", P(Sel("save")));
        await d.ResultAsync("locator.expect", new JsonObject { ["appId"] = appId, ["selector"] = Sel("status"), ["condition"] = "text", ["expected"] = "Saved: hello" });
        var toggle = await d.ResultAsync("locator.click", P(Sel("wrap")));
        Assert.That(toggle.ToJsonString(), Is.EqualTo("""{"route":"toggle","effect":"confirmed"}"""));

        var strict = await d.CallAsync("locator.click", P(new JsonObject { ["role"] = "button" }));
        Assert.That(strict["error"]!["data"]!["kind"]!.GetValue<string>(), Is.EqualTo("strict"));
        Assert.That(strict["error"]!["data"]!["candidates"]!.AsArray(), Has.Count.EqualTo(3));

        var sw = Stopwatch.StartNew();
        var timeout = await d.CallAsync("locator.click", new JsonObject { ["appId"] = appId, ["selector"] = Sel("cancel"), ["timeoutMs"] = 600 });
        Assert.That(timeout["error"]!["data"]!["kind"]!.GetValue<string>(), Is.EqualTo("timeout"));
        Assert.That(timeout["error"]!["data"]!["last"]!["reason"]!.GetValue<string>(), Does.Contain("disabled"));
        Assert.That(sw.ElapsedMilliseconds, Is.InRange(550, 1100));

        await d.ResultAsync("locator.click", P(new JsonObject { ["role"] = "tabitem", ["name"] = "Catalog" }));
        var count = await d.ResultAsync("locator.count", P(new JsonObject { ["role"] = "listitem", ["text"] = "Part " }));
        Assert.That(count["count"]!.GetValue<int>(), Is.EqualTo(1500));

        var snap = await d.ResultAsync("snapshot", new JsonObject { ["appId"] = appId, ["props"] = new JsonArray() });
        Assert.That(snap["nodeCount"]!.GetValue<int>(), Is.GreaterThan(1500));
        Assert.That(snap["tree"]!["children"]![0]!.AsObject().Select(kv => kv.Key), Is.EquivalentTo(new[] { "ref", "role", "children" }));

        var png = Convert.FromBase64String((await d.ResultAsync("window.screenshot", new JsonObject { ["appId"] = appId }))["pngBase64"]!.GetValue<string>());
        Assert.That(png.Take(4), Is.EqualTo(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
        Assert.That((await d.ResultAsync("driver.stats"))["rssBytes"]!.GetValue<long>(), Is.GreaterThan(0));
        await d.ResultAsync("app.close", new JsonObject { ["appId"] = appId });
    }

    [Test]
    public async Task Closing_stdin_closes_launched_apps_and_exits_0()
    {
        var d = DriverProcess.Start();
        var pid = (await d.ResultAsync("app.launch", new JsonObject { ["path"] = DriverProcess.FakeApp }))["pid"]!.GetValue<int>();
        Assert.That(Alive(pid), Is.True);
        await d.CloseStdinAndWaitAsync();
        Assert.That(d.ExitCode, Is.Zero, d.Stderr);
        Assert.That(Alive(pid), Is.False);
        await d.DisposeAsync();
    }

    [Test]
    public async Task Attached_apps_are_not_closed()
    {
        using var outside = Process.Start(DriverProcess.FakeApp)!;
        try
        {
            await using (var d = DriverProcess.Start())
            {
                var appId = (await d.ResultAsync("app.attach", new JsonObject { ["pid"] = outside.Id }))["appId"]!.GetValue<string>();
                var e = await d.CallAsync("app.close", new JsonObject { ["appId"] = appId });
                Assert.That(e["error"]!["data"]!["kind"]!.GetValue<string>(), Is.EqualTo("not_owned"));
            }
            Assert.That(outside.HasExited, Is.False, "closing the driver leaves attached apps alone");
        }
        finally
        {
            outside.Kill();
        }
    }

    private static bool Alive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
