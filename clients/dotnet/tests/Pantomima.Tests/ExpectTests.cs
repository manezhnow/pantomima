using System.Text.RegularExpressions;
using Xunit;
using static Pantomima.Assertions;

namespace Pantomima.Tests;

public sealed class ExpectTests(NotepadFixture fixture) : IClassFixture<NotepadFixture>
{
    private Desktop Desktop => fixture.Desktop;

    [Fact]
    public async Task Passes_on_current_state()
    {
        await Expect(Desktop.GetByTestId("status")).ToHaveTextAsync("Ready");
        await Expect(Desktop.GetByRole(Role.Button, new() { Name = "Cancel" })).ToBeDisabledAsync();
        await Expect(Desktop.GetByRole(Role.Button)).ToHaveCountAsync(5);
        await Expect(Desktop.GetByText("Hidden helper")).ToBeHiddenAsync();
        await Expect(Desktop.GetByText("No such thing")).ToBeHiddenAsync();
        await Expect(Desktop.GetByRole(Role.Checkbox)).ToBeCheckedAsync(false);
        await Expect(Desktop.GetByTestId("editor")).ToHaveValueAsync("");
    }

    [Fact]
    public async Task Retries_until_the_app_catches_up()
    {
        await Expect(Desktop.GetByRole(Role.Button, new() { Name = "Publish" })).ToBeEnabledAsync(new() { Timeout = 2000 });
        await Expect(Desktop.GetByRole(Role.Dialog)).ToBeVisibleAsync(new() { Timeout = 2000 });
    }

    [Fact]
    public async Task Supports_regexes_and_negation()
    {
        // Changes the app, so it gets its own desktop: tests in a class run in any order.
        await using var desktop = await Desktop.ConnectAsync(new() { Backend = Backend.Mock, Fixture = Repo.Notepad });
        await desktop.GetByTestId("editor").FillAsync("draft 42");
        await Expect(desktop.GetByTestId("editor")).ToHaveValueAsync(new Regex(@"draft \d+"));
        await desktop.GetByTestId("save").ClickAsync();
        await Expect(desktop.GetByTestId("status")).ToHaveTextAsync(new Regex("saved", RegexOptions.IgnoreCase));
        await Expect(desktop.GetByTestId("status")).Not.ToHaveTextAsync("Ready");
        await Expect(desktop.GetByRole(Role.Link)).Not.ToBeVisibleAsync();
    }

    [Fact]
    public async Task Fails_with_what_it_last_saw()
    {
        var e = await Assert.ThrowsAsync<PantomimaAssertionException>(
            () => Expect(Desktop.GetByRole(Role.StatusBar)).ToHaveTextAsync("Nope", new() { Timeout = 100 }));
        Assert.Contains("Last seen", e.Message, StringComparison.Ordinal);
        Assert.Contains("within 100ms", e.Message, StringComparison.Ordinal);

        var count = await Assert.ThrowsAsync<PantomimaAssertionException>(
            () => Expect(Desktop.GetByRole(Role.Button)).ToHaveCountAsync(1, new() { Timeout = 100 }));
        Assert.Contains("Last count: 5", count.Message, StringComparison.Ordinal);

        var missing = await Assert.ThrowsAsync<PantomimaAssertionException>(
            () => Expect(Desktop.GetByText("No such thing")).ToBeVisibleAsync(new() { Timeout = 100 }));
        Assert.Contains("No single element matched", missing.Message, StringComparison.Ordinal);
    }
}
