using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Pantomima.Engine;

namespace Pantomima.Mcp;

/// `<driver> mcp`: an MCP server over stdio (the official ModelContextProtocol SDK).
public static class McpStdioServer
{
    public static async Task RunAsync(IAutomation automation, string version, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(automation);
        var tools = new McpTools(automation);
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "pantomima-spike", Version = version },
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = McpTools.List }),
                // The engine is synchronous; run it off the transport's reader.
                CallToolHandler = (ctx, ct) => new ValueTask<CallToolResult>(
                    Task.Run(() => tools.Call(ctx.Params?.Name ?? "", ctx.Params?.Arguments), ct)),
            },
        };
        try
        {
            await using var transport = new StdioServerTransport("pantomima-spike");
            await using var server = McpServer.Create(transport, options);
            await server.RunAsync(cancel).ConfigureAwait(false);
        }
        finally
        {
            automation.Shutdown();
        }
    }
}
