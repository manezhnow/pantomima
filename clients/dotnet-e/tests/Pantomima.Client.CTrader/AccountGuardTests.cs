using Pantomima.Client.CTrader;
using Pantomima.Model;

// Outside the namespace of the CTrader set-up fixture on purpose: these run in CI without a cTrader.
namespace Pantomima.Client.CTraderGuard;

[TestFixture]
public sealed class AccountGuardTests
{
    private static int _ref;

    private static Node N(string? testId = null, string? name = null, params Node[] children) =>
        new() { Ref = $"e{++_ref}", Role = Role.Text, TestId = testId, Name = name, Children = [.. children] };

    private static Node Selector(string type, string number) =>
        N(null, "window", N(Ids.AccountType, type), N(Ids.AccountNumber, number));

    [Test]
    public void The_pinned_demo_account_passes() =>
        Assert.That(AccountGuard.Refusal(AccountGuard.Read(Selector("Demo • ", "5123456")), "5123456"), Is.Null);

    [Test]
    public void A_live_account_is_refused_whatever_the_pin() =>
        Assert.That(AccountGuard.Refusal(AccountGuard.Read(Selector("Live • ", "5123456")), "5123456"), Does.Contain("'Live'"));

    [TestCase("Real")]
    [TestCase("Демо")]
    [TestCase("demo")]
    public void Any_type_other_than_Demo_is_refused(string type) =>
        Assert.That(AccountGuard.Refusal(AccountGuard.Read(Selector(type, "5123456")), "5123456"), Is.Not.Null);

    [Test]
    public void Another_demo_account_is_refused_and_both_numbers_are_masked()
    {
        var refusal = AccountGuard.Refusal(AccountGuard.Read(Selector("Demo", "5123456")), "5999999");
        Assert.That(refusal, Does.Contain("…456").And.Contain("…999").And.Not.Contain("5123456"));
    }

    [Test]
    public void No_pin_is_a_refusal_that_names_the_variable() =>
        Assert.That(AccountGuard.Refusal(AccountGuard.Read(Selector("Demo", "5123456")), null), Does.Contain(AccountGuard.PinVariable));

    [Test]
    public void No_selector_in_the_tree_is_a_refusal() =>
        Assert.That(AccountGuard.Refusal(AccountGuard.Read(N(null, "window")), "5123456"), Does.Contain("unreadable"));

    [Test]
    public void Copies_that_disagree_are_a_refusal()
    {
        // A hidden copy of the selector still saying Live must not be outvoted by a visible Demo, nor the reverse.
        var tree = N(null, "window", N(Ids.AccountType, "Demo • "), N(Ids.AccountType, "Live • "), N(Ids.AccountNumber, "5123456"));
        Assert.That(AccountGuard.Refusal(AccountGuard.Read(tree), "5123456"), Does.Contain("disagree"));
    }

    [Test]
    public void Identical_copies_count_as_one()
    {
        var tree = N(null, "window", Selector("Demo • ", "5123456"), Selector("Demo • ", "5 123 456"));
        Assert.That(AccountGuard.Refusal(AccountGuard.Read(tree), "5123456"), Is.Null);
    }

    [TestCase("5123456", "5123456")]
    [TestCase("5 123 456", "5123456")]
    [TestCase("5\u00A0123\u202F456 • ", "5123456")]
    [TestCase("Pantomima tests", "Pantomimatests")]
    [TestCase("", null)]
    [TestCase(" • ", null)]
    [TestCase(null, null)]
    public void Labels_drop_spaces_and_the_bullet(string? text, string? label) =>
        Assert.That(AccountGuard.LabelOf(text), Is.EqualTo(label));

    [TestCase("Free • ")]
    [TestCase("")]
    public void Free_or_empty_type_is_refused(string type) =>
        Assert.That(AccountGuard.Refusal(AccountGuard.Read(Selector(type, "5123456")), "5123456"), Is.Not.Null);

    [Test]
    public void A_hidden_number_is_a_refusal() =>
        Assert.That(AccountGuard.Refusal(AccountGuard.Read(Selector("Demo • ", "")), "5123456"), Does.Contain("unreadable"));

    [Test]
    public void The_account_selector_is_never_a_click_target()
    {
        Assert.That(Safety.AccountControls, Does.Contain(Ids.AccountSelector));
        Assert.That(Safety.AccountControls.Overlaps(Safety.Forbidden), Is.False);
    }
}
