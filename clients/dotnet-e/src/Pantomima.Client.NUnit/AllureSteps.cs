using System.Globalization;
using System.Text.Json;
using Allure.Net.Commons;
using Pantomima.Model;
using Pantomima.Protocol;

namespace Pantomima.Client.NUnit;

/// Turns every client call into an Allure step of the running test: its name from <see cref="StepName"/>,
/// its params as JSON, the route and effect of an action, and failed (a domain error: the app did not do
/// what the test expected) or broken (the driver or the connection failed). Outside an Allure test (a
/// one-time set-up, a fixture without <c>[AllureNUnit]</c>) it records nothing.
/// <code>desktop.Observer = new AllureSteps();</code>
public sealed class AllureSteps : ICallObserver
{
    private static readonly AsyncLocal<bool> Muted = new();

    /// Calls made inside are not steps: the snapshot and screenshot that <see cref="Report.CaptureAsync"/>
    /// takes after a failure belong to the failure, not to the scenario.
    public static IDisposable Mute()
    {
        var was = Muted.Value;
        Muted.Value = true;
        return new Restore(was);
    }

    public ICallScope? Started(MethodSpec method, object request, Selector? target)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (Muted.Value || !Report.InAllureTest) return null;
        var json = JsonSerializer.Serialize(request, method.Params);
        ExtendedApi.StartStep(StepName.Of(method, request, target), s => s.parameters.Add(new Parameter { name = "params", value = json }));
        return new Scope();
    }

    private sealed class Scope : ICallScope
    {
        public void Succeeded(object result)
        {
            if (result is ActionResult a)
                AllureLifecycle.Instance.UpdateStep(s => s.parameters.Add(new Parameter
                {
                    name = "result",
                    value = string.Create(CultureInfo.InvariantCulture, $"{a.Route}, {a.Effect}").ToLowerInvariant(),
                }));
            ExtendedApi.PassStep();
        }

        public void Failed(Exception exception) => Report.EndStep(exception);
    }

    private sealed class Restore(bool was) : IDisposable
    {
        public void Dispose() => Muted.Value = was;
    }
}
