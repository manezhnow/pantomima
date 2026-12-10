using System.Collections.Concurrent;
using Allure.NUnit;
using NUnit.Framework.Interfaces;

namespace Pantomima.Client.NUnit;

/// A base for NUnit fixtures that drive an app through the client: Allure follows every test
/// (<c>[AllureNUnit]</c>), <see cref="Step"/> names a part of a scenario, and a failing test gets the
/// app's tree and a screenshot attached once (<see cref="Report.CaptureAsync"/>).
/// <para>
/// The capture happens where the failure is seen: inside <see cref="Step"/>, before any tear-down of the
/// derived fixture can change the screen. A test that fails outside a step is captured by this class's
/// <c>[TearDown]</c>, which NUnit runs after the derived fixture's own tear-downs; a fixture whose
/// tear-down restores the app should therefore run its body in a step.
/// </para>
/// <para>
/// Give the desktop an observer so its calls become steps: <c>desktop.Observer = new AllureSteps();</c>.
/// </para>
[AllureNUnit]
public abstract class PantomimaTest
{
    private readonly ConcurrentDictionary<string, bool> _captured = new(StringComparer.Ordinal);

    /// The app a failure is captured from; null when the test has none (yet).
    protected abstract App? AppUnderTest { get; }

    /// Runs <paramref name="body"/> as an Allure step; when it fails, captures the app before rethrowing.
    protected async Task Step(string name, Func<Task> body)
    {
        try
        {
            await Report.Step(name, body).ConfigureAwait(false);
        }
        catch (Exception e) when (IsFailure(e))
        {
            await CaptureOnceAsync().ConfigureAwait(false);
            throw;
        }
    }

    [TearDown]
    public async Task CaptureIfFailed()
    {
        var status = TestContext.CurrentContext.Result.Outcome.Status;
        if (status == TestStatus.Failed) await CaptureOnceAsync().ConfigureAwait(false);
        _captured.TryRemove(TestContext.CurrentContext.Test.ID, out var _);
    }

    /// An exception that fails the test (an assertion, a driver error); not Ignore, Inconclusive or Pass.
    public static bool IsFailure(Exception e) => e is not (IgnoreException or InconclusiveException or SuccessException);

    private async Task CaptureOnceAsync()
    {
        if (AppUnderTest is not { } app) return;
        if (!_captured.TryAdd(TestContext.CurrentContext.Test.ID, true)) return;
        await Report.CaptureAsync(app).ConfigureAwait(false);
    }
}
