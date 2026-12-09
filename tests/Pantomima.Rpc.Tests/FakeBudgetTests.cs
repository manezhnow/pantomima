using Pantomima.Testkit;

namespace Pantomima.Rpc.Tests;

/// Rule 11 on the in-memory scene, through every ring in this process: the engine's and the
/// protocol's own cost of a 10 000-row read, without any OS.
[TestFixture]
[NonParallelizable]
public sealed class FakeBudgetTests : PerfBudgets
{
    protected override DriverSession Open() => InProcessSession.OnScene(new FakeClock());

    protected override string LaunchParams(string screen) => $$$"""{"path":"{{{ScenePlatform.ScenePath}}}","args":["--screen","{{{screen}}}"]}""";

    protected override string BudgetKey => "fake";

    /// The fake virtualizes like WPF (rule 20): count sees the realized rows only.
    protected override int? ExpectedRowCount => null;

    /// Everything runs in this process: the managed heap after a full collection is what the engine
    /// and the protocol keep between calls.
    protected override (long Bytes, int? Handles) Resources(DriverSession s)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return (GC.GetTotalMemory(forceFullCollection: true), null);
    }

    protected override long SoakMemoryGrowthBytes => 4L * 1024 * 1024;
}
