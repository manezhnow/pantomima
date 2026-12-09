using Pantomima.Protocol;

namespace Pantomima.Client;

/// The methods the client calls, taken from the registry (ADR 0001-E): their names, params and result
/// shapes come from Pantomima.Protocol, so the client cannot drift from the driver. A test checks that
/// every registry method is here.
internal static class Wire
{
    public static readonly MethodSpec Hello = Get("hello");
    public static readonly MethodSpec Launch = Get("app.launch");
    public static readonly MethodSpec Activate = Get("app.activate");
    public static readonly MethodSpec Attach = Get("app.attach");
    public static readonly MethodSpec Close = Get("app.close");
    public static readonly MethodSpec Snapshot = Get("snapshot");
    public static readonly MethodSpec Count = Get("locator.count");
    public static readonly MethodSpec Click = Get("locator.click");
    public static readonly MethodSpec Fill = Get("locator.fill");
    public static readonly MethodSpec Expect = Get("locator.expect");
    public static readonly MethodSpec Focus = Get("locator.focus");
    public static readonly MethodSpec Press = Get("locator.press");
    public static readonly MethodSpec Type = Get("locator.type");
    public static readonly MethodSpec KeyboardPress = Get("keyboard.press");
    public static readonly MethodSpec KeyboardType = Get("keyboard.type");
    public static readonly MethodSpec Screenshot = Get("window.screenshot");
    public static readonly MethodSpec Foreground = Get("system.foreground");
    public static readonly MethodSpec Stats = Get("driver.stats");

    public static IReadOnlyList<MethodSpec> All { get; } =
        [Hello, Launch, Activate, Attach, Close, Snapshot, Count, Click, Fill, Expect, Focus, Press, Type, KeyboardPress, KeyboardType, Screenshot, Foreground, Stats];

    private static MethodSpec Get(string name) =>
        Registry.Find(name) ?? throw new InvalidOperationException($"the protocol registry has no method {name}");
}
