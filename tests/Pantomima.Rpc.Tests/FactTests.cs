using Pantomima.Engine;
using Pantomima.Testkit;

namespace Pantomima.Rpc.Tests;

/// Facts of docs/platform-facts/common.md that are decisions of the engine (rule 10).
[TestFixture]
public sealed class FactTests
{
    /// A call without `timeoutMs` gets a 5 s deadline, like `expect` in Playwright, from one place
    /// (EngineOptions.DefaultTimeout): a click on the disabled Cancel gives up at 5 s of engine time.
    [Test]
    [Fact("common.default-timeout")]
    public void A_call_without_a_timeout_gets_five_seconds()
    {
        Assert.That(EngineOptions.Default.DefaultTimeout, Is.EqualTo(TimeSpan.FromSeconds(5)));
        var clock = new FakeClock();
        using var s = InProcessSession.OnScene(clock);
        var app = s.Call("app.launch", $$$"""{"path":"{{{ScenePlatform.ScenePath}}}"}""").GetProperty("appId").GetString()!;
        var start = clock.Now;
        var e = Assert.Throws<RpcErrorException>(() => s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"cancel"}}"""));
        Assert.That(e!.Kind, Is.EqualTo("timeout"));
        Assert.That(clock.Now - start, Is.InRange(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5.1)), "the deadline was the default 5 s");
    }
}
