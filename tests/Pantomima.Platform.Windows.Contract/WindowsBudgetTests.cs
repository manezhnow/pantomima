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

    /// Until the adapter finds rows past the realized ones (fact win.wpf.virtualized-rows), count sees
    /// the realized rows only; this suite checks time, that fact checks the number.
    protected override int? ExpectedRowCount => null;
}
