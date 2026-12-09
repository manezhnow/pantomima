using System.Text.Json;
using Pantomima.Testkit;

namespace Pantomima.Platform.Windows.Contract;

/// Rule 11 and the soak of the phase 2 gate on the WPF scene's rows screen, through the published
/// (NativeAOT) driver over stdio. The soak watches the driver's working set and handle count
/// (`driver.stats`): RCWs of UIA elements that are never released show up here.
[TestFixture]
[Category("e2e")]
[NonParallelizable]
[Fact("win.uia.cache-request")]
public sealed class WindowsBudgetTests : PerfBudgets
{
    protected override DriverSession Open() => new ProcessSession(E2E.Driver);

    protected override string LaunchParams(string screen) =>
        $$"""{"path":{{JsonSerializer.Serialize(E2E.Scene)}},"args":["--screen","{{screen}}"]}""";

    protected override string BudgetKey => "windowsWpf";

    /// On windows-latest one slow call in a few is the shared runner, so the budget holds the median
    /// of 7 calls after warming up; every sample and p90 are in the log.
    protected override int Samples => 7;

    protected override int WarmUp => 5;

    protected override BudgetStatistic Statistic => BudgetStatistic.Median;

    /// Every row, not only the realized ones: count goes through the grid's row count (IItemLookup).
    protected override int? ExpectedRowCount => 10_000;
}
