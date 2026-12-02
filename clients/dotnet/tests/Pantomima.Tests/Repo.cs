using Pantomima.Xunit;

namespace Pantomima.Tests;

internal static class Repo
{
    /// <summary>The repository root, found by walking up from the test binaries.</summary>
    public static string Root { get; } = FindRoot();

    public static string Path(params string[] parts) => System.IO.Path.Combine([Root, .. parts]);

    public static string Notepad => Path("fixtures", "notepad.json");

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "fixtures", "notepad.json"))) return dir.FullName;
        }
        throw new InvalidOperationException("cannot find the repository root above " + AppContext.BaseDirectory);
    }
}

/// <summary>A fresh mock desktop (fixtures/notepad.json) per test class.</summary>
public sealed class NotepadFixture : DesktopFixture
{
    protected override DriverOptions CreateDriverOptions() => new() { Backend = Backend.Mock, Fixture = Repo.Notepad };
}
