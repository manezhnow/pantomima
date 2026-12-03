// Mirrors crates/pantomima-protocol, which is the source of truth (see docs/protocol.md).
// tests/Pantomima.Tests/ProtocolTests.cs checks these types against the Rust crate and the driver.
using System.Text.Json.Serialization;

namespace Pantomima;

/// <summary>Protocol constants.</summary>
public static class Protocol
{
    /// <summary>The driver protocol version this client speaks.</summary>
    public const int Version = 1;
}

/// <summary>Normalized role vocabulary, shared by every platform. Names follow ARIA.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Role>))]
public enum Role
{
#pragma warning disable CS1591 // The names say it all.
    [JsonStringEnumMemberName("application")] Application,
    [JsonStringEnumMemberName("window")] Window,
    [JsonStringEnumMemberName("dialog")] Dialog,
    [JsonStringEnumMemberName("button")] Button,
    [JsonStringEnumMemberName("checkbox")] Checkbox,
    [JsonStringEnumMemberName("radio")] Radio,
    [JsonStringEnumMemberName("textbox")] Textbox,
    [JsonStringEnumMemberName("combobox")] Combobox,
    [JsonStringEnumMemberName("list")] List,
    [JsonStringEnumMemberName("listitem")] ListItem,
    [JsonStringEnumMemberName("menu")] Menu,
    [JsonStringEnumMemberName("menubar")] MenuBar,
    [JsonStringEnumMemberName("menuitem")] MenuItem,
    [JsonStringEnumMemberName("tab")] Tab,
    [JsonStringEnumMemberName("tablist")] TabList,
    [JsonStringEnumMemberName("tree")] Tree,
    [JsonStringEnumMemberName("treeitem")] TreeItem,
    [JsonStringEnumMemberName("table")] Table,
    [JsonStringEnumMemberName("row")] Row,
    [JsonStringEnumMemberName("cell")] Cell,
    [JsonStringEnumMemberName("slider")] Slider,
    [JsonStringEnumMemberName("progressbar")] ProgressBar,
    [JsonStringEnumMemberName("scrollbar")] ScrollBar,
    [JsonStringEnumMemberName("statusbar")] StatusBar,
    [JsonStringEnumMemberName("toolbar")] ToolBar,
    [JsonStringEnumMemberName("text")] Text,
    [JsonStringEnumMemberName("image")] Image,
    [JsonStringEnumMemberName("link")] Link,
    [JsonStringEnumMemberName("group")] Group,
    [JsonStringEnumMemberName("pane")] Pane,
    [JsonStringEnumMemberName("unknown")] Unknown,
#pragma warning restore CS1591
}

/// <summary>Screen rectangle, in points.</summary>
public sealed record Rect(double X, double Y, double Width, double Height);

/// <summary>State flags of one element.</summary>
public sealed record States
{
    /// <summary>On screen and not hidden.</summary>
    public bool Visible { get; init; }
    /// <summary>Accepts input.</summary>
    public bool Enabled { get; init; }
    /// <summary>Has keyboard focus.</summary>
    public bool Focused { get; init; }
    /// <summary>Check state, for checkable elements only.</summary>
    public bool? Checked { get; init; }
    /// <summary>Expand state, for expandable elements only.</summary>
    public bool? Expanded { get; init; }
    /// <summary>Selected, in a list, tab strip or tree.</summary>
    public bool Selected { get; init; }
}

/// <summary>What a client learns about one element.</summary>
public sealed record ElementInfo
{
    /// <summary>Normalized role.</summary>
    public Role Role { get; init; }
    /// <summary>Accessible name, which is the visible text for most controls.</summary>
    public string Name { get; init; } = "";
    /// <summary>Value, such as the text of a text box.</summary>
    public string? Value { get; init; }
    /// <summary>AutomationId on Windows, AXIdentifier on macOS, accessible-id on Linux.</summary>
    public string? TestId { get; init; }
    /// <summary>The role as the platform reports it, for debugging.</summary>
    public string? NativeRole { get; init; }
    /// <summary>Id of the process that owns the element, when the platform reports one.</summary>
    public int? Pid { get; init; }
    /// <summary>State flags.</summary>
    public States States { get; init; } = new();
    /// <summary>Screen bounds, when the platform reports them.</summary>
    public Rect? Bounds { get; init; }
}

/// <summary>How an action reached the app, from least to most intrusive.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ActionRoute>))]
public enum ActionRoute
{
    /// <summary>An accessibility pattern or action (UIA Invoke, AXPress, AT-SPI Action).</summary>
    [JsonStringEnumMemberName("semantic")] Semantic,
    /// <summary>Synthesized input delivered to the window without taking focus.</summary>
    [JsonStringEnumMemberName("background_input")] BackgroundInput,
    /// <summary>Real input; the window is raised and focused first.</summary>
    [JsonStringEnumMemberName("foreground_input")] ForegroundInput,
}

/// <summary>Whether the driver could confirm the action had an effect.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Effect>))]
public enum Effect
{
    /// <summary>Read back from the accessibility tree.</summary>
    [JsonStringEnumMemberName("confirmed")] Confirmed,
    /// <summary>Delivered, but nothing in the tree can prove it worked.</summary>
    [JsonStringEnumMemberName("unverifiable")] Unverifiable,
    /// <summary>Delivered, and the tree shows no change where one was expected.</summary>
    [JsonStringEnumMemberName("suspected_noop")] SuspectedNoop,
}

/// <summary>The outcome of a click, fill or key press.</summary>
public sealed record ActionResult(ActionRoute Route, Effect Effect);

/// <summary>A YAML outline of the visible tree.</summary>
/// <param name="SnapshotId">Refs in <paramref name="Text"/> look like <c>s3e12</c>; they resolve only while <c>s3</c> is the latest snapshot.</param>
/// <param name="Text">The outline.</param>
public sealed record Snapshot(string SnapshotId, string Text);

/// <summary>A PNG of an element or a window, from <c>element.screenshot</c> or <c>window.screenshot</c>.</summary>
/// <param name="MimeType"><c>image/png</c> for now.</param>
/// <param name="Data">The image, base64-encoded.</param>
/// <param name="Width">Image width in pixels.</param>
/// <param name="Height">Image height in pixels.</param>
/// <param name="Scale">Image pixels per unit of <paramref name="Bounds"/>: 2 on a Retina display, where bounds are in points.</param>
/// <param name="Bounds">The area captured, in the same screen coordinates as <see cref="ElementInfo.Bounds"/>.</param>
public sealed record Screenshot(string MimeType, string Data, int Width, int Height, double Scale, Rect Bounds)
{
    /// <summary>The decoded image bytes.</summary>
    public byte[] ToBytes() => Convert.FromBase64String(Data);
}

/// <summary>What the driver says about itself.</summary>
public sealed record Hello(int ProtocolVersion, string DriverVersion, string Backend, string Platform);

/// <summary>Machine-readable error kinds.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ErrorKind>))]
public enum ErrorKind
{
    /// <summary>The selector does not parse.</summary>
    [JsonStringEnumMemberName("invalid_selector")] InvalidSelector,
    /// <summary>Nothing suitable matched in time.</summary>
    [JsonStringEnumMemberName("timeout")] Timeout,
    /// <summary>More than one element matched an action's selector.</summary>
    [JsonStringEnumMemberName("strict_mode_violation")] StrictModeViolation,
    /// <summary>The ref comes from an older snapshot.</summary>
    [JsonStringEnumMemberName("stale_ref")] StaleRef,
    /// <summary>The element is there but hidden or disabled.</summary>
    [JsonStringEnumMemberName("not_actionable")] NotActionable,
    /// <summary>The backend cannot do this.</summary>
    [JsonStringEnumMemberName("unsupported")] Unsupported,
    /// <summary>The platform API failed.</summary>
    [JsonStringEnumMemberName("backend")] Backend,
    /// <summary>The request is malformed.</summary>
    [JsonStringEnumMemberName("invalid_params")] InvalidParams,
    /// <summary>The driver does not know the method.</summary>
    [JsonStringEnumMemberName("method_not_found")] MethodNotFound,
    /// <summary>Client side: the driver could not start, exited, or sent something unexpected.</summary>
    [JsonStringEnumMemberName("driver")] Driver,
}

/// <summary>A launched app, as <c>app.launch</c> returns it.</summary>
/// <param name="Pid">The app's process.</param>
/// <param name="Window">The app's first visible window, unless launched with <c>waitForWindow: false</c>.</param>
/// <param name="HandedOff">The launcher handed off to another process: <c>Pid</c> is that
/// process. When it showed no window before the launch, <c>app.close</c> and driver shutdown end it
/// (politely, then forcibly after 2 s); when it was already running, it is left alone and
/// <c>app.close</c> refuses it. <c>null</c> when there was no hand-off.</param>
public sealed record Launched(int Pid, ElementInfo? Window, bool? HandedOff = null);

/// <summary>A stopped app, as <c>app.close</c> returns it.</summary>
/// <param name="ExitCode"><c>null</c> when the app was killed by a signal.</param>
public sealed record Closed(int? ExitCode);

internal sealed record ErrorData(ErrorKind Kind, IReadOnlyList<ElementInfo>? Candidates, string? Hint);
