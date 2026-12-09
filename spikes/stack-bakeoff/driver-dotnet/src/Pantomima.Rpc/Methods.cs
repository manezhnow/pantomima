using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Pantomima.Engine;
using Pantomima.Model;

namespace Pantomima.Rpc;

/// A method's result with the metadata to serialize it (reflection-free).
internal readonly record struct Reply(object Value, JsonTypeInfo TypeInfo)
{
    public static Reply Of<T>(T value, JsonTypeInfo<T> info) where T : notnull => new(value, info);
}

/// The JSON-RPC method table of SPEC section 3.
internal static class Methods
{
    private static readonly WireJson J = WireJson.Default;

    public static Dictionary<string, Func<IAutomation, Params, Reply>> Table { get; } = new(StringComparer.Ordinal)
    {
        ["hello"] = (a, _) => Reply.Of(a.Hello(), J.HelloResult),
        ["app.launch"] = (a, p) => Reply.Of(a.Launch(p.String("path"), p.OptionalStrings("args") ?? [], p.OptionalInt("timeoutMs")), J.LaunchResult),
        ["app.attach"] = (a, p) => Reply.Of(a.Attach(p.Int("pid")), J.AttachResult),
        ["app.close"] = (a, p) =>
        {
            a.Close(p.String("appId"), p.OptionalInt("timeoutMs"));
            return Reply.Of(new EmptyResult(), J.EmptyResult);
        },
        ["snapshot"] = (a, p) => Reply.Of(a.Snapshot(p.String("appId"), p.OptionalInt("depth"), p.Props(), p.OptionalInt("maxNodes")), J.SnapshotResult),
        ["locator.count"] = (a, p) => Reply.Of(a.Count(p.String("appId"), p.Selector()), J.CountResult),
        ["locator.click"] = (a, p) => Reply.Of(a.Click(p.String("appId"), p.Selector(), p.OptionalInt("timeoutMs")), J.ActionResult),
        ["locator.fill"] = (a, p) => Reply.Of(a.Fill(p.String("appId"), p.Selector(), p.String("value"), p.OptionalInt("timeoutMs")), J.ActionResult),
        ["locator.expect"] = (a, p) => Reply.Of(
            a.Expect(p.String("appId"), p.Selector(), p.Condition(), p.OptionalString("expected"), p.OptionalInt("timeoutMs")), J.ExpectResult),
        ["window.screenshot"] = (a, p) => Reply.Of(a.Screenshot(p.String("appId")), J.ScreenshotResult),
        ["system.foreground"] = (a, _) => Reply.Of(a.Foreground(), J.ForegroundResult),
        ["driver.stats"] = (a, _) => Reply.Of(a.Stats(), J.StatsResult),
    };

    public static void WriteResult(Utf8JsonWriter w, Reply reply) => JsonSerializer.Serialize(w, reply.Value, reply.TypeInfo);
}
