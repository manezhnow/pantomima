using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pantomima;

/// <summary>Options for assertions.</summary>
public sealed record ExpectOptions
{
    /// <summary>Milliseconds to keep retrying. Default <see cref="Assertions.DefaultTimeout"/>.</summary>
    public int? Timeout { get; init; }
}

/// <summary>Web-first style assertions: each one retries until it passes or times out.</summary>
/// <example><code>
/// using static Pantomima.Assertions;
/// await Expect(app.GetByTestId("status")).ToHaveTextAsync("Saved");
/// await Expect(app.GetByRole(Role.Button, new() { Name = "Cancel" })).Not.ToBeEnabledAsync();
/// </code></example>
public static class Assertions
{
    private static int s_defaultTimeout = 5000;

    /// <summary>Milliseconds an assertion retries by default. 5000 unless changed.</summary>
    public static int DefaultTimeout => Volatile.Read(ref s_defaultTimeout);

    /// <summary>Change how long assertions retry by default, for the whole test run.</summary>
    public static void SetDefaultExpectTimeout(int timeout)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(timeout);
        Volatile.Write(ref s_defaultTimeout, timeout);
    }

    /// <summary>Assertions on a locator.</summary>
    public static LocatorAssertions Expect(Locator locator)
    {
        ArgumentNullException.ThrowIfNull(locator);
        return new LocatorAssertions(locator, negate: false);
    }
}

/// <summary>Retrying assertions on one locator. Get one with <see cref="Assertions.Expect"/>.</summary>
public sealed class LocatorAssertions
{
    private const int PollMs = 50;
    private readonly Locator _locator;
    private readonly bool _negate;

    internal LocatorAssertions(Locator locator, bool negate)
    {
        _locator = locator;
        _negate = negate;
    }

    /// <summary>The same assertions, inverted.</summary>
    public LocatorAssertions Not => new(_locator, !_negate);

    /// <summary>Exactly one element matches and it is visible.</summary>
    public Task ToBeVisibleAsync(ExpectOptions? options = null) =>
        PollAsync("to be visible", options, i => i?.States.Visible == true);

    /// <summary>No visible element matches.</summary>
    public Task ToBeHiddenAsync(ExpectOptions? options = null) =>
        PollAsync("to be hidden", options, i => i?.States.Visible != true);

    /// <summary>The element accepts input.</summary>
    public Task ToBeEnabledAsync(ExpectOptions? options = null) =>
        PollAsync("to be enabled", options, i => i?.States.Enabled == true);

    /// <summary>The element is disabled.</summary>
    public Task ToBeDisabledAsync(ExpectOptions? options = null) =>
        PollAsync("to be disabled", options, i => i?.States.Enabled == false);

    /// <summary>The element is checked (or, with <paramref name="isChecked"/> false, unchecked).</summary>
    public Task ToBeCheckedAsync(bool isChecked = true, ExpectOptions? options = null) =>
        PollAsync(isChecked ? "to be checked" : "to be unchecked", options, i => i is not null && (i.States.Checked == true) == isChecked);

    /// <summary>The element has keyboard focus.</summary>
    public Task ToBeFocusedAsync(ExpectOptions? options = null) =>
        PollAsync("to be focused", options, i => i?.States.Focused == true);

    /// <summary>The element's accessible name (its visible text, for most controls) equals <paramref name="expected"/>.</summary>
    public Task ToHaveTextAsync(string expected, ExpectOptions? options = null) =>
        PollAsync($"to have text \"{expected}\"", options, i => i is not null && i.Name == expected);

    /// <summary>The element's accessible name matches <paramref name="expected"/>.</summary>
    public Task ToHaveTextAsync(Regex expected, ExpectOptions? options = null) =>
        PollAsync($"to have text /{expected}/", options, i => i is not null && expected.IsMatch(i.Name));

    /// <summary>The element's value (a text box's text) equals <paramref name="expected"/>.</summary>
    public Task ToHaveValueAsync(string expected, ExpectOptions? options = null) =>
        PollAsync($"to have value \"{expected}\"", options, i => i is not null && (i.Value ?? "") == expected);

    /// <summary>The element's value matches <paramref name="expected"/>.</summary>
    public Task ToHaveValueAsync(Regex expected, ExpectOptions? options = null) =>
        PollAsync($"to have value /{expected}/", options, i => i is not null && expected.IsMatch(i.Value ?? ""));

    /// <summary>Exactly <paramref name="expected"/> elements match.</summary>
    public async Task ToHaveCountAsync(int expected, ExpectOptions? options = null)
    {
        var timeout = options?.Timeout ?? Assertions.DefaultTimeout;
        var clock = Stopwatch.StartNew();
        int count;
        while (true)
        {
            count = await _locator.CountAsync().ConfigureAwait(false);
            if ((count == expected) != _negate) return;
            if (clock.ElapsedMilliseconds >= timeout) break;
            await Task.Delay(PollMs).ConfigureAwait(false);
        }
        throw new PantomimaAssertionException(
            $"expected {_locator.Selector} {(_negate ? "not " : "")}to have count {expected} within {timeout}ms\nLast count: {count}");
    }

    private async Task PollAsync(string what, ExpectOptions? options, Func<ElementInfo?, bool> check)
    {
        var timeout = options?.Timeout ?? Assertions.DefaultTimeout;
        var clock = Stopwatch.StartNew();
        ElementInfo? last;
        while (true)
        {
            last = await TryInfoAsync().ConfigureAwait(false);
            if (check(last) != _negate) return;
            if (clock.ElapsedMilliseconds >= timeout) break;
            await Task.Delay(PollMs).ConfigureAwait(false);
        }
        var seen = last is null ? "No single element matched." : $"Last seen: {JsonSerializer.Serialize(last, Connection.Json)}";
        throw new PantomimaAssertionException(
            $"expected {_locator.Selector} {(_negate ? "not " : "")}{what} within {timeout}ms\n{seen}");
    }

    private async Task<ElementInfo?> TryInfoAsync()
    {
        try
        {
            return await _locator.CountAsync().ConfigureAwait(false) == 1
                ? await _locator.InfoAsync(new TimeoutOptions { Timeout = 0 }).ConfigureAwait(false)
                : null;
        }
        catch (PantomimaException e) when (e.Kind != ErrorKind.Driver)
        {
            return null;
        }
    }
}
