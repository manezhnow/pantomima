using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using ModelContextProtocol.Protocol;
using Pantomima.Engine;
using Pantomima.Protocol;
using Pantomima.Rpc;

namespace Pantomima.Mcp;

/// One MCP tool: the registry method it serves (null for an MCP-only tool) and how it runs.
internal sealed record McpTool(Tool Tool, string? Method, Func<IAutomation, JsonElement, CallToolResult> Run);

/// The tools of the MCP server, built from the protocol registry (ADR 0006): every registry method is
/// a tool with the method's params as its input schema and the same engine call as JSON-RPC, unless
/// it is in <see cref="Overrides"/> (the same method, an agent-shaped result) or in
/// <see cref="Exclusions"/> (with the reason). McpCatalogTests fail when a registry method is neither.
/// Not in 0.1.0: record, inspect and codegen; ambiguous selectors get a unique selector per candidate.
internal static class McpCatalog
{
    /// Registry methods that are not tools, and why.
    public static IReadOnlyDictionary<string, string> Exclusions { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["driver.stats"] = "the driver's own memory and handles: an instrument for perf tests, not a step of an agent's task",
    };

    /// Registry methods whose tool returns what an agent reads better than the JSON result.
    public static IReadOnlyDictionary<string, McpTool> Overrides { get; } = new McpTool[]
    {
        new(Define("snapshot", "The app's accessibility tree as indented text, one node per line, each with a ref for ref_click "
                + "and ref_fill. Refs belong to this MCP session and to the latest snapshot of the app.",
                """{"type":"object","properties":{"appId":{"type":"string"},"depth":{"type":"integer","minimum":0,"description":"levels under the app; default: all"},"maxNodes":{"type":"integer","minimum":1,"description":"default 2000"}},"required":["appId"]}""",
                readOnly: true),
            "snapshot", McpTools.Snapshot),
        new(Define("window_screenshot", "A PNG of the app's front window, taken without bringing it forward.",
                """{"type":"object","properties":{"appId":{"type":"string"}},"required":["appId"]}""", readOnly: true),
            "window.screenshot", McpTools.Screenshot),
    }.ToDictionary(t => t.Method!, StringComparer.Ordinal);

    /// Tools without a registry method: acting on a ref of this session's latest snapshot.
    public static IReadOnlyList<McpTool> McpOnly { get; } =
    [
        new(Define("ref_click", "Click the element behind a ref of the app's latest snapshot (taken in this session). "
                + "Waits for it to be actionable like locator_click. " + ViaNote,
                """{"type":"object","properties":{"appId":{"type":"string"},"ref":{"type":"string"},"via":{"type":"string","enum":["auto","semantic","pointer"]}},"required":["appId","ref"]}""",
                readOnly: false),
            null, McpTools.RefClick),
        new(Define("ref_fill", "Set the value of the element behind a ref of the app's latest snapshot (taken in this session).",
                """{"type":"object","properties":{"appId":{"type":"string"},"ref":{"type":"string"},"value":{"type":"string"}},"required":["appId","ref","value"]}""",
                readOnly: false),
            null, McpTools.RefFill),
    ];

    /// The agent path of a click (ADR 0009, McpTools.AgentDefaults).
    private const string ViaNote = "via: semantic (default) acts through the accessibility API and leaves the user's cursor and focus alone; "
        + "an element without a semantic route fails with no_semantic_route. via: pointer moves the real cursor and clicks; "
        + "auto tries semantic and falls back to the pointer.";

    /// Methods that only read: their tools say so (MCP tool annotations).
    private static readonly HashSet<string> ReadOnly = new(StringComparer.Ordinal)
    {
        "hello", "snapshot", "locator.count", "locator.expect", "window.screenshot", "system.foreground",
    };

    /// Every tool, in registry order, then the MCP-only ones.
    public static IReadOnlyList<McpTool> All { get; } = Build();

    public static IReadOnlyDictionary<string, McpTool> ByName { get; } = All.ToDictionary(t => t.Tool.Name, StringComparer.Ordinal);

    /// The tool name of a registry method: dots become underscores (`locator.click` is `locator_click`),
    /// since MCP clients accept only [A-Za-z0-9_-] in tool names.
    public static string ToolName(string method) => method.Replace('.', '_');

    private static List<McpTool> Build()
    {
        var tools = new List<McpTool>();
        foreach (var m in Registry.Methods)
        {
            if (Exclusions.ContainsKey(m.Name)) continue;
            if (Overrides.TryGetValue(m.Name, out var o))
            {
                tools.Add(o);
                continue;
            }
            var name = m.Name;
            var description = m.Needs is { } needs ? $"{m.Summary} Needs the platform capability \"{needs}\" (see hello)." : m.Summary;
            if (name == "locator.click") description += " " + ViaNote;
            tools.Add(new McpTool(
                new Tool { Name = ToolName(name), Description = description, InputSchema = Schema(m), Annotations = Annotate(ReadOnly.Contains(name)) },
                name,
                (a, args) => McpTools.Registry(a, name, args)));
        }
        tools.AddRange(McpOnly);
        return tools;
    }

    private static readonly JsonSchemaExporterOptions Exporter = new() { TreatNullObliviousAsNonNullable = true };

    /// The params' JSON schema, as tools/Pantomima.Schema writes it; an object schema even for `{}`.
    private static JsonElement Schema(MethodSpec m)
    {
        var node = m.Params.GetJsonSchemaAsNode(Exporter);
        if (node is not JsonObject schema) schema = new JsonObject();
        schema["type"] = "object";
        return JsonElement.Parse(schema.ToJsonString());
    }

    private static Tool Define(string name, string description, string schema, bool readOnly) =>
        new() { Name = name, Description = description, InputSchema = JsonElement.Parse(schema), Annotations = Annotate(readOnly) };

    private static ToolAnnotations Annotate(bool readOnly) => new() { ReadOnlyHint = readOnly, DestructiveHint = readOnly ? null : false, OpenWorldHint = false };
}
