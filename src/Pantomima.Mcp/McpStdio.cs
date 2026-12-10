using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Pantomima.Rpc;

namespace Pantomima.Mcp;

/// `pantomima-driver mcp`: an MCP server on the given streams (stdio), on the official C# SDK. One MCP
/// session is one engine session (its own snapshot refs); its calls take turns with the socket's
/// JSON-RPC clients on the same engine. An MCP cancellation cancels the call between two OS calls.
public static class McpStdio
{
    /// Serves until input ends. Matches <c>StdioHost.Run</c>'s `serveStdio`.
    public static void Serve(EngineHost host, Stream input, Stream output)
    {
        ArgumentNullException.ThrowIfNull(host);
        ServeAsync(host, input, output, CancellationToken.None).GetAwaiter().GetResult();
    }

    public static async Task ServeAsync(EngineHost host, Stream input, Stream output, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(host);
        var session = host.OpenSession();
        try
        {
            var options = new McpServerOptions
            {
                ServerInfo = new Implementation { Name = "pantomima", Version = typeof(McpStdio).Assembly.GetName().Version?.ToString(3) ?? "0.1.0" },
                Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
                ServerInstructions = "Pantomima drives desktop apps through the OS accessibility tree (UIA on Windows, AX on macOS). "
                    + "Start with app_launch (or app_attach), read the app with snapshot, then act with locator_* tools by selector "
                    + "({role, name, testId, text, within, has}) or with ref_click / ref_fill by a snapshot ref. The engine waits for "
                    + "elements itself: do not poll. An ambiguous selector fails with each candidate's unique selector.",
                Handlers = new McpServerHandlers
                {
                    ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = McpCatalog.All.Select(t => t.Tool).ToList() }),
                    // The engine is synchronous: run the call off the transport's reader, so a cancellation gets through.
                    CallToolHandler = (ctx, ct) => new ValueTask<CallToolResult>(Task.Run(
                        () => host.Call(session, a => McpTools.Call(a, ctx.Params?.Name ?? "", ctx.Params?.Arguments), ct), ct)),
                },
            };
            await using var transport = new StreamServerTransport(input, output, "pantomima");
            await using var server = McpServer.Create(transport, options);
            await server.RunAsync(cancel).ConfigureAwait(false);
        }
        finally
        {
            host.CloseSession(session);
        }
    }
}
