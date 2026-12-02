// The test apps (WPF on Windows, AppKit in C# on macOS) share one UI: a text editor, Save,
// a disabled Cancel, a Publish button that turns on 800 ms after launch, a "Word wrap"
// checkbox and a status line. Tests in one class share one app, so each leaves it reusable.
using Pantomima.Xunit;
using Xunit;
using static Pantomima.Assertions;

namespace Pantomima.E2E.Tests;

public sealed class TestAppFixture : AppFixture
{
    public static string? Executable => Environment.GetEnvironmentVariable("PANTOMIMA_E2E_APP") is { Length: > 0 } p ? p : null;

    protected override string AppPath => Executable!;

    /// <summary>Optional arguments, space separated: PANTOMIMA_E2E_ARGS=fixtures/apps/gtk3_test_app.py with python3.</summary>
    protected override LaunchOptions LaunchOptions => new()
    {
        Args = (Environment.GetEnvironmentVariable("PANTOMIMA_E2E_ARGS") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries),
    };

    public override async ValueTask InitializeAsync()
    {
        if (Executable is not null) await base.InitializeAsync();
    }
}

public sealed class TestAppTests(TestAppFixture fixture) : IClassFixture<TestAppFixture>
{
    private App App
    {
        get
        {
            Assert.SkipWhen(TestAppFixture.Executable is null, "set PANTOMIMA_E2E_APP to a test app executable");
            return fixture.App;
        }
    }

    [Fact]
    public async Task Launches_into_its_window()
    {
        var app = App;
        Assert.Equal("Pantomima Test App", app.LaunchWindow?.Name);
        Assert.Equal(app.Pid, app.LaunchWindow?.Pid);
        await Expect(app.Window()).ToHaveTextAsync("Pantomima Test App");
        Assert.Single(await app.WindowsAsync());
    }

    [Fact]
    public async Task Reads_the_tree()
    {
        var app = App;
        var snap = await fixture.Desktop.SnapshotAsync(new() { Scope = app.Window() });
        foreach (var line in new[] { "textbox \"Text editor\"", "button \"Save\"", "button \"Cancel\" [disabled]", "checkbox \"Word wrap\"" })
        {
            Assert.Contains(line, snap.Text, StringComparison.Ordinal);
        }
        var save = await app.GetByRole(Role.Button, new() { Name = "Save", Exact = true }).InfoAsync();
        Assert.Equal(Role.Button, save.Role);
        Assert.Equal("Save", save.Name);
        Assert.True(save.Bounds is { Width: > 0, Height: > 0 }, $"bounds: {save.Bounds}");
    }

    [Fact]
    public async Task Fills_and_clicks()
    {
        var fill = await App.GetByRole(Role.Textbox, new() { Name = "Text editor" }).FillAsync("hello");
        Assert.Equal(new ActionResult(ActionRoute.Semantic, Effect.Confirmed), fill);
        await Expect(App.GetByRole(Role.Textbox)).ToHaveValueAsync("hello");

        await App.GetByRole(Role.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(App.GetByText("Saved: hello", new() { Exact = true })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Finds_elements_by_test_id()
    {
        var app = App;
        Assert.SkipWhen(OperatingSystem.IsLinux(), "the GTK 3 test app sets no accessible ids");
        await app.GetByTestId("editor").FillAsync("by id");
        await app.GetByTestId("save").ClickAsync();
        await Expect(app.GetByTestId("status")).ToHaveTextAsync("Saved: by id");
        Assert.Equal("editor", (await app.GetByRole(Role.Textbox).InfoAsync()).TestId);
    }

    [Fact]
    public async Task Toggles_the_checkbox()
    {
        var wrap = App.GetByRole(Role.Checkbox, new() { Name = "Word wrap" });
        var before = await wrap.IsCheckedAsync();
        await wrap.ClickAsync();
        await Expect(wrap).ToBeCheckedAsync(!before);
    }

    [Fact]
    public async Task Waits_for_enabled_and_refuses_disabled()
    {
        var cancel = App.GetByRole(Role.Button, new() { Name = "Cancel" });
        await Expect(cancel).ToBeDisabledAsync();
        var e = await Assert.ThrowsAsync<PantomimaException>(() => cancel.ClickAsync(new() { Timeout = 300 }));
        Assert.Equal(ErrorKind.NotActionable, e.Kind);

        await App.GetByRole(Role.Button, new() { Name = "Publish" }).ClickAsync(new() { Timeout = 10_000 });
    }

    [Fact]
    public async Task Scopes_to_its_own_process()
    {
        var app = App;
        Assert.Equal(1, await app.GetByRole(Role.Checkbox).CountAsync());
        Assert.Equal(1, await fixture.Desktop.App(app.Pid).GetByRole(Role.Button, new() { Name = "Save", Exact = true }).CountAsync());
    }
}
