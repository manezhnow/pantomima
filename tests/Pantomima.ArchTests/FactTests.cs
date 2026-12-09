using System.Text.RegularExpressions;

namespace Pantomima.ArchTests;

/// Rule 10 of ADR 0006, the half that is on from phase 1: every Fact attribute in a test names a fact that
/// exists in docs/platform-facts. The other half (every fact has a test) turns on per fact, in the
/// phase where its subject lands.
public sealed partial class FactTests
{
    private static string Root => Path.GetFullPath(Path.Combine(Ring.SrcDir, ".."));

    [GeneratedRegex(@"\[Fact\(""(?<id>[^""]+)""\)\]")]
    private static partial Regex FactUse();

    [GeneratedRegex(@"^### (?<id>(win|mac|common)\.[\w.-]+)\s*$", RegexOptions.Multiline)]
    private static partial Regex FactHeading();

    private static HashSet<string> Catalogue() =>
        Directory.EnumerateFiles(Path.Combine(Root, "docs", "platform-facts"), "*.md")
            .SelectMany(f => FactHeading().Matches(File.ReadAllText(f)).Select(m => m.Groups["id"].Value))
            .ToHashSet(StringComparer.Ordinal);

    [Test]
    public void Every_fact_a_test_names_is_in_the_catalogue()
    {
        var known = Catalogue();
        Assert.That(known, Is.Not.Empty, "no fact headings found under docs/platform-facts");
        var unknown = Directory.EnumerateFiles(Path.Combine(Root, "tests"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => FactUse().Matches(File.ReadAllText(f)).Select(m => (File: Path.GetFileName(f), Id: m.Groups["id"].Value)))
            .Where(u => !known.Contains(u.Id))
            .Select(u => $"{u.File}: {u.Id}")
            .ToList();
        Assert.That(unknown, Is.Empty, "a [Fact] names an id that has no ### heading in docs/platform-facts");
    }
}
