using System.Diagnostics;
using System.IO.Pipelines;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Pantomima.Engine;
using Pantomima.Ports;
using Pantomima.Rpc;
using Pantomima.Testkit;

namespace Pantomima.Mcp.Tests;

/// The MCP server end to end: the SDK's client talks to <see cref="McpStdio"/> over in-memory streams,
/// on the scene platform. The same engine host serves a JSON-RPC connection next to it.
[NonParallelizable]
public sealed class McpServerTests
{
    private sealed class RealClock : IClock
    {
        public TimeSpan Now => Stopwatch.GetElapsedTime(0);

        public void Sleep(TimeSpan duration) => Thread.Sleep(duration);
    }

    private EngineHost _host = null!;
    private ScenePlatform _scene = null!;
    private Task _server = null!;
    private CancellationTokenSource _stop = null!;
    private McpClient _client = null!;

    private async Task Start(IClock clock)
    {
        _scene = new ScenePlatform(clock);
        _host = new EngineHost(new Automation(_scene, _scene.Processes, clock, EngineOptions.Default), TextWriter.Null);
        var toServer = new Pipe();
        var toClient = new Pipe();
        _stop = new CancellationTokenSource();
        _server = McpStdio.ServeAsync(_host, toServer.Reader.AsStream(), toClient.Writer.AsStream(), _stop.Token);
        _client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()));
    }

    [TearDown]
    public async Task Stop()
    {
        await _client.DisposeAsync();
        await _stop.CancelAsync();
        try
        {
            await _server;
        }
        catch (OperationCanceledException)
        {
            // stopped
        }
        _host.Shutdown(TimeSpan.FromSeconds(10), "test");
        _host.Dispose();
        _stop.Dispose();
    }

    private async Task<CallToolResult> Call(string tool, object args, CancellationToken cancel = default) =>
        await _client.CallToolAsync(tool, JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args)), cancellationToken: cancel);

    private static string Text(CallToolResult r) => string.Concat(r.Content.OfType<TextContentBlock>().Select(t => t.Text));

    private async Task<string> Launch()
    {
        var r = await Call("app_launch", new { path = ScenePlatform.ScenePath });
        Assert.That(r.IsError, Is.Not.True, Text(r));
        return JsonElement.Parse(Text(r)).GetProperty("appId").GetString()!;
    }

    [Test]
    public async Task Lists_the_tools_of_the_catalog()
    {
        await Start(new FakeClock());
        var tools = await _client.ListToolsAsync();
        Assert.That(tools.Select(t => t.Name), Is.EquivalentTo(McpCatalog.All.Select(t => t.Tool.Name)));
        Assert.That(tools.Select(t => t.Name), Does.Contain("locator_click").And.Contain("snapshot").And.Contain("ref_click").And.Not.Contain("driver_stats"));
    }

    [Test]
    public async Task A_registry_tool_calls_the_engine_like_json_rpc()
    {
        await Start(new FakeClock());
        var app = await Launch();
        var fill = await Call("locator_fill", new { appId = app, selector = new { testId = "editor" }, value = "Ada" });
        Assert.That(fill.IsError, Is.Not.True, Text(fill));
        Assert.That(JsonElement.Parse(Text(fill)).GetProperty("effect").GetString(), Is.EqualTo("confirmed"));
        var expect = await Call("locator_expect", new { appId = app, selector = new { testId = "editor" }, condition = "text", expected = "Ada" });
        Assert.That(expect.IsError, Is.Not.True, Text(expect));
    }

    [Test]
    public async Task Snapshot_is_text_with_refs_and_ref_click_acts_on_one()
    {
        await Start(new FakeClock());
        var app = await Launch();
        var snapshot = Text(await Call("snapshot", new { appId = app }));
        var line = snapshot.Split('\n').Single(l => l.Contains("[testId=save]", StringComparison.Ordinal));
        Assert.That(line, Does.StartWith("    - button \"Save\""));
        var reference = line[(line.IndexOf("[ref=", StringComparison.Ordinal) + 5)..^1];
        var click = await Call("ref_click", new { appId = app, @ref = reference });
        Assert.That(click.IsError, Is.Not.True, Text(click));
    }

    [Test]
    public async Task A_click_without_a_semantic_route_is_refused_unless_the_agent_asks_for_the_pointer()
    {
        // ADR 0009, the agent path: no silent pointer click that would move the user's cursor.
        await Start(new FakeClock());
        var app = await Launch();
        var r = await Call("locator_click", new { appId = app, selector = new { testId = "status" } });
        Assert.That(r.IsError, Is.True);
        Assert.That(Text(r), Does.StartWith("no_semantic_route: "));
        var pointer = await Call("locator_click", new { appId = app, selector = new { testId = "status" }, via = "pointer" });
        Assert.That(pointer.IsError, Is.Not.True, Text(pointer));
        Assert.That(JsonElement.Parse(Text(pointer)).GetProperty("route").GetString(), Is.EqualTo("pointer"));
    }

    [Test]
    public async Task An_ambiguous_selector_fails_with_a_unique_selector_per_candidate()
    {
        await Start(new FakeClock());
        var app = await Launch();
        var r = await Call("locator_click", new { appId = app, selector = new { role = "button" } });
        Assert.That(r.IsError, Is.True);
        var text = Text(r);
        Assert.That(text, Does.StartWith("strict: "));
        Assert.That(text, Does.Contain("candidates (use the selector of the one you mean):"));
        Assert.That(text, Does.Contain("""- button "Save": {"testId":"save"}"""));
    }

    [Test]
    public async Task Errors_are_tool_errors_with_the_kind()
    {
        await Start(new FakeClock());
        var r = await Call("locator_count", new { appId = "app-9", selector = new { role = "button" } });
        Assert.That(r.IsError, Is.True);
        Assert.That(Text(r), Does.StartWith("app_not_found: "));
        var bad = await Call("locator_count", new { appId = "app-9" });
        Assert.That(Text(bad), Does.StartWith("invalid arguments: "));
    }

    [Test]
    public async Task An_mcp_session_and_a_json_rpc_client_share_the_apps_but_not_the_refs()
    {
        await Start(new FakeClock());
        var app = await Launch();
        var snapshot = Text(await Call("snapshot", new { appId = app, depth = 0 }));
        Assert.That(snapshot, Does.Contain("[ref=e1]"));

        // A JSON-RPC connection on the same engine sees the app, and counts its own refs from e1.
        var server = new JsonRpcServer(_host, Stream.Null, Stream.Null);
        using var requests = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            $$$"""{"jsonrpc":"2.0","id":1,"method":"snapshot","params":{"appId":"{{{app}}}","depth":0}}""" + "\n"));
        using var replies = new MemoryStream();
        server.Serve(requests, replies, cancelOnEnd: false);
        var reply = JsonElement.Parse(replies.ToArray());
        Assert.That(reply.GetProperty("result").GetProperty("tree").GetProperty("ref").GetString(), Is.EqualTo("e1"));

        // The MCP session's refs are untouched: its next snapshot goes on counting.
        Assert.That(Text(await Call("snapshot", new { appId = app, depth = 0 })), Does.Contain("[ref=e2]"));
    }

    [Test]
    public async Task A_cancelled_tool_call_stops_long_before_its_deadline()
    {
        await Start(new RealClock());
        var app = await Launch();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var t = Stopwatch.StartNew();
        Assert.CatchAsync<OperationCanceledException>(async () =>
            await Call("locator_click", new { appId = app, selector = new { name = "No such button" }, timeoutMs = 30_000 }, cancel.Token));
        // The engine is free again soon: the next call does not wait out the 30 s.
        var count = await Call("locator_count", new { appId = app, selector = new { role = "button" } });
        Assert.That(count.IsError, Is.Not.True, Text(count));
        Assert.That(t.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
    }
}
