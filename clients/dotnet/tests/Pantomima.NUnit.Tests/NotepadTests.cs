using NUnit.Framework;
using Pantomima.NUnit;

namespace Pantomima.NUnit.Tests;

public sealed class NotepadTests : DesktopTest
{
    protected override DriverOptions CreateDriverOptions() => new() { Backend = Backend.Mock, Fixture = FindNotepad() };

    [Test]
    public async Task Fills_and_saves()
    {
        var win = Desktop.Window("Notepad");
        await win.GetByTestId("editor").FillAsync("from NUnit");
        await win.GetByRole(Role.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(win.GetByTestId("status")).ToHaveTextAsync("Saved");
        await Expect(win.GetByTestId("editor")).ToHaveValueAsync("from NUnit");
    }

    [Test]
    public async Task Waits_for_late_buttons()
    {
        await Expect(Desktop.GetByRole(Role.Button, new() { Name = "Publish" })).ToBeEnabledAsync();
        Assert.That(await Desktop.GetByRole(Role.Button, new() { Name = "Cancel" }).IsEnabledAsync(), Is.False);
    }

    [Test]
    public void Reports_failures_with_candidates()
    {
        var e = Assert.ThrowsAsync<PantomimaException>(() => Desktop.GetByRole(Role.Button, new() { Name = "save" }).ClickAsync());
        Assert.That(e!.Kind, Is.EqualTo(ErrorKind.StrictModeViolation));
        Assert.That(e.Candidates.Select(c => c.Name), Is.EquivalentTo(new[] { "Save", "Save As" }));
    }

    private static string FindNotepad()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "fixtures", "notepad.json");
            if (File.Exists(candidate)) return candidate;
        }
        throw new InvalidOperationException("fixtures/notepad.json not found");
    }
}
