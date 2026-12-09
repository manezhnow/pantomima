using System.Text.RegularExpressions;

namespace Pantomima.ArchTests;

/// Rule 10 of ADR 0006, both ways: every Fact attribute in a test names a fact that exists in
/// docs/platform-facts, and every fact there has a test, unless docs/platform-facts/pending.md lists it
/// (its subject has not landed in E yet). A pending fact that has a test fails too, so the list only
/// shrinks and never hides a fact that is already proven.
public sealed partial class FactTests
{
    private static string Root => Path.GetFullPath(Path.Combine(Ring.SrcDir, ".."));

    [GeneratedRegex(@"\[Fact\(""(?<id>[^""]+)""\)\]")]
    private static partial Regex FactUse();

    [GeneratedRegex(@"^### (?<id>(win|mac|common)\.[\w.-]+)\s*$", RegexOptions.Multiline)]
    private static partial Regex FactHeading();

    /// A row of the table in pending.md: `| id or prefix.* | what is missing | who and when |`.
    [GeneratedRegex(@"^\|\s*(?<id>(win|mac|common)\.[\w.*-]+)\s*\|(?<why>[^|]*)\|(?<who>[^|]*)\|\s*$", RegexOptions.Multiline)]
    private static partial Regex PendingRow();

    private static string PendingFile => Path.Combine(Root, "docs", "platform-facts", "pending.md");

    private static List<(string Id, string Why, string Who)> Pending() =>
        PendingRow().Matches(File.ReadAllText(PendingFile))
            .Select(m => (m.Groups["id"].Value, m.Groups["why"].Value.Trim(), m.Groups["who"].Value.Trim()))
            .ToList();

    private static bool Covers(string pending, string id) =>
        pending.EndsWith(".*", StringComparison.Ordinal) ? id.StartsWith(pending[..^1], StringComparison.Ordinal) : pending == id;

    /// Every [Fact] id used anywhere under tests/, with the file it is in.
    private static List<(string File, string Id)> Uses() =>
        Directory.EnumerateFiles(Path.Combine(Root, "tests"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => FactUse().Matches(File.ReadAllText(f)).Select(m => (File: Path.GetFileName(f), Id: m.Groups["id"].Value)))
            .ToList();

    private static HashSet<string> Catalogue() =>
        Directory.EnumerateFiles(Path.Combine(Root, "docs", "platform-facts"), "*.md")
            .SelectMany(f => FactHeading().Matches(File.ReadAllText(f)).Select(m => m.Groups["id"].Value))
            .ToHashSet(StringComparer.Ordinal);

    [Test]
    public void Every_fact_a_test_names_is_in_the_catalogue()
    {
        var known = Catalogue();
        Assert.That(known, Is.Not.Empty, "no fact headings found under docs/platform-facts");
        var unknown = Uses()
            .Where(u => !known.Contains(u.Id))
            .Select(u => $"{u.File}: {u.Id}")
            .ToList();
        Assert.That(unknown, Is.Empty, "a [Fact] names an id that has no ### heading in docs/platform-facts");
    }

    [Test]
    public void Every_fact_has_a_test_or_is_pending()
    {
        var tested = Uses().Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
        var pending = Pending();
        var missing = Catalogue().Order(StringComparer.Ordinal)
            .Where(id => !tested.Contains(id) && !pending.Any(p => Covers(p.Id, id)))
            .ToList();
        Assert.That(missing, Is.Empty,
            "a fact in docs/platform-facts has no test with [Fact(\"<id>\")]: write the test, or list the fact in docs/platform-facts/pending.md with what is missing");
    }

    [Test]
    public void A_pending_fact_has_no_test_yet()
    {
        var tested = Uses().Select(u => u.Id).Distinct().ToList();
        var stale = Pending()
            .Where(p => !p.Id.EndsWith(".*", StringComparison.Ordinal))
            .Where(p => tested.Contains(p.Id))
            .Select(p => p.Id)
            .ToList();
        Assert.That(stale, Is.Empty, "these facts have a test now: remove their rows from docs/platform-facts/pending.md");
    }

    [Test]
    public void Every_pending_row_names_known_facts_and_says_why()
    {
        var known = Catalogue();
        var pending = Pending();
        Assert.That(pending, Is.Not.Empty, "pending.md has no rows; if every fact has a test, delete this test with the file");
        Assert.Multiple(() =>
        {
            foreach (var (id, why, who) in pending)
            {
                Assert.That(known.Any(k => Covers(id, k)), Is.True, $"pending.md: {id} names no fact in docs/platform-facts");
                Assert.That(why, Is.Not.Empty, $"pending.md: {id} does not say what is missing");
                Assert.That(who, Is.Not.Empty, $"pending.md: {id} does not say who and when");
            }
            var twice = pending.GroupBy(p => p.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            Assert.That(twice, Is.Empty, "pending.md lists a fact twice");
        });
    }
}
