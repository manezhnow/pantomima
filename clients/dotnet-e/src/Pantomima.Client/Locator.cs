using System.Globalization;
using Pantomima.Model;
using Pantomima.Protocol;

namespace Pantomima.Client;

/// A selector inside an app. Every wait (actionability, strictness, the effect of an action, expect)
/// happens in the driver's engine within the call's timeout: the client never polls (rule 9).
public sealed class Locator
{
    private readonly App _app;

    internal Locator(App app, Selector selector)
    {
        _app = app;
        Selector = selector;
    }

    public Selector Selector { get; }

    /// Elements matching <paramref name="selector"/> inside this locator's one on-screen match
    /// (`within` on the wire). The parent is resolved in the driver on every call: none is waited
    /// for, two or more on screen is a strict error naming the parent.
    public Locator Locate(Selector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return new Locator(_app, selector with { Within = Selector });
    }

    /// This locator's matches that have a descendant matching <paramref name="descendant"/> (`has` on
    /// the wire): the chart whose symbol text is GBPUSD, the row that holds a given cell.
    public Locator Has(Selector descendant)
    {
        ArgumentNullException.ThrowIfNull(descendant);
        return new Locator(_app, Selector with { Has = descendant });
    }

    public Locator GetByRole(Role role, string? name = null) => Locate(new Selector(Role: role, Name: name));

    public Locator GetByTestId(string testId) => Locate(new Selector(TestId: testId));

    /// Exact accessible name.
    public Locator GetByName(string name) => Locate(new Selector(Name: name));

    /// Case-sensitive substring of the name or the value.
    public Locator GetByText(string text) => Locate(new Selector(Text: text));

    /// How many elements match now (no waiting).
    public async Task<int> CountAsync(CancellationToken ct = default) =>
        (await _app.Call<CountResult>(Wire.Count, new CountParams(_app.Id, ToWire(Selector)), ct, Selector).ConfigureAwait(false)).Count;

    /// Waits for exactly one actionable match and clicks it; the result says how and whether the
    /// effect was confirmed.
    public Task<ActionResult> ClickAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
        _app.Call<ActionResult>(Wire.Click, new ClickParams(_app.Id, ToWire(Selector), Desktop.Ms(timeout)), ct, Selector);

    /// Clicks through the chosen route: `Pointer` for elements whose semantic action succeeds without
    /// an effect (cTrader's Algo tab), `Semantic` to never touch the pointer. `Auto` repeats only a
    /// select or expand whose proof did not hold by the pointer; an invoke is never repeated.
    public Task<ActionResult> ClickAsync(ClickVia via, TimeSpan? timeout = null, CancellationToken ct = default) =>
        _app.Call<ActionResult>(Wire.Click, new ClickParams(_app.Id, ToWire(Selector), Desktop.Ms(timeout),
            via switch { ClickVia.Semantic => "semantic", ClickVia.Pointer => "pointer", _ => null }), ct, Selector);

    /// Waits for exactly one editable match and sets its value.
    public Task<ActionResult> FillAsync(string value, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        return _app.Call<ActionResult>(Wire.Fill, new FillParams(_app.Id, ToWire(Selector), value, Desktop.Ms(timeout)), ct, Selector);
    }

    /// Waits for exactly one actionable match and gives it the keyboard focus, confirmed by a re-read.
    /// Its window comes to the front.
    public Task<ActionResult> FocusAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
        _app.Call<ActionResult>(Wire.Focus, new ClickParams(_app.Id, ToWire(Selector), Desktop.Ms(timeout)), ct, Selector);

    /// Focuses the match, then presses a chord (`Mod+A`, `Control+Shift+ArrowLeft`, `Enter`).
    public Task<ActionResult> PressAsync(string key, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _app.Call<ActionResult>(Wire.Press, new PressParams(_app.Id, ToWire(Selector), key, Desktop.Ms(timeout)), ct, Selector);
    }

    /// Focuses the match, then types text key by key through the current keyboard layout.
    public Task<ActionResult> TypeAsync(string text, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return _app.Call<ActionResult>(Wire.Type, new TypeParams(_app.Id, ToWire(Selector), text, Desktop.Ms(timeout)), ct, Selector);
    }

    /// Waits in the engine until <paramref name="condition"/> holds; throws with kind `timeout` and
    /// what the engine last saw when it does not.
    public Task<ExpectResult> ExpectAsync(Condition condition, string? expected = null, TimeSpan? timeout = null, CancellationToken ct = default) =>
        _app.Call<ExpectResult>(Wire.Expect,
            new ExpectParams(_app.Id, ToWire(Selector), condition.ToString().ToLowerInvariant(), expected, Desktop.Ms(timeout)), ct, Selector);

    public Task<ExpectResult> ExpectVisibleAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
        ExpectAsync(Condition.Visible, null, timeout, ct);

    public Task<ExpectResult> ExpectHiddenAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
        ExpectAsync(Condition.Hidden, null, timeout, ct);

    public Task<ExpectResult> ExpectEnabledAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
        ExpectAsync(Condition.Enabled, null, timeout, ct);

    public Task<ExpectResult> ExpectTextAsync(string text, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ExpectAsync(Condition.Text, text, timeout, ct);
    }

    public Task<ExpectResult> ExpectCountAsync(int count, TimeSpan? timeout = null, CancellationToken ct = default) =>
        ExpectAsync(Condition.Count, count.ToString(CultureInfo.InvariantCulture), timeout, ct);

    /// The model's selector in the protocol's shape.
    internal static SelectorParams ToWire(Selector s) =>
        new(s.Role?.WireName(), s.Name, s.TestId, s.Text, s.Within is { } w ? ToWire(w) : null, s.Has is { } h ? ToWire(h) : null);

    public override string ToString() => $"{_app} {Selector}";
}
