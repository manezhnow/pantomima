using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Pantomima.Driver.Tests;

/// End to end over MCP, with the official C# MCP client against `pantomima-spike mcp`.
[NonParallelizable]
public sealed class McpSmokeTests
{
    private static async Task<McpClient> ConnectAsync()
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = DriverProcess.Executable,
            Arguments = ["mcp"],
            EnvironmentVariables = new Dictionary<string, string?> { ["PANTOMIMA_SPIKE_PLATFORM"] = "fake" },
            Name = "pantomima-spike",
        });
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<CallToolResult> CallAsync(McpClient c, string tool, object args) =>
        await c.CallToolAsync(tool, JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args))!);

    private static string Text(CallToolResult r) => string.Concat(r.Content.OfType<TextContentBlock>().Select(t => t.Text));

    private static string RefOf(string snapshot, string testId)
    {
        var line = snapshot.Split('\n').Single(l => l.Contains($"[testId={testId}]", StringComparison.Ordinal));
        return Regex.Match(line, @"\[ref=(e\d+)\]").Groups[1].Value;
    }

    [Test]
    public async Task Lists_the_five_tools()
    {
        await using var c = await ConnectAsync();
        var tools = await c.ListToolsAsync();
        Assert.That(tools.Select(t => t.Name), Is.EquivalentTo(new[] { "launch", "snapshot", "click", "fill", "screenshot" }));
    }

    [Test]
    public async Task Launch_snapshot_click_fill_and_screenshot()
    {
        await using var c = await ConnectAsync();
        var launched = Text(await CallAsync(c, "launch", new { path = DriverProcess.FakeApp }));
        var appId = Regex.Match(launched, @"appId=(\S+)").Groups[1].Value;
        Assert.That(launched, Does.Match(@"appId=app-\d+ pid=\d+"));

        var snap = Text(await CallAsync(c, "snapshot", new { appId }));
        Assert.That(snap, Does.StartWith("- application"));
        Assert.That(snap, Does.Contain("  - window \"Pantomima Test App\""));
        Assert.That(snap, Does.Contain("[testId=cancel] [disabled]"));

        var click = Text(await CallAsync(c, "click", new { appId, @ref = RefOf(snap, "wrap") }));
        Assert.That(click, Is.EqualTo("route=toggle effect=confirmed"));
        var fill = Text(await CallAsync(c, "fill", new { appId, @ref = RefOf(snap, "editor"), value = "via mcp" }));
        Assert.That(fill, Is.EqualTo("route=value effect=confirmed"));

        var snap2 = Text(await CallAsync(c, "snapshot", new { appId }));
        Assert.That(snap2, Does.Contain("[value=via mcp]"));
        Assert.That(snap2, Does.Contain("[testId=wrap] [checked]"));

        // A ref from the first snapshot is stale now.
        var stale = await CallAsync(c, "click", new { appId, @ref = RefOf(snap, "save") });
        Assert.That(stale.IsError, Is.True);
        Assert.That(Text(stale), Does.StartWith("stale_ref:"));

        var shot = await CallAsync(c, "screenshot", new { appId });
        var image = shot.Content.OfType<ImageContentBlock>().Single();
        Assert.That(image.MimeType, Is.EqualTo("image/png"));
        Assert.That(image.DecodedData.ToArray().Take(4), Is.EqualTo(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
    }

    [Test]
    public async Task Errors_are_tool_errors_with_the_kind()
    {
        await using var c = await ConnectAsync();
        var r = await CallAsync(c, "snapshot", new { appId = "app-404" });
        Assert.That(r.IsError, Is.True);
        Assert.That(Text(r), Does.StartWith("app_not_found:"));
    }
}
