using System.Globalization;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using Pantomima.Engine;
using Pantomima.Model;

namespace Pantomima.Mcp;

/// The five tools of SPEC section 6, as plain handlers with hand-written JSON schemas: no
/// reflection-built schemas, so the MCP ring stays trim- and AOT-safe. They call the engine
/// directly, never the RPC layer.
internal sealed class McpTools(IAutomation automation)
{
    private readonly Lock _gate = new();

    public static IList<Tool> List { get; } =
    [
        Tool("launch", "Launch a desktop app and wait for its first window. Returns its appId and pid.",
            """{"type":"object","properties":{"path":{"type":"string","description":"Windows: an .exe; macOS: an .app bundle or an executable"}},"required":["path"]}"""),
        Tool("snapshot", "Read every window of the app as an indented tree; each node has a ref for click and fill.",
            """{"type":"object","properties":{"appId":{"type":"string"}},"required":["appId"]}"""),
        Tool("click", "Click the element behind a ref from the latest snapshot, through a semantic route (no mouse).",
            """{"type":"object","properties":{"appId":{"type":"string"},"ref":{"type":"string"}},"required":["appId","ref"]}"""),
        Tool("fill", "Set the value of the element behind a ref from the latest snapshot.",
            """{"type":"object","properties":{"appId":{"type":"string"},"ref":{"type":"string"},"value":{"type":"string"}},"required":["appId","ref","value"]}"""),
        Tool("screenshot", "A PNG of the app's frontmost window, taken without bringing it forward.",
            """{"type":"object","properties":{"appId":{"type":"string"}},"required":["appId"]}"""),
    ];

    private static Tool Tool(string name, string description, string schema)
    {
        using var doc = JsonDocument.Parse(schema);
        return new Tool { Name = name, Description = description, InputSchema = doc.RootElement.Clone() };
    }

    /// Runs one tool. Domain errors become an error result with "kind: message", as the SPEC asks.
    public CallToolResult Call(string name, IDictionary<string, JsonElement>? args)
    {
        lock (_gate)
        {
            try
            {
                return name switch
                {
                    "launch" => Text(Launch(Str(args, "path"))),
                    "snapshot" => Text(SnapshotText.Format(automation.Snapshot(Str(args, "appId")).Tree)),
                    "click" => Text(Describe(automation.ClickRef(Str(args, "appId"), Str(args, "ref")))),
                    "fill" => Text(Describe(automation.FillRef(Str(args, "appId"), Str(args, "ref"), Str(args, "value")))),
                    "screenshot" => Screenshot(Str(args, "appId")),
                    _ => Failure($"unknown tool: {name}"),
                };
            }
            catch (DriverException e)
            {
                return Failure(e.Hint is null ? $"{Wire(e.Kind)}: {e.Message}" : $"{Wire(e.Kind)}: {e.Message} (hint: {e.Hint})");
            }
            catch (InvalidParamsException e)
            {
                return Failure("invalid arguments: " + e.Message);
            }
        }
    }

    private string Launch(string path)
    {
        var r = automation.Launch(path, [], null);
        return string.Create(CultureInfo.InvariantCulture, $"appId={r.AppId} pid={r.Pid}");
    }

    private CallToolResult Screenshot(string appId)
    {
        var s = automation.Screenshot(appId);
        return new CallToolResult
        {
            Content = [ImageContentBlock.FromBytes(Convert.FromBase64String(s.PngBase64), "image/png")],
        };
    }

    private static string Describe(ActionResult r) =>
        $"route={r.Route.ToString().ToLowerInvariant()} effect={r.Effect.ToString().ToLowerInvariant()}";

    private static string Wire(ErrorKind kind) => JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString());

    private static string Str(IDictionary<string, JsonElement>? args, string name) =>
        args is not null && args.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()!
            : throw new InvalidParamsException($"{name} is required and must be a string");

    private static CallToolResult Text(string text) => new() { Content = [new TextContentBlock { Text = text }] };

    private static CallToolResult Failure(string text) => new() { Content = [new TextContentBlock { Text = text }], IsError = true };
}
