using Pantomima.Testkit;

namespace Pantomima.Rpc.Tests;

/// Rule 14 of ADR 0006: the fake scene can apply an effect late or never, and the engine's effect
/// check is tested on it through every ring, on fake time.
[Fact("common.wait.effect-latency")]
public sealed class EffectTests
{
    private FakeClock _clock = null!;
    private DriverSession _s = null!;

    [SetUp]
    public void Open()
    {
        _clock = new FakeClock();
        _s = InProcessSession.OnScene(_clock);
    }

    [TearDown]
    public void Close() => _s.Dispose();

    private string Launch(params string[] args)
    {
        var list = string.Join(",", args.Select(a => $"\"{a}\""));
        return _s.Call("app.launch", $$$"""{"path":"{{{ScenePlatform.ScenePath}}}","args":[{{{list}}}]}""").GetProperty("appId").GetString()!;
    }

    private (string Effect, TimeSpan Took) Click(string app, string testId)
    {
        var t0 = _clock.Now;
        var r = _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"{{{testId}}}"},"timeoutMs":5000}""");
        return (r.GetProperty("effect").GetString()!, _clock.Now - t0);
    }

    [Test]
    public void A_late_effect_within_the_effect_window_is_confirmed_when_it_lands()
    {
        var app = Launch("--effect-delay-ms", "300");
        var (effect, took) = Click(app, "wrap");
        Assert.That(effect, Is.EqualTo("confirmed"));
        Assert.That(took.TotalMilliseconds, Is.InRange(300, 400), "re-read until the toggle landed, no longer");
    }

    [Test]
    public void An_effect_later_than_the_window_is_unverified_and_expect_still_sees_it_land()
    {
        var app = Launch("--effect-delay-ms", "2000");
        var (effect, took) = Click(app, "wrap");
        Assert.That(effect, Is.EqualTo("unverified"));
        Assert.That(took.TotalMilliseconds, Is.InRange(1000, 1100), "the effect window is 1 s");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":"Word wrap: on","timeoutMs":3000}""");
    }

    [Test]
    public void A_no_op_route_is_unverified_never_confirmed()
    {
        var app = Launch("--noop-effects");
        Assert.That(Click(app, "wrap").Effect, Is.EqualTo("unverified"));
        var fill = _s.Call("locator.fill", $$$"""{"appId":"{{{app}}}","selector":{"testId":"editor"},"value":"x","timeoutMs":5000}""");
        Assert.That(fill.GetProperty("effect").GetString(), Is.EqualTo("unverified"));
        var e = Assert.Throws<RpcErrorException>(() =>
            _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":"Word wrap: on","timeoutMs":500}"""));
        Assert.That(e!.Kind, Is.EqualTo("timeout"));
    }

    /// Rule 21 on fake time: a call into a hung app gets the rest of the deadline as its budget, and
    /// the engine stops at the deadline, not when the app wakes up.
    [Test]
    public void A_hung_app_costs_the_deadline_not_the_hang()
    {
        var app = Launch("--screen", "faults", "--hang-ms", "10000");
        _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"hang"},"via":"semantic"}""");
        var t0 = _clock.Now;
        var e = Assert.Throws<RpcErrorException>(() =>
            _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":"never","timeoutMs":1000}"""));
        Assert.That(e!.Kind, Is.EqualTo("timeout"));
        Assert.That((_clock.Now - t0).TotalMilliseconds, Is.InRange(1000, 1300));
    }
}
