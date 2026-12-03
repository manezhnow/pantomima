// End to end: .NET client -> pantomima-driver -> mock backend.
// Needs `cargo build -p pantomima-driver` first so target/debug/pantomima-driver exists.
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Pantomima.Tests;

public sealed partial class DesktopTests(NotepadFixture fixture) : IClassFixture<NotepadFixture>
{
    private Desktop Desktop => fixture.Desktop;

    [Fact]
    public void Says_hello()
    {
        Assert.Equal("mock", Desktop.Hello.Backend);
        Assert.Equal(Protocol.Version, Desktop.Hello.ProtocolVersion);
    }

    [Fact]
    public async Task Lists_windows()
    {
        var windows = await Desktop.WindowsAsync();
        Assert.Equal(["Untitled - Notepad", "Tip of the day"], windows.Select(w => w.Name));
    }

    [Fact]
    public async Task Fills_clicks_and_reads_back_through_locators()
    {
        var win = Desktop.Window("Notepad");
        await win.GetByRole(Role.Textbox).FillAsync("hello");
        Assert.Equal("hello", await win.GetByTestId("editor").InputValueAsync());

        var result = await win.GetByRole(Role.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        Assert.Equal(new ActionResult(ActionRoute.Semantic, Effect.Confirmed), result);
        Assert.Equal("Saved", await win.GetByRole(Role.StatusBar).NameAsync());
    }

    [Fact]
    public async Task Fails_fast_on_ambiguous_locators_with_candidates()
    {
        var e = await Assert.ThrowsAsync<PantomimaException>(() => Desktop.GetByRole(Role.Button, new() { Name = "save" }).ClickAsync());
        Assert.Equal(ErrorKind.StrictModeViolation, e.Kind);
        Assert.Equal(2, e.Candidates.Count);
        Assert.NotNull(e.Hint);
        Assert.Contains("Hint:", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reports_disabled_elements_as_not_actionable()
    {
        var e = await Assert.ThrowsAsync<PantomimaException>(
            () => Desktop.GetByRole(Role.Button, new() { Name = "Cancel" }).ClickAsync(new() { Timeout = 100 }));
        Assert.Equal(ErrorKind.NotActionable, e.Kind);
    }

    [Fact]
    public async Task Acts_on_refs_from_the_latest_snapshot()
    {
        var snap = await Desktop.SnapshotAsync(new() { Scope = Desktop.GetByRole(Role.Group), Depth = 1 });
        var line = snap.Text.Split('\n').Single(l => l.Contains("checkbox \"Word wrap\"", StringComparison.Ordinal));
        var reference = RefPattern().Match(line).Groups[1].Value;
        Assert.StartsWith(snap.SnapshotId, reference, StringComparison.Ordinal);

        await Desktop.GetByRef(reference).ClickAsync();
        Assert.True(await Desktop.GetByRole(Role.Checkbox).IsCheckedAsync());
    }

    [Fact]
    public async Task Waits_for_elements_that_appear_later()
    {
        await Desktop.GetByRole(Role.Dialog, new() { Name = "Tip of the day" }).WaitForAsync(new() { Timeout = 2000 });
        await Desktop.GetByText("Hidden helper").WaitForAsync(new() { State = WaitForState.Hidden });
        var e = await Assert.ThrowsAsync<PantomimaException>(
            () => Desktop.GetByText("No such thing").WaitForAsync(new() { Timeout = 100 }));
        Assert.Equal(ErrorKind.Timeout, e.Kind);
    }

    [Fact]
    public async Task Reads_states_without_waiting_for_missing_elements()
    {
        Assert.False(await Desktop.GetByText("No such thing").IsVisibleAsync());
        Assert.False(await Desktop.GetByText("Hidden helper").IsVisibleAsync());
        Assert.False(await Desktop.GetByRole(Role.Button, new() { Name = "Cancel" }).IsEnabledAsync());
    }

    [Fact]
    public async Task Picks_matches_by_index()
    {
        var buttons = Desktop.App(101).GetByRole(Role.Button);
        Assert.Equal("Save", await buttons.First.NameAsync());
        Assert.Equal("Publish", await buttons.Last.NameAsync());
        Assert.Equal("Save As", await buttons.Nth(1).NameAsync());
        var all = await buttons.AllAsync();
        Assert.Equal(4, all.Count);
        Assert.Equal("Cancel", await all[2].NameAsync());
    }

    [Fact]
    public async Task Scopes_locators_to_one_app_by_process_id()
    {
        var notepad = Desktop.App(101);
        Assert.Equal(4, await notepad.GetByRole(Role.Button).CountAsync());
        Assert.Equal("Untitled - Notepad", (await notepad.Window().InfoAsync()).Name);
        var dialogs = await Desktop.App(202).WindowsAsync(); // Appears after 300 ms.
        for (var i = 0; i < 40 && dialogs.Count == 0; i++)
        {
            await Task.Delay(50);
            dialogs = await Desktop.App(202).WindowsAsync();
        }
        Assert.Equal([Role.Dialog], dialogs.Select(w => w.Role));
    }

    [Fact]
    public async Task Rejects_bad_selectors()
    {
        var e = await Assert.ThrowsAsync<PantomimaException>(() => Desktop.Locator("role=").CountAsync());
        Assert.Equal(ErrorKind.InvalidSelector, e.Kind);
    }

    [Fact]
    public async Task Launches_and_closes_apps()
    {
        var (path, args) = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? ("powershell", new[] { "-NoProfile", "-Command", "Start-Sleep 30" })
            : ("sleep", new[] { "30" });
        var app = await Desktop.LaunchAsync(path, new() { Args = args, WaitForWindow = false });
        Assert.True(app.Pid > 0);
        await app.CloseAsync();
        var again = await Assert.ThrowsAsync<PantomimaException>(() => app.CloseAsync());
        Assert.Equal(ErrorKind.InvalidParams, again.Kind);
        await app.DisposeAsync(); // Already closed: a no-op.

        var missing = await Assert.ThrowsAsync<PantomimaException>(() => Desktop.LaunchAsync("/no/such/program"));
        Assert.Equal(ErrorKind.Backend, missing.Kind);
    }

    [Fact]
    public async Task Disposing_a_launched_app_stops_it()
    {
        var (path, args) = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? ("powershell", new[] { "-NoProfile", "-Command", "Start-Sleep 30" })
            : ("sleep", new[] { "30" });
        var app = await Desktop.LaunchAsync(path, new() { Args = args, WaitForWindow = false });
        await app.DisposeAsync();
        var e = await Assert.ThrowsAsync<PantomimaException>(() => Desktop.App(app.Pid).CloseAsync());
        Assert.Equal(ErrorKind.InvalidParams, e.Kind);
    }

    [Fact]
    public async Task Takes_element_and_window_screenshots_as_pngs_of_their_bounds()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"pantomima-{Guid.NewGuid():N}.png");
        try
        {
            var png = await Desktop.GetByTestId("save").ScreenshotAsync(new() { Path = path });
            Assert.Equal("PNG", System.Text.Encoding.ASCII.GetString(png, 1, 3));
            // IHDR: width and height, big-endian, right after the signature and chunk header.
            Assert.Equal((80, 24), (BigEndian(png, 16), BigEndian(png, 20)));
            Assert.Equal(png, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            File.Delete(path);
        }

        var shot = await Desktop.Window("Notepad").CaptureAsync(new() { Window = true });
        Assert.Equal(("image/png", 640, 480, 1.0), (shot.MimeType, shot.Width, shot.Height, shot.Scale));
        Assert.Equal(new Rect(100, 80, 640, 480), shot.Bounds);
        Assert.Equal(640, BigEndian(await Desktop.App(101).ScreenshotAsync(), 16));
        var e = await Assert.ThrowsAsync<PantomimaException>(() => Desktop.GetByTestId("save").WindowScreenshotAsync());
        Assert.Equal(ErrorKind.InvalidParams, e.Kind);
    }

    private static int BigEndian(byte[] bytes, int offset) => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(offset, 4));

    [GeneratedRegex(@"\[ref=(\w+)\]")]
    private static partial Regex RefPattern();
}
