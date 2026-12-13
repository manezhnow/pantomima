using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using Pantomima.Engine;
using Pantomima.Model;
using Pantomima.Protocol;
using Pantomima.Rpc;

namespace Pantomima.Mcp;

/// How the tools run. Domain errors are tool results with `isError` (the model reads and retries), as
/// `kind: message` and the JSON-RPC error data; a cancelled call is an
/// <see cref="OperationCanceledException"/>, which the SDK turns into MCP's cancellation.
internal static class McpTools
{
    /// The snapshot of an MCP agent: at most this many nodes unless it asks for more (ADR 0006, fact list).
    public const int DefaultMaxNodes = 2000;

    /// Only what JSON requires is escaped: the model reads these.
    private static readonly JsonWriterOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static CallToolResult Call(IAutomation automation, string name, IDictionary<string, JsonElement>? arguments)
    {
        if (!McpCatalog.ByName.TryGetValue(name, out var tool)) return Failure($"unknown tool: {name}");
        var args = Arguments(arguments, AgentDefaults.GetValueOrDefault(name));
        try
        {
            return tool.Run(automation, args);
        }
        catch (DriverException e) when (e.Kind == ErrorKind.Cancelled)
        {
            throw new OperationCanceledException(e.Message);
        }
        catch (DriverException e) when (e.Kind == ErrorKind.Strict && tool.Method is { } method && Bindings.Locator(method, args) is var (appId, selector))
        {
            return Failure(Describe(e) + "\n" + Disambiguate(automation, appId, selector));
        }
        catch (DriverException e)
        {
            return Failure(Describe(e));
        }
        catch (InvalidParamsException e)
        {
            return Failure("invalid arguments: " + e.Message);
        }
    }

    /// A registry method: the same decoding and engine call as JSON-RPC; the result as its JSON.
    public static CallToolResult Registry(IAutomation automation, string method, JsonElement args) =>
        Text(Bindings.ToJson(method, Bindings.Call(automation, method, args)));

    public static CallToolResult Snapshot(IAutomation automation, JsonElement args)
    {
        var appId = Str(args, "appId");
        var depth = Int(args, "depth");
        var maxNodes = Int(args, "maxNodes") ?? DefaultMaxNodes;
        var snapshot = automation.Snapshot(appId, depth, Prop.All, maxNodes);
        return Text(SnapshotText.Format(snapshot, maxNodes));
    }

    public static CallToolResult Screenshot(IAutomation automation, JsonElement args)
    {
        var s = automation.Screenshot(Str(args, "appId"));
        return new CallToolResult { Content = [ImageContentBlock.FromBytes(Convert.FromBase64String(s.PngBase64), "image/png")] };
    }

    public static CallToolResult RefClick(IAutomation automation, JsonElement args) =>
        Text(Bindings.ToJson("locator.click", automation.ClickRef(Str(args, "appId"), Str(args, "ref"), Bindings.Via(OptStr(args, "via")))));

    public static CallToolResult RefFill(IAutomation automation, JsonElement args) =>
        Text(Bindings.ToJson("locator.fill", automation.FillRef(Str(args, "appId"), Str(args, "ref"), Str(args, "value"))));

    /// The candidates of an ambiguous selector, each with a selector that picks it alone. When the
    /// ambiguity is the `within` parent's, its candidates are the parent's.
    private static string Disambiguate(IAutomation automation, string appId, Selector selector)
    {
        try
        {
            var found = automation.UniqueSelectors(appId, selector);
            for (var s = selector.Within; found.Count < 2 && s is not null; s = s.Within) found = automation.UniqueSelectors(appId, s);
            if (found.Count < 2) return "(the candidates changed since: try again)";
            var sb = new StringBuilder("candidates (use the selector of the one you mean):\n");
            foreach (var c in found)
            {
                sb.Append("- ").Append(c.Candidate.Role.WireName());
                if (!string.IsNullOrEmpty(c.Candidate.Name)) sb.Append(" \"").Append(c.Candidate.Name).Append('"');
                sb.Append(": ").Append(c.Unique is { } u ? WireSelector(u) : "no unique selector (use a snapshot ref)").Append('\n');
            }
            return sb.ToString();
        }
        catch (DriverException e) when (e.Kind != ErrorKind.Cancelled)
        {
            return $"(no candidates: {e.Message})";
        }
    }

    /// A model selector as the tools' `selector` argument takes it.
    internal static string WireSelector(Selector s)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, Readable)) Write(w, s);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Write(Utf8JsonWriter w, Selector s)
    {
        w.WriteStartObject();
        if (s.Role is { } r) w.WriteString("role", r.WireName());
        if (s.Name is not null) w.WriteString("name", s.Name);
        if (s.TestId is not null) w.WriteString("testId", s.TestId);
        if (s.Text is not null) w.WriteString("text", s.Text);
        if (s.Within is { } within)
        {
            w.WritePropertyName("within");
            Write(w, within);
        }
        if (s.Has is { } has)
        {
            w.WritePropertyName("has");
            Write(w, has);
        }
        w.WriteEndObject();
    }

    private static string Describe(DriverException e)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, Readable)) JsonSerializer.Serialize(w, e.ToData(), ProtocolJson.Default.ErrorData);
        var data = Encoding.UTF8.GetString(buffer.WrittenSpan);
        return $"{JsonNamingPolicy.SnakeCaseLower.ConvertName(e.Kind.ToString())}: {e.Message}\n{data}";
    }

    /// The agent path (ADR 0009): a click goes by the element's semantic route only, so the user's cursor,
    /// focus and foreground stay as they were. An element without one is `no_semantic_route`, never a silent
    /// pointer click; the agent may then ask for `via: pointer` itself. JSON-RPC keeps `auto`.
    private static readonly Dictionary<string, (string Name, string Value)> AgentDefaults = new(StringComparer.Ordinal)
    {
        ["locator_click"] = ("via", "semantic"),
        ["ref_click"] = ("via", "semantic"),
    };

    private static JsonElement Arguments(IDictionary<string, JsonElement>? arguments, (string Name, string Value) fallback)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            var given = arguments ?? new Dictionary<string, JsonElement>();
            foreach (var (k, v) in given)
            {
                w.WritePropertyName(k);
                v.WriteTo(w);
            }
            if (fallback.Name is { } name && (!given.TryGetValue(name, out var set) || set.ValueKind == JsonValueKind.Null))
            {
                if (given.ContainsKey(name)) throw new InvalidParamsException($"{name} must be a string");
                w.WriteString(name, fallback.Value);
            }
            w.WriteEndObject();
        }
        return JsonElement.Parse(buffer.WrittenSpan);
    }

    private static string Str(JsonElement args, string name) =>
        OptStr(args, name) ?? throw new InvalidParamsException($"{name} is required and must be a string");

    private static string? OptStr(JsonElement args, string name) =>
        args.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : throw new InvalidParamsException($"{name} must be a string")
            : null;

    private static int? Int(JsonElement args, string name) =>
        args.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? v.TryGetInt32(out var i) ? i : throw new InvalidParamsException($"{name} must be an integer")
            : null;

    private static CallToolResult Text(string text) => new() { Content = [new TextContentBlock { Text = text }] };

    private static CallToolResult Failure(string text) => new() { Content = [new TextContentBlock { Text = text }], IsError = true };
}
