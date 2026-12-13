using System.Text.Json.Serialization;

namespace Pantomima.Model;

[JsonConverter(typeof(LowercaseEnumConverter<Route>))]
public enum Route
{
    Invoke,
    Toggle,
    Select,
    Expand,
    Press,
    Value,

    /// The element took the keyboard focus (UIA SetFocus, AXFocused).
    Focus,

    /// Keyboard input to the focused window: the effect is the app's to show.
    Keys,

    /// A click of the pointer at the centre of the element's visible bounds.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720", Justification = "the wire name of the route")]
    Pointer,
}

/// How `locator.click` reaches the element.
public enum ClickVia
{
    /// A semantic route; the pointer when the element has none, or to repeat a select or expand that
    /// succeeded without its effect (rule 14).
    Auto,

    /// A semantic route only: no route is an error.
    Semantic,

    /// The pointer only: for elements whose semantic route succeeds without an effect (facts
    /// win.uia.invoke-silent-noop, mac.ax.press-silent-noop).
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720", Justification = "the wire name of the option")]
    Pointer,
}

[JsonConverter(typeof(LowercaseEnumConverter<Effect>))]
public enum Effect
{
    Confirmed,
    Unverified,
}

public sealed record HelloResult(string Name, string Version, string Stack, string Platform, IReadOnlyList<string> Capabilities)
{
    /// OS permissions the driver lacks (macOS: Accessibility, Screen Recording), found at start instead
    /// of on the first click. Left out when nothing is missing.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PermissionMissing>? MissingPermissions { get; init; }
}

/// An OS permission the driver needs and does not have, and how to grant it. `permission` is
/// `accessibility` or `screenRecording`; calls that need it fail with `permissionDenied`.
public sealed record PermissionMissing(string Permission, string Hint);

public sealed record LaunchResult(string AppId, int Pid);

public sealed record AttachResult(string AppId);

public sealed record EmptyResult;

public sealed record SnapshotResult(Node Tree, int NodeCount, double ElapsedMs)
{
    /// Set when `maxNodes` cut the tree short.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Truncated { get; init; }
}

public sealed record CountResult(int Count);

public sealed record ActionResult(Route Route, Effect Effect);

public sealed record ExpectResult(double ElapsedMs);

public sealed record ScreenshotResult(string PngBase64, int Width, int Height);

public sealed record ForegroundResult(int Pid, string Title, int CursorX, int CursorY);

public sealed record StatsResult(long RssBytes, int? HandleCount = null);
