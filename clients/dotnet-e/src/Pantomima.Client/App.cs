using Pantomima.Model;
using Pantomima.Protocol;

namespace Pantomima.Client;

/// An app the driver launched or attached to.
public sealed class App
{
    private readonly Desktop _desktop;

    internal App(Desktop desktop, string id, int pid)
    {
        _desktop = desktop;
        Id = id;
        Pid = pid;
    }

    /// The driver's id for this app (`appId` on the wire).
    public string Id { get; }

    public int Pid { get; }

    /// Elements that match <paramref name="selector"/>; nothing is looked up until an action or a count.
    public Locator Locator(Selector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return new Locator(this, selector);
    }

    public Locator GetByRole(Role role, string? name = null) => Locator(new Selector(Role: role, Name: name));

    public Locator GetByTestId(string testId) => Locator(new Selector(TestId: testId));

    /// Exact accessible name.
    public Locator GetByName(string name) => Locator(new Selector(Name: name));

    /// Case-sensitive substring of the name or the value.
    public Locator GetByText(string text) => Locator(new Selector(Text: text));

    /// The app's accessibility tree. <paramref name="props"/> names the fields to read (default: all).
    public Task<SnapshotResult> SnapshotAsync(int? depth = null, IReadOnlyList<string>? props = null, int? maxNodes = null, CancellationToken ct = default) =>
        Call<SnapshotResult>(Wire.Snapshot, new SnapshotParams(Id, depth, props, maxNodes), ct);

    /// Presses a chord into the app's focused element (`Mod+S`, `Enter`); keys are named by their
    /// Latin label on every layout. Throws with kind `not_focused` when the app does not have the
    /// keyboard focus.
    public Task<ActionResult> PressAsync(string key, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Call<ActionResult>(Wire.KeyboardPress, new KeyboardPressParams(Id, key), ct);
    }

    /// Types text into the app's focused element through the current keyboard layout. Throws with
    /// kind `not_focused` when the app does not have the keyboard focus.
    public Task<ActionResult> TypeAsync(string text, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Call<ActionResult>(Wire.KeyboardType, new KeyboardTypeParams(Id, text), ct);
    }

    /// PNG of the app's front window, taken without raising it.
    public Task<ScreenshotResult> ScreenshotAsync(CancellationToken ct = default) =>
        Call<ScreenshotResult>(Wire.Screenshot, new AppParams(Id), ct);

    /// Closes the app (graceful, then kill). Only apps this driver launched.
    public Task CloseAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
        Call<EmptyResult>(Wire.Close, new CloseParams(Id, Desktop.Ms(timeout)), ct);

    internal Task<T> Call<T>(MethodSpec method, object @params, CancellationToken ct, Selector? target = null) =>
        _desktop.CallAsync<T>(method, @params, ct, target);

    public override string ToString() => $"app {Id} (pid {Pid})";
}
