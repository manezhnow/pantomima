using System.Text.Json;

namespace Pantomima.Testkit;

/// The perf budgets of rule 11 (ADR 0006) for one platform: p95 in milliseconds on the scene's `rows`
/// screen (10 000 rows), from `budgets.list10k` of docs/benchmark/gates.json. The file is the one
/// place the numbers live; a test never carries its own copy.
public sealed record Budgets(double CountMs, double FindByNameMs, double SnapshotMs)
{
    /// The budgets of `platform` (`fake`, `windowsWpf`, `macosAppKit`).
    public static Budgets For(string platform)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(GatesFile));
        var budgets = doc.RootElement.GetProperty("budgets");
        Assert.That(budgets.GetProperty("status").GetString(), Is.EqualTo("accepted"), "rule 11 checks accepted budgets only");
        if (!budgets.GetProperty("list10k").TryGetProperty(platform, out var b))
            Assert.Fail($"docs/benchmark/gates.json has no budgets.list10k.{platform}");
        return new Budgets(b.GetProperty("count").GetDouble(), b.GetProperty("findByName").GetDouble(), b.GetProperty("snapshot").GetDouble());
    }

    /// docs/benchmark/gates.json of the checkout the tests run from.
    public static string GatesFile
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var path = Path.Combine(dir.FullName, "docs", "benchmark", "gates.json");
                if (File.Exists(path)) return path;
            }
            throw new FileNotFoundException("docs/benchmark/gates.json not found above " + AppContext.BaseDirectory);
        }
    }
}
