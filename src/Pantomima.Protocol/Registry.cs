using System.Text.Json.Serialization.Metadata;
using Pantomima.Model;

namespace Pantomima.Protocol;

/// One method of the protocol: its name, the shapes of its params and result, and the platform
/// capability it needs (null when every platform has it).
public sealed record MethodSpec(string Name, JsonTypeInfo Params, JsonTypeInfo Result, string? Needs, string Summary);

/// The method registry (ADR 0001-E): the one list of methods. The JSON-RPC dispatcher, the JSON
/// schema (tools/Pantomima.Schema) and the client are built from it, and a test fails when a
/// method here has no handler.
public static class Registry
{
    /// Bumped on a breaking change: a removed or renamed method or field, or a changed meaning.
    public const int ProtocolVersion = 1;

    private static readonly ProtocolJson J = ProtocolJson.Default;

    public static IReadOnlyList<MethodSpec> Methods { get; } =
    [
        new("hello", J.NoParams, J.HelloResult, null, "Driver name, version, platform and capabilities."),
        new("app.launch", J.LaunchParams, J.LaunchResult, null, "Start an app and wait for its first window."),
        new("app.activate", J.ActivateParams, J.LaunchResult, "packaged-apps", "Start a packaged app by its AUMID and wait for its first window."),
        new("app.attach", J.AttachParams, J.AttachResult, null, "Drive a running process without owning it."),
        new("app.close", J.CloseParams, J.EmptyResult, null, "Close an app this driver launched."),
        new("snapshot", J.SnapshotParams, J.SnapshotResult, null, "The app's accessibility tree."),
        new("locator.count", J.CountParams, J.CountResult, null, "How many elements match now."),
        new("locator.click", J.ClickParams, J.ActionResult, null, "Wait for one actionable match and click it."),
        new("locator.fill", J.FillParams, J.ActionResult, null, "Wait for one editable match and set its value."),
        new("locator.expect", J.ExpectParams, J.ExpectResult, null, "Wait in the engine until a condition holds."),
        new("locator.focus", J.ClickParams, J.ActionResult, null, "Wait for one actionable match and give it the keyboard focus (its window comes to the front)."),
        new("locator.press", J.PressParams, J.ActionResult, "keyboard", "Focus one match, then press a chord of keys named by their Latin label."),
        new("locator.type", J.TypeParams, J.ActionResult, "keyboard", "Focus one match, then type text through the current keyboard layout."),
        new("keyboard.press", J.KeyboardPressParams, J.ActionResult, "keyboard", "Press a chord into the app's focused element; refused without the focus."),
        new("keyboard.type", J.KeyboardTypeParams, J.ActionResult, "keyboard", "Type text into the app's focused element; refused without the focus."),
        new("window.screenshot", J.AppParams, J.ScreenshotResult, "screenshot", "PNG of the app's front window, without raising it."),
        new("system.foreground", J.NoParams, J.ForegroundResult, null, "The foreground window and the cursor."),
        new("driver.stats", J.NoParams, J.StatsResult, null, "The driver's own memory and handles."),
    ];

    /// Capabilities that are options of a method rather than methods, reported in
    /// `hello.capabilities` next to the methods: `pointer` is `locator.click` with `via: pointer` (and the
    /// pointer fallback of `via: auto`); `offscreen-items` is `locator.count` by name or testId finding
    /// items of a virtualized list that are off screen, without scrolling.
    public static IReadOnlyList<string> Features { get; } = ["pointer", "offscreen-items"];

    public static MethodSpec? Find(string name) => Methods.FirstOrDefault(m => m.Name == name);
}
