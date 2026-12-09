using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Pantomima.Testkit;

/// Rule 11 of ADR 0006 and the soak test of the phase 2 and 4 gates, on the scene's `rows` screen
/// (10 000 rows), through the wire protocol. A platform's suite inherits this class, like
/// <see cref="PlatformContract"/>; the same calls then run on the fake and on a real driver.
///
/// Times are wall clock at the client, so they include the protocol round trip: that is what a
/// test pays. Budgets are p95 over <see cref="Samples"/> calls after <see cref="WarmUp"/> calls.
public abstract class PerfBudgets
{
    /// Calls measured per budget.
    protected const int Samples = 40;

    /// Calls before measuring: the first reads build caches in the OS and the app, and JIT tiers up.
    protected const int WarmUp = 10;

    /// Snapshots in the soak test (ADR 0006, phase 2 gate: 1000 snapshots, no growth).
    protected const int SoakSnapshots = 1000;

    /// A fresh session per test.
    protected abstract DriverSession Open();

    /// `app.launch` params that start the given scene screen.
    protected abstract string LaunchParams(string screen);

    /// The key of this platform under `budgets.list10k` in docs/benchmark/gates.json.
    protected abstract string BudgetKey { get; }

    /// The number of rows `locator.count` must report, or null where the platform cannot count the
    /// rows of a virtualized list.
    protected abstract int? ExpectedRowCount { get; }

    /// How much the driver's memory may grow over the soak, in bytes, from the median of the first
    /// samples to the median of the last ones.
    protected virtual long SoakMemoryGrowthBytes => 24L * 1024 * 1024;

    /// How many handles the driver may gain over the soak.
    protected virtual int SoakHandleGrowth => 32;

    /// The driver's memory and handles now; `driver.stats` by default.
    protected virtual (long Bytes, int? Handles) Resources(DriverSession s)
    {
        var r = s.Call("driver.stats");
        return (r.GetProperty("rssBytes").GetInt64(), r.TryGetProperty("handleCount", out var h) && h.ValueKind == JsonValueKind.Number ? h.GetInt32() : null);
    }

    private DriverSession _s = null!;
    private Budgets _budgets = null!;

    [SetUp]
    public void OpenSession()
    {
        _budgets = Budgets.For(BudgetKey);
        _s = Open();
    }

    [TearDown]
    public void CloseSession() => _s.Dispose();

    private string LaunchRows()
    {
        var app = _s.Call("app.launch", LaunchParams("rows")).GetProperty("appId").GetString()!;
        // The table fills in after the window shows: wait until the status line and a row are read.
        for (var i = 0; i < 100; i++)
        {
            if (Count(app, """{"testId":"rows-status"}""") == 1 && Count(app, """{"role":"row"}""") > 0)
            {
                // Measure with the scene in front, as a user's app is: Windows schedules the foreground
                // process ahead of background ones, so whatever earlier tests left in front (keyboard tests
                // focus their scene; synthesized input moves the foreground lock) would change the numbers.
                _s.Call("locator.focus", $$$"""{"appId":"{{{app}}}","selector":{"testId":"rows"}}""");
                return app;
            }
            Thread.Sleep(100);
        }
        Assert.Fail("the rows screen showed no rows in 10 s");
        return app;
    }

    private int Count(string app, string selector) =>
        _s.Call("locator.count", $$$"""{"appId":"{{{app}}}","selector":{{{selector}}}}""").GetProperty("count").GetInt32();

    /// p95 (nearest rank) of `Samples` timed calls, after `WarmUp` untimed ones; prints every sample.
    private double P95(string what, Action call)
    {
        for (var i = 0; i < WarmUp; i++) call();
        var ms = new List<double>(Samples);
        for (var i = 0; i < Samples; i++)
        {
            var t = Stopwatch.StartNew();
            call();
            ms.Add(t.Elapsed.TotalMilliseconds);
        }
        ms.Sort();
        var p95 = ms[(int)Math.Ceiling(0.95 * ms.Count) - 1];
        TestContext.Out.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{BudgetKey} {what}: p50 {ms[ms.Count / 2]:F1} ms, p95 {p95:F1} ms, max {ms[^1]:F1} ms ({Samples} calls)"));
        return p95;
    }

    [Test]
    [Fact("common.read.full-tree-cost")]
    public void Count_of_rows_is_within_budget()
    {
        var app = LaunchRows();
        var count = 0;
        var p95 = P95("count", () => count = Count(app, """{"role":"row"}"""));
        if (ExpectedRowCount is { } rows) Assert.That(count, Is.EqualTo(rows));
        Assert.That(p95, Is.LessThanOrEqualTo(_budgets.CountMs), $"count of role=row, p95 against budgets.list10k.{BudgetKey}.count");
    }

    [Test]
    [Fact("common.read.full-tree-cost")]
    public void Find_by_name_is_within_budget()
    {
        var app = LaunchRows();
        var count = 0;
        var p95 = P95("findByName", () => count = Count(app, """{"role":"row","name":"Row 09000"}"""));
        if (ExpectedRowCount is not null) Assert.That(count, Is.EqualTo(1));
        Assert.That(p95, Is.LessThanOrEqualTo(_budgets.FindByNameMs), $"row by name, p95 against budgets.list10k.{BudgetKey}.findByName");
    }

    [Test]
    [Fact("common.read.full-tree-cost")]
    public void Snapshot_is_within_budget()
    {
        var app = LaunchRows();
        var nodes = 0;
        var p95 = P95("snapshot", () => nodes = _s.Call("snapshot", $$$"""{"appId":"{{{app}}}"}""").GetProperty("nodeCount").GetInt32());
        Assert.That(nodes, Is.GreaterThan(10), "the snapshot has the table's realized rows");
        Assert.That(p95, Is.LessThanOrEqualTo(_budgets.SnapshotMs), $"full snapshot, p95 against budgets.list10k.{BudgetKey}.snapshot");
    }

    /// ADR 0006, risk "COM and CF leaks": 1000 snapshots of the rows screen, and the driver's memory and
    /// handles do not grow. Samples every 100 snapshots; growth is the median of the last three
    /// samples minus the median of the first three, so one GC more or less does not decide.
    [Test]
    public void Soak_of_1000_snapshots_does_not_grow_memory_or_handles()
    {
        var app = LaunchRows();
        var samples = new List<(long Bytes, int? Handles)>();
        for (var i = 1; i <= SoakSnapshots; i++)
        {
            _s.Call("snapshot", $$$"""{"appId":"{{{app}}}"}""");
            if (i % 100 == 0) samples.Add(Resources(_s));
        }
        foreach (var (s, i) in samples.Select((s, i) => (s, i)))
            TestContext.Out.WriteLine($"{BudgetKey} soak after {(i + 1) * 100} snapshots: {s.Bytes / 1024} KiB, {s.Handles?.ToString(CultureInfo.InvariantCulture) ?? "n/a"} handles");

        static long Median(IEnumerable<long> xs) => xs.Order().ElementAt(1);
        var memoryGrowth = Median(samples.TakeLast(3).Select(s => s.Bytes)) - Median(samples.Take(3).Select(s => s.Bytes));
        Assert.That(memoryGrowth, Is.LessThanOrEqualTo(SoakMemoryGrowthBytes), "the driver's memory grew over the soak");
        if (samples[0].Handles is not null)
        {
            var handleGrowth = Median(samples.TakeLast(3).Select(s => (long)s.Handles!.Value)) - Median(samples.Take(3).Select(s => (long)s.Handles!.Value));
            Assert.That(handleGrowth, Is.LessThanOrEqualTo(SoakHandleGrowth), "the driver's handle count grew over the soak");
        }
    }
}
