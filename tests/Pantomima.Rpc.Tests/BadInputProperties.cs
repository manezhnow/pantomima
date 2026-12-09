using System.Text;
using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using Pantomima.Engine;
using Pantomima.Protocol;
using Pantomima.Testkit;

namespace Pantomima.Rpc.Tests;

/// Rule 19: bad input is a protocol error, not an exit. Properties over JsonRpcServer.Handle, the
/// function every line of stdin goes through: any bytes get a well-formed JSON-RPC reply, never an
/// exception and never an internal error (-32603), whatever the method and params.
public sealed class BadInputProperties
{
    private static readonly Config Runs = Config.QuickThrowOnFailure.WithMaxTest(500);

    private static readonly int[] ProtocolCodes =
        [JsonRpcServer.ParseError, JsonRpcServer.InvalidRequest, JsonRpcServer.MethodNotFound, JsonRpcServer.InvalidParams, JsonRpcServer.DomainError];

    /// A server over the scene with app-1 launched, so params can name a real app.
    private static JsonRpcServer NewServer()
    {
        var clock = new FakeClock();
        var scene = new ScenePlatform(clock);
        var server = new JsonRpcServer(new Automation(scene, scene.Processes, clock, EngineOptions.Default), Stream.Null, Stream.Null, TextWriter.Null);
        _ = server.Handle(Encoding.UTF8.GetBytes($$$"""{"jsonrpc":"2.0","id":0,"method":"app.launch","params":{"path":"{{{ScenePlatform.ScenePath}}}"}}"""));
        return server;
    }

    // --- generators ---------------------------------------------------------------------------------

    private static readonly string[] Keys =
    [
        "appId", "path", "aumid", "args", "pid", "selector", "role", "name", "testId", "text", "value", "condition", "expected",
        "timeoutMs", "depth", "props", "maxNodes", "jsonrpc", "id", "method", "params", "", "\u0000", "é",
    ];

    private static readonly string[] Strings =
    [
        "", " ", "app-1", "app-0", "e1", "e99", "button", "checkbox", "knob", "visible", "text", "count", "name", "bounds",
        ScenePlatform.ScenePath, ScenePlatform.SceneAumid, ScenePlatform.StubPath, "save", "editor", "\u0000", "�", "😀",
        "\\\"", "-1", "1e309", new string('x', 300),
    ];

    private static Gen<string> AnyString() =>
        Gen.OneOf(Gen.Elements(Strings), ArbMap.Default.GeneratorFor<string>().Where(s => s is not null));

    private static Gen<string> Number() => Gen.Elements("0", "-1", "1", "42", "4001", "2147483647", "2147483648", "-2147483649",
        "1.5", "-0", "1e3", "1e400", "9999999999999999999999");

    /// Any JSON value, as text, biased towards the shapes params have.
    private static Gen<string> Json(int depth) =>
        depth <= 0
            ? Gen.OneOf(Gen.Constant("null"), Gen.Elements("true", "false"), Number(), AnyString().Select(Quote))
            : Gen.Frequency(
                (3, Json(0)),
                (2, Gen.ListOf(Json(depth - 1), 4).Select(xs => "[" + string.Join(",", xs) + "]")),
                (4, Gen.ListOf(Gen.Zip(Gen.Elements(Keys), Json(depth - 1)), 5)
                    .Select(kvs => "{" + string.Join(",", kvs.Select(kv => Quote(kv.Item1) + ":" + kv.Item2)) + "}")));

    private static string Quote(string s) => JsonSerializer.Serialize(s);

    private static Gen<string> Method() =>
        Gen.Frequency((5, Gen.Elements(Registry.Methods.Select(m => m.Name).ToArray())), (1, AnyString()));

    private static Gen<string> Id() =>
        Gen.Frequency((8, Gen.Elements("\"id\":1,", "\"id\":\"x\",", "\"id\":null,", "\"id\":1.5,")), (2, Gen.Elements("", "\"id\":{},", "\"id\":[1],")));

    private static Gen<string> Int() => Gen.Elements("0", "-1", "1", "2", "50", "5000", "2147483647", "-2147483648", "null", "\"1\"");

    private static Gen<string> Strs(params string[] values) =>
        Gen.Frequency((4, Gen.Elements(values).Select(Quote)), (1, Json(1)));

    /// Each param with a value of roughly its type: right keys, wrong numbers, unknown names.
    private static readonly Dictionary<string, Gen<string>> Fields = new(StringComparer.Ordinal)
    {
        ["appId"] = Strs("app-1", "app-2", "app-99", "", "e1"),
        ["path"] = Strs(ScenePlatform.ScenePath, ScenePlatform.StubPath, "nope.exe", ""),
        ["aumid"] = Strs(ScenePlatform.SceneAumid, "Unknown_x!App", "", " "),
        ["args"] = Gen.ListOf(AnyString(), 3).Select(xs => "[" + string.Join(",", xs.Select(Quote)) + "]"),
        ["pid"] = Gen.OneOf(Int(), Gen.Elements("4001", "4002")),
        ["selector"] = Gen.ListOf(Gen.Zip(Gen.Elements("role", "name", "testId", "text"), Strs("button", "checkbox", "knob", "save", "editor", "Save", "")), 3)
            .Select(kvs => "{" + string.Join(",", kvs.DistinctBy(kv => kv.Item1).Select(kv => Quote(kv.Item1) + ":" + kv.Item2)) + "}"),
        ["value"] = Strs("hello", "", "😀"),
        ["expected"] = Strs("Saved: hello", "", "3"),
        ["condition"] = Strs("visible", "hidden", "enabled", "text", "count", "shiny"),
        ["timeoutMs"] = Int(),
        ["depth"] = Int(),
        ["maxNodes"] = Int(),
        ["props"] = Gen.ListOf(Strs("name", "role", "bounds", "value", "nope"), 3).Select(xs => "[" + string.Join(",", xs) + "]"),
    };

    private static Gen<string> TypedParams() =>
        Gen.SubListOf(Fields.Keys.ToArray())
            .SelectMany(keys => Gen.CollectToList(keys, k => Fields[k].Select(v => Quote(k) + ":" + v)))
            .Select(kvs => "{" + string.Join(",", kvs) + "}");

    private static Gen<string> Request() =>
        from id in Id()
        from version in Gen.Frequency((12, Gen.Constant("\"jsonrpc\":\"2.0\",")), (1, Gen.Elements("", "\"jsonrpc\":\"1.0\",", "\"jsonrpc\":2,")))
        from method in Method()
        from @params in Gen.Frequency((8, TypedParams()), (2, Json(3)), (1, Gen.Constant("")))
        select "{" + version + id + "\"method\":" + Quote(method) + (@params.Length == 0 ? "" : ",\"params\":" + @params) + "}";

    private static Gen<byte[]> Bytes() =>
        Gen.OneOf(
            Gen.ArrayOf(Gen.Choose(0, 255).Select(b => (byte)b)),
            Request().SelectMany(r => Gen.Choose(0, Math.Max(0, r.Length - 1)).Select(cut => Encoding.UTF8.GetBytes(r[..cut]))),
            Request().SelectMany(r => Gen.Elements<byte>(0x80, 0xC0, 0xFF, 0xED, 0xF8).Select(bad =>
            {
                var bytes = Encoding.UTF8.GetBytes(r).ToList();
                bytes.Insert(bytes.Count / 2, bad);
                return bytes.ToArray();
            })));

    // --- properties -----------------------------------------------------------------------------------

    /// One reply line for one request line: JSON-RPC 2.0, a result or an error with a protocol code.
    private static bool WellFormed(byte[] line, byte[]? reply)
    {
        if (reply is null) return IsNotification(line);
        using var doc = JsonDocument.Parse(reply);
        var root = doc.RootElement;
        if (root.GetProperty("jsonrpc").GetString() != "2.0" || !root.TryGetProperty("id", out _)) return false;
        var hasResult = root.TryGetProperty("result", out _);
        var hasError = root.TryGetProperty("error", out var error);
        if (hasResult == hasError) return false;
        return !hasError || (ProtocolCodes.Contains(error.GetProperty("code").GetInt32()) && error.GetProperty("message").GetString() is { Length: > 0 });
    }

    private static bool IsNotification(byte[] line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.ValueKind == JsonValueKind.Object && !doc.RootElement.TryGetProperty("id", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    [Test]
    public void Any_request_gets_a_well_formed_reply_and_never_an_internal_error()
    {
        var server = NewServer();
        Check.One(Runs, Prop.ForAll(Request().ToArbitrary(), request =>
        {
            var line = Encoding.UTF8.GetBytes(request);
            var reply = server.Handle(line);
            return WellFormed(line, reply).Label($"reply: {(reply is null ? "none" : Encoding.UTF8.GetString(reply))}");
        }));
    }

    [Test]
    public void Any_bytes_get_a_well_formed_reply()
    {
        var server = NewServer();
        Check.One(Runs, Prop.ForAll(Bytes().ToArbitrary(), line => WellFormed(line, server.Handle(line))));
    }

    [Test]
    public void Invalid_utf8_is_a_parse_error()
    {
        var server = NewServer();
        var invalid = Bytes().Where(b => !System.Text.Unicode.Utf8.IsValid(b));
        Check.One(Runs, Prop.ForAll(invalid.ToArbitrary(), line =>
        {
            using var doc = JsonDocument.Parse(server.Handle(line)!);
            return doc.RootElement.GetProperty("error").GetProperty("code").GetInt32() == JsonRpcServer.ParseError;
        }));
    }

    [Test]
    public void An_unknown_method_is_32601()
    {
        var server = NewServer();
        var unknown = AnyString().Where(m => Registry.Find(m) is null);
        Check.One(Runs, Prop.ForAll(unknown.ToArbitrary(), method =>
        {
            var reply = server.Handle(Encoding.UTF8.GetBytes($$"""{"jsonrpc":"2.0","id":1,"method":{{Quote(method)}}}"""));
            using var doc = JsonDocument.Parse(reply!);
            return doc.RootElement.GetProperty("error").GetProperty("code").GetInt32() == JsonRpcServer.MethodNotFound;
        }));
    }

    [Test]
    public void After_any_bad_input_the_server_still_answers_hello()
    {
        var server = NewServer();
        Check.One(Runs.WithMaxTest(100), Prop.ForAll(Bytes().ToArbitrary(), line =>
        {
            _ = server.Handle(line);
            using var doc = JsonDocument.Parse(server.Handle("""{"jsonrpc":"2.0","id":7,"method":"hello"}"""u8)!);
            return doc.RootElement.GetProperty("result").GetProperty("name").GetString() == "pantomima-driver";
        }));
    }
}
