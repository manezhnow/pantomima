namespace Pantomima.Protocol;

// Params of every method (ADR 0001-E). Non-nullable members are required on the wire: the
// serializer context respects nullable annotations and required constructor parameters, so a
// missing or null one is a -32602 before any handler runs.

/// `{}` for methods without params.
public sealed record NoParams;

/// `app.launch`: start an executable (Windows) or `.app` bundle (macOS) and wait for its window.
public sealed record LaunchParams(string Path, IReadOnlyList<string>? Args = null, int? TimeoutMs = null);

/// `app.activate`: start a packaged app (Windows MSIX or Store) by its Application User Model ID,
/// e.g. `Microsoft.WindowsCalculator_8wekyb3d8bbwe!App`, and wait for its window. Fails with
/// `not_owned` when the app was already running: the driver never takes the user's copy.
public sealed record ActivateParams(string Aumid, IReadOnlyList<string>? Args = null, int? TimeoutMs = null);

/// `app.attach`: drive a running process without owning it.
public sealed record AttachParams(int Pid);

/// `app.close`: close an app this driver launched (graceful, then kill).
public sealed record CloseParams(string AppId, int? TimeoutMs = null);

/// `snapshot`: the app's tree. `props` names the fields to read (default: all).
public sealed record SnapshotParams(string AppId, int? Depth = null, IReadOnlyList<string>? Props = null, int? MaxNodes = null);

/// A selector on the wire: `{ role?, name?, testId?, text?, within? }`, combined with AND. `within`
/// is the parent selector: the search runs inside exactly one on-screen match of it.
/// `has` keeps only elements with a descendant that matches it (no `within` inside `has`).
public sealed record SelectorParams(string? Role = null, string? Name = null, string? TestId = null, string? Text = null, SelectorParams? Within = null, SelectorParams? Has = null);

/// `locator.count`.
public sealed record CountParams(string AppId, SelectorParams Selector);

/// `locator.click`. `via`: `auto` (default: semantic, the pointer when there is no semantic route),
/// `semantic` or `pointer`.
public sealed record ClickParams(string AppId, SelectorParams Selector, int? TimeoutMs = null, string? Via = null);

/// `locator.fill`.
public sealed record FillParams(string AppId, SelectorParams Selector, string Value, int? TimeoutMs = null);

/// `locator.expect`: wait in the engine until `condition` holds (visible, hidden, enabled, text, count).
public sealed record ExpectParams(string AppId, SelectorParams Selector, string Condition, string? Expected = null, int? TimeoutMs = null);

/// `locator.press`: give the match the focus, then press a chord of keys named by their Latin label
/// (`Control+A`, `Mod+S`, `Enter`) on any layout.
public sealed record PressParams(string AppId, SelectorParams Selector, string Key, int? TimeoutMs = null);

/// `locator.type`: give the match the focus, then type text through the current keyboard layout.
public sealed record TypeParams(string AppId, SelectorParams Selector, string Text, int? TimeoutMs = null);

/// `keyboard.press`: a chord to the app's focused element; refused when the app does not have the focus.
public sealed record KeyboardPressParams(string AppId, string Key);

/// `keyboard.type`: text to the app's focused element; refused when the app does not have the focus.
public sealed record KeyboardTypeParams(string AppId, string Text);

/// `window.screenshot`.
public sealed record AppParams(string AppId);
