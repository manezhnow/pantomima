using Pantomima.Model;

namespace Pantomima.Client.CTrader;

/// The only way a scenario may press a control that trades: S30, on a demo account, behind its own switch
/// (PANTOMIMA_CTRADER_TRADE=1). <see cref="Safety.Forbidden"/> stays as it is: these ids are allowed here and
/// nowhere else, and every press re-reads the account first.
public static class TradeSafety
{
    /// Place order in the order window and the close button of one position row.
    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        BehaviourIds.PlaceOrder, Ids.ClosePosition,
    };

    public static bool Enabled => Environment.GetEnvironmentVariable("PANTOMIMA_CTRADER_TRADE") == "1";

    private static string? _account;

    /// A fresh read of the account selector: the type must be Demo, and the number the one the run started on.
    public static async Task RequireDemoAsync(App app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!Safety.Armed) Assert.Fail("not on a demo account: no trades");
        var t = (await app.SnapshotAsync()).Tree;
        var type = Tree.AccountType(t);
        var number = Tree.Text(t, Ids.AccountNumber)?.Trim();
        _account ??= number;
        if (type != "Demo" || number is null || number != _account)
        {
            Safety.Armed = false;
            Assert.Fail($"the account is now '{type}' {number} (the run started on Demo {_account}): no trades");
        }
    }

    public static async Task<ActionResult> Press(App app, Locator locator)
    {
        ArgumentNullException.ThrowIfNull(locator);
        if (!Enabled) Assert.Fail("PANTOMIMA_CTRADER_TRADE=1 is not set: no trades");
        if (locator.Selector.TestId is not { } id || !Allowed.Contains(id)) Assert.Fail($"{locator}: not on the trade allowlist");
        await RequireDemoAsync(app);
        return await locator.ClickAsync(ClickVia.Semantic, Scenario.Timeout);
    }
}

/// S30: one market order of 0.01 lots on the demo account, through the order window, then exactly that
/// position is closed. Other positions (the cloud cBot's) are only read: they must be the same before and after.
[TestFixture]
[Category("ctrader-trade")]
[NonParallelizable]
public sealed class TradeScenarios : Scenario
{
    [Test]
    public Task S30_Open_and_close_one_position_on_demo() => Run("S30", "demo trade: open 0.01 lots, find the new row, close exactly it", async () =>
    {
        if (!TradeSafety.Enabled) Assert.Ignore("PANTOMIMA_CTRADER_TRADE=1 is not set: the trade scenario runs only on request");
        await TradeSafety.RequireDemoAsync(App);
        await Safety.Click(App.GetByTestId(Ids.PositionsTab));
        var before = Rows(await ReadUntil(t => Tree.ById(t, Ids.PositionsGrid).Any(Tree.Visible)));

        await Safety.Click(App.GetByTestId(Ids.NewOrder));
        var window = App.Locator(new Selector(Role: Role.Window, Has: new Selector(TestId: BehaviourIds.PlaceOrder)));
        var volume = window.GetByTestId(Ids.Volume);
        await volume.FillAsync("0.01", Timeout);
        await volume.ExpectTextAsync("0.01", Timeout);
        await TradeSafety.Press(App, window.GetByTestId(BehaviourIds.PlaceOrder));

        var opened = await ReadUntil(t => Rows(t).Except(before).Any(), TimeSpan.FromSeconds(15));
        var mine = Rows(opened).Except(before).ToList();
        Assert.That(mine, Has.Count.EqualTo(1), $"one new position row; before {before.Count}, now {Rows(opened).Count}");
        TestContext.Out.WriteLine($"opened: {mine[0]}");
        if (Tree.All(opened).Any(n => Tree.Visible(n) && n.TestId == BehaviourIds.PlaceOrder))
            await Keys.Press(App, "Escape");

        // The row is picked by a cell text no other row has (its open time), and only its own close button is pressed.
        var key = UniqueCell(opened, mine[0]);
        Assert.That(key, Is.Not.Null, "a cell that tells the new row apart");
        var close = App.Locator(new Selector(TestId: Ids.ClosePosition, Within: new Selector(Role: Role.Row, Has: new Selector(Name: key))));
        await close.ExpectVisibleAsync(Timeout);
        await TradeSafety.Press(App, close);

        var after = await ReadUntil(t => !Rows(t).Contains(mine[0]), TimeSpan.FromSeconds(15));
        Assert.Multiple(() =>
        {
            Assert.That(Rows(after), Does.Not.Contain(mine[0]), "the new position is closed");
            Assert.That(Rows(after), Is.EquivalentTo(before), "every other position is as it was");
        });
    });

    /// Visible rows of the Positions grid, each as the texts of its cells.
    private static HashSet<string> Rows(Node t) => Tree.ById(t, Ids.PositionsGrid).Where(Tree.Visible)
        .SelectMany(g => Tree.All(g).Where(r => r.Role == Role.Row && Tree.Visible(r)))
        .Select(r => string.Join(" | ", Tree.All(r).Skip(1).Where(n => n.Role == Role.Text && !string.IsNullOrWhiteSpace(n.Name)).Select(n => n.Name)))
        .Where(s => s.Length > 0).ToHashSet(StringComparer.Ordinal);

    private static string? UniqueCell(Node t, string row)
    {
        var texts = Tree.All(t).Where(n => n.Name is not null).GroupBy(n => n.Name!).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return row.Split(" | ").Where(c => texts.GetValueOrDefault(c) == 1).OrderByDescending(c => c.Length).FirstOrDefault();
    }
}
