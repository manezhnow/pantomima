using Pantomima.Client.CTrader;
using Pantomima.Model;

// Outside the namespace of the CTrader set-up fixture on purpose: these run in CI without a cTrader.
namespace Pantomima.Client.CTraderGuard;

[TestFixture]
public sealed class SafetyTests
{
    [Test]
    public void The_close_button_on_its_own_is_refused() =>
        Assert.That(Safety.Refusal(new Selector(TestId: Safety.CloseButton)), Is.EqualTo("close button only inside a named window"));

    [Test]
    public void The_close_button_inside_a_named_window_is_allowed() =>
        Assert.That(Safety.Refusal(new Selector(TestId: Safety.CloseButton, Within: new Selector(TestId: "OrderWindow"))), Is.Null);

    [Test]
    public void A_trading_control_is_refused_even_inside_a_window() =>
        Assert.That(Safety.Refusal(new Selector(TestId: Ids.Buy, Within: new Selector(TestId: "OrderWindow"))), Does.Contain("trades"));

    [Test]
    public void A_selector_without_an_AutomationId_is_refused() =>
        Assert.That(Safety.Refusal(new Selector(Name: "Trade")), Does.Contain("AutomationId"));

    [Test]
    public void A_harmless_control_is_allowed() =>
        Assert.That(Safety.Refusal(new Selector(TestId: Ids.PositionsTab)), Is.Null);
}
