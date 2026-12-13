using System.Text.Json;
using Pantomima.Engine;
using Pantomima.Model;
using Pantomima.Protocol;

namespace Pantomima.Rpc;

/// One bound method: decodes params with the registry's metadata, calls the engine, and returns the
/// result with the metadata to serialize it (reflection-free).
internal sealed record Handler(MethodSpec Spec, Func<IAutomation, object, object> Call);

/// The JSON-RPC dispatch table, built from <see cref="Registry.Methods"/> (ADR 0001-E). A method in the
/// registry without a handler here fails the startup check and the registry test.
internal static class Methods
{
    private static readonly Dictionary<string, Func<IAutomation, object, object>> Bodies = new(StringComparer.Ordinal)
    {
        ["hello"] = (a, _) => a.Hello(),
        ["app.launch"] = On<LaunchParams>((a, x) => a.Launch(x.Path, x.Args ?? [], x.TimeoutMs)),
        ["app.activate"] = On<ActivateParams>((a, x) => a.Activate(x.Aumid, x.Args ?? [], x.TimeoutMs)),
        ["app.attach"] = On<AttachParams>((a, x) => a.Attach(x.Pid)),
        ["app.close"] = On<CloseParams>((a, x) =>
        {
            a.Close(x.AppId, x.TimeoutMs);
            return new EmptyResult();
        }),
        ["snapshot"] = On<SnapshotParams>((a, x) => a.Snapshot(x.AppId, x.Depth, Convert.Props(x.Props), x.MaxNodes)),
        ["locator.count"] = On<CountParams>((a, x) => a.Count(x.AppId, Convert.Selector(x.Selector))),
        ["locator.click"] = On<ClickParams>((a, x) => a.Click(x.AppId, Convert.Selector(x.Selector), x.TimeoutMs, Convert.Via(x.Via))),
        ["locator.fill"] = On<FillParams>((a, x) => a.Fill(x.AppId, Convert.Selector(x.Selector), x.Value, x.TimeoutMs)),
        ["locator.expect"] = On<ExpectParams>((a, x) =>
            a.Expect(x.AppId, Convert.Selector(x.Selector), Convert.Condition(x.Condition), x.Expected, x.TimeoutMs)),
        ["locator.focus"] = On<ClickParams>((a, x) => a.Focus(x.AppId, Convert.Selector(x.Selector), x.TimeoutMs)),
        ["locator.press"] = On<PressParams>((a, x) => a.Press(x.AppId, Convert.Selector(x.Selector), x.Key, x.TimeoutMs)),
        ["locator.type"] = On<TypeParams>((a, x) => a.Type(x.AppId, Convert.Selector(x.Selector), x.Text, x.TimeoutMs)),
        ["keyboard.press"] = On<KeyboardPressParams>((a, x) => a.Press(x.AppId, null, x.Key, null)),
        ["keyboard.type"] = On<KeyboardTypeParams>((a, x) => a.Type(x.AppId, null, x.Text, null)),
        ["window.screenshot"] = On<AppParams>((a, x) => a.Screenshot(x.AppId)),
        ["system.foreground"] = (a, _) => a.Foreground(),
        ["driver.stats"] = (a, _) => a.Stats(),
    };

    private static Func<IAutomation, object, object> On<TParams>(Func<IAutomation, TParams, object> body) => (a, p) => body(a, (TParams)p);

    /// Registry methods without a handler (empty when the table is complete).
    public static IReadOnlyList<string> Unbound => Registry.Methods.Where(m => !Bodies.ContainsKey(m.Name)).Select(m => m.Name).ToList();

    /// Handlers that are not in the registry (empty when the table is complete).
    public static IReadOnlyList<string> Unregistered => Bodies.Keys.Where(k => Registry.Find(k) is null).ToList();

    public static Dictionary<string, Handler> Table { get; } = Registry.Methods
        .Where(m => Bodies.ContainsKey(m.Name))
        .ToDictionary(m => m.Name, m => new Handler(m, Bodies[m.Name]), StringComparer.Ordinal);

    private static readonly byte[] EmptyObject = "{}"u8.ToArray();

    /// Decodes params; a missing, null or mistyped member is a -32602 with the serializer's path.
    public static object DecodeParams(Handler h, JsonElement? element)
    {
        try
        {
            var value = element is { } e ? e.Deserialize(h.Spec.Params) : JsonSerializer.Deserialize(EmptyObject, h.Spec.Params);
            return value ?? throw new InvalidParamsException("params must be an object");
        }
        catch (JsonException e)
        {
            throw new InvalidParamsException("params: " + e.Message);
        }
    }

    public static void WriteResult(Utf8JsonWriter w, Handler h, object result) => JsonSerializer.Serialize(w, result, h.Spec.Result);

}

/// Wire values to model values, with messages that say what is allowed (-32602).
internal static class Convert
{
    public static Selector Selector(SelectorParams s)
    {
        Role? role = null;
        if (s.Role is { } r)
        {
            if (!Roles.TryParse(r, out var parsed))
                throw new InvalidParamsException($"selector.role \"{r}\" is not a role; roles: {string.Join(", ", Enum.GetValues<Role>().Select(x => x.WireName()))}");
            role = parsed;
        }
        if (s.Has is { Within: not null }) throw new InvalidParamsException("selector.has cannot have within: has looks inside the element it filters");
        var selector = new Selector(role, s.Name, s.TestId, s.Text, s.Within is { } w ? Selector(w) : null, s.Has is { } h ? Selector(h) : null);
        return selector.IsEmpty ? throw new InvalidParamsException("selector needs at least one of role, name, testId, text") : selector;
    }

    public static Prop Props(IReadOnlyList<string>? names)
    {
        if (names is null) return Prop.All;
        var props = Prop.None;
        foreach (var n in names)
            props |= Model.Props.TryParse(n, out var p)
                ? p
                : throw new InvalidParamsException($"props: unknown property \"{n}\"; known: {string.Join(", ", Model.Props.WireNames)}");
        return props;
    }

    public static ClickVia Via(string? via) => via switch
    {
        null or "auto" => ClickVia.Auto,
        "semantic" => ClickVia.Semantic,
        "pointer" => ClickVia.Pointer,
        _ => throw new InvalidParamsException($"via \"{via}\" is not one of auto, semantic, pointer"),
    };

    public static Condition Condition(string c) => c switch
    {
        "visible" => Model.Condition.Visible,
        "hidden" => Model.Condition.Hidden,
        "enabled" => Model.Condition.Enabled,
        "text" => Model.Condition.Text,
        "count" => Model.Condition.Count,
        _ => throw new InvalidParamsException($"condition \"{c}\" is not one of visible, hidden, enabled, text, count"),
    };
}

/// The registry bound to the engine, for the other inbound adapter (MCP, ADR 0006): the same params
/// decoding, the same checks and the same engine call as JSON-RPC, so the two never drift apart.
public static class Bindings
{
    /// Whether JSON-RPC serves `method` (every registry method; see ProtocolTests).
    public static bool IsBound(string method) => Methods.Table.ContainsKey(method);

    /// Decodes `params` with the registry's shape and calls the engine. Throws
    /// <see cref="InvalidParamsException"/> for bad params and <see cref="DriverException"/> for domain
    /// errors, as JSON-RPC reports them (-32602 and -32000).
    public static object Call(IAutomation automation, string method, JsonElement? @params)
    {
        ArgumentNullException.ThrowIfNull(automation);
        var handler = Methods.Table.TryGetValue(method, out var h) ? h : throw new InvalidParamsException($"no method {method}");
        return handler.Call(automation, Methods.DecodeParams(handler, @params));
    }

    /// The result as the JSON-RPC `result` member would carry it.
    public static string ToJson(string method, object result)
    {
        var handler = Methods.Table[method];
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            JsonSerializer.Serialize(w, result, handler.Spec.Result);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// The app and the selector of a locator method's params (`locator.*`), or null for other methods
    /// and for params that do not decode.
    public static (string AppId, Selector Selector)? Locator(string method, JsonElement? @params)
    {
        if (!Methods.Table.TryGetValue(method, out var handler)) return null;
        try
        {
            return Methods.DecodeParams(handler, @params) switch
            {
                CountParams p => (p.AppId, Convert.Selector(p.Selector)),
                ClickParams p => (p.AppId, Convert.Selector(p.Selector)),
                FillParams p => (p.AppId, Convert.Selector(p.Selector)),
                ExpectParams p => (p.AppId, Convert.Selector(p.Selector)),
                PressParams p => (p.AppId, Convert.Selector(p.Selector)),
                TypeParams p => (p.AppId, Convert.Selector(p.Selector)),
                _ => null,
            };
        }
        catch (InvalidParamsException)
        {
            return null;
        }
    }

    /// `auto`, `semantic` or `pointer`, as `locator.click` reads `via`.
    public static ClickVia Via(string? via) => Convert.Via(via);
}
