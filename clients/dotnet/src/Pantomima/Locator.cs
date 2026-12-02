using System.Text;

namespace Pantomima;

/// <summary>Builds selector strings. See docs/protocol.md for the grammar.</summary>
public static class Selectors
{
    /// <summary>Quote a string for a selector.</summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var sb = new StringBuilder(value.Length + 2).Append('"');
        foreach (var c in value)
        {
            if (c is '\\' or '"') sb.Append('\\');
            sb.Append(c);
        }
        return sb.Append('"').ToString();
    }

    /// <summary>The selector name of a role, such as <c>button</c>.</summary>
    public static string RoleName(Role role) => role switch
    {
        Role.ListItem => "listitem",
        Role.MenuBar => "menubar",
        Role.MenuItem => "menuitem",
        Role.TabList => "tablist",
        Role.TreeItem => "treeitem",
        Role.ProgressBar => "progressbar",
        Role.ScrollBar => "scrollbar",
        Role.StatusBar => "statusbar",
        Role.ToolBar => "toolbar",
        _ => role.ToString().ToLowerInvariant(),
    };

    /// <summary><c>role=button[name~="Save"]</c>.</summary>
    public static string ByRole(Role role, GetByRoleOptions? options = null)
    {
        var selector = $"role={RoleName(role)}";
        return options?.Name is { } name ? $"{selector}[name{Op(options.Exact)}{Quote(name)}]" : selector;
    }

    /// <summary><c>text~="Welcome"</c>.</summary>
    public static string ByText(string text, TextOptions? options = null) => $"text{Op(options?.Exact == true)}{Quote(text)}";

    internal static string Op(bool exact) => exact ? "=" : "~=";
}

/// <summary>Query methods shared by everything that can scope a search.</summary>
public abstract class LocatorScope
{
    private protected LocatorScope(Connection connection) => Connection = connection;

    /// <summary>The driver connection behind this scope.</summary>
    public Connection Connection { get; }

    private protected abstract Locator Child(string selector);

    /// <summary>A locator from a raw selector, such as <c>role=button[name="Save"]</c>.</summary>
    public Locator Locator(string selector) => Child(selector);

    /// <summary>Elements by role and, optionally, accessible name.</summary>
    public Locator GetByRole(Role role, GetByRoleOptions? options = null) => Child(Selectors.ByRole(role, options));

    /// <summary>Elements whose accessible name contains (or, with <c>Exact</c>, equals) <paramref name="text"/>.</summary>
    public Locator GetByText(string text, TextOptions? options = null) => Child(Selectors.ByText(text, options));

    /// <summary>AutomationId on Windows (<c>x:Name</c> or <c>AutomationProperties.AutomationId</c> in WPF), AXIdentifier on macOS, accessible-id on Linux.</summary>
    public Locator GetByTestId(string testId) => Child($"testid={Selectors.Quote(testId)}");

    /// <summary>A ref from the latest snapshot, such as <c>s3e12</c>.</summary>
    public Locator GetByRef(string reference) => Child($"ref={reference}");
}

/// <summary>
/// A lazy query. Nothing is resolved until an action or a read, and every action waits
/// for exactly one visible, enabled match.
/// </summary>
public sealed class Locator : LocatorScope
{
    internal Locator(Connection connection, string selector) : base(connection) => Selector = selector;

    /// <summary>The full selector this locator sends to the driver.</summary>
    public string Selector { get; }

    private protected override Locator Child(string selector) => new(Connection, $"{Selector} >> {selector}");

    /// <summary>The match at <paramref name="index"/>; negative counts from the end.</summary>
    public Locator Nth(int index) => Child($"nth={index}");

    /// <summary>The first match.</summary>
    public Locator First => Nth(0);

    /// <summary>The last match.</summary>
    public Locator Last => Nth(-1);

    /// <summary>Click, through an accessibility action where the platform has one.</summary>
    public Task<ActionResult> ClickAsync(TimeoutOptions? options = null) =>
        Connection.SendAsync<ActionResult>("locator.click", new { selector = Selector, timeoutMs = options?.Timeout });

    /// <summary>Replace the element's text.</summary>
    public Task<ActionResult> FillAsync(string text, TimeoutOptions? options = null) =>
        Connection.SendAsync<ActionResult>("locator.fill", new { selector = Selector, text, timeoutMs = options?.Timeout });

    /// <summary>A key or chord such as <c>Enter</c> or <c>Mod+S</c> (<c>Mod</c> is Ctrl, or Cmd on macOS).</summary>
    public Task<ActionResult> PressAsync(string key, TimeoutOptions? options = null) =>
        Connection.SendAsync<ActionResult>("locator.press", new { selector = Selector, key, timeoutMs = options?.Timeout });

    /// <summary>Wait for the element to reach a state (visible by default).</summary>
    public async Task WaitForAsync(WaitForOptions? options = null)
    {
        options ??= new WaitForOptions();
        await Connection.SendRawAsync("locator.waitFor", new
        {
            selector = Selector,
            state = options.State.ToString().ToLowerInvariant(),
            timeoutMs = options.Timeout,
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// A PNG of the element's bounds. Waits like actions do for one visible match; disabled
    /// elements are fine. With <c>Path</c>, the PNG is also written to that file.
    /// </summary>
    public Task<byte[]> ScreenshotAsync(ScreenshotOptions? options = null) =>
        SavePngAsync(new CaptureOptions { Timeout = options?.Timeout }, options?.Path);

    /// <summary>
    /// A PNG of the whole top-level window or dialog this locator matches (start the selector
    /// with <c>window=</c> or <c>app=</c>). On Windows and macOS, windows covering it do not show.
    /// </summary>
    public Task<byte[]> WindowScreenshotAsync(ScreenshotOptions? options = null) =>
        SavePngAsync(new CaptureOptions { Window = true, Timeout = options?.Timeout }, options?.Path);

    /// <summary>The screenshot as the driver sends it: base64 PNG data plus its size, scale and bounds.</summary>
    public Task<Screenshot> CaptureAsync(CaptureOptions? options = null) =>
        Connection.SendAsync<Screenshot>(
            options?.Window == true ? "window.screenshot" : "element.screenshot",
            new { selector = Selector, timeoutMs = options?.Timeout });

    private async Task<byte[]> SavePngAsync(CaptureOptions options, string? path)
    {
        var png = (await CaptureAsync(options).ConfigureAwait(false)).ToBytes();
        if (path is not null) await File.WriteAllBytesAsync(path, png).ConfigureAwait(false);
        return png;
    }

    /// <summary>How many elements match right now.</summary>
    public Task<int> CountAsync() => Connection.SendAsync<int>("locator.count", new { selector = Selector });

    /// <summary>A locator for each element that matches right now.</summary>
    public async Task<IReadOnlyList<Locator>> AllAsync()
    {
        var count = await CountAsync().ConfigureAwait(false);
        return Enumerable.Range(0, count).Select(Nth).ToList();
    }

    /// <summary>
    /// Everything the driver knows about the single matching element. Waits up to
    /// <c>Timeout</c> ms (default 5000) for a match; <c>Timeout = 0</c> reads once.
    /// </summary>
    public Task<ElementInfo> InfoAsync(TimeoutOptions? options = null) =>
        Connection.SendAsync<ElementInfo>("locator.info", new { selector = Selector, timeoutMs = options?.Timeout });

    /// <summary>The accessible name, which is the visible text of most controls.</summary>
    public async Task<string> NameAsync(TimeoutOptions? options = null) => (await InfoAsync(options).ConfigureAwait(false)).Name;

    /// <summary>The value, such as a text box's text; empty when there is none.</summary>
    public async Task<string> InputValueAsync(TimeoutOptions? options = null) => (await InfoAsync(options).ConfigureAwait(false)).Value ?? "";

    /// <summary>Whether the element is visible right now. Never waits: a missing element is not visible.</summary>
    public async Task<bool> IsVisibleAsync()
    {
        try
        {
            return (await InfoAsync(new TimeoutOptions { Timeout = 0 }).ConfigureAwait(false)).States.Visible;
        }
        catch (PantomimaException e) when (e.Kind == ErrorKind.Timeout)
        {
            return false;
        }
    }

    /// <summary>Whether the element accepts input.</summary>
    public async Task<bool> IsEnabledAsync(TimeoutOptions? options = null) => (await InfoAsync(options).ConfigureAwait(false)).States.Enabled;

    /// <summary>Whether the element is checked.</summary>
    public async Task<bool> IsCheckedAsync(TimeoutOptions? options = null) => (await InfoAsync(options).ConfigureAwait(false)).States.Checked == true;

    /// <inheritdoc/>
    public override string ToString() => $"Locator({Selector})";
}
