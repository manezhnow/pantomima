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
}

[JsonConverter(typeof(LowercaseEnumConverter<Effect>))]
public enum Effect
{
    Confirmed,
    Unverified,
}

public sealed record HelloResult(string Name, string Version, string Stack, string Platform, IReadOnlyList<string> Capabilities);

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
