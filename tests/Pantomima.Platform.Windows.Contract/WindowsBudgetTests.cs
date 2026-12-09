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

    /// p95 of 20 calls after 10 warm-up calls: the first calls after launch are still slow on the
    /// runner. Every sample, the median and p90 are in the log.
    protected override int Samples => 20;

    protected override int WarmUp => 10;

    /// Every row, not only the realized ones: count goes through the grid's row count (IItemLookup).
    protected override int? ExpectedRowCount => 10_000;
}
