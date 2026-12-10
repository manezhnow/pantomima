using Pantomima.Model;

namespace Pantomima.Client.CTrader;

/// The only way a scenario may press a control that trades: S30, on a demo account, behind its own switch
/// (PANTOMIMA_CTRADER_TRADE=1). <see cref="Safety.Forbidden"/> stays as it is: these ids are allowed here and
/// nowhere else, and every press reads the account afresh first (<see cref="Safety.RequireDemoAsync"/>).
public static class TradeSafety
{
    /// Place order in the order window and the close button of one position row.
    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        BehaviourIds.PlaceOrder, Ids.ClosePosition,
    };

    public static bool Enabled => Environment.GetEnvironmentVariable("PANTOMIMA_CTRADER_TRADE") == "1";

    public static async Task<ActionResult> Press(Locator locator)
    {
        ArgumentNullException.ThrowIfNull(locator);
        if (!Enabled) Assert.Fail("PANTOMIMA_CTRADER_TRADE=1 is not set: no trades");
        if (locator.Selector.TestId is not { } id || !Allowed.Contains(id)) Assert.Fail($"{locator}: not on the trade allowlist");
        // A fresh read of the account right before the press: the pinned demo account, or the suite disarms.
        await Safety.RequireDemoAsync(TimeSpan.Zero);
        return await locator.ClickAsync(ClickVia.Pointer, Scenario.Timeout);
    }

    /// The one volume S30 trades: the minimum, 0.01 lots.
    public const string Lots = "0.01";

    /// Types <see cref="Lots"/> into the volume field of the order window, and nothing else: <see cref="Safety.Fill"/>
    /// still refuses the volume. Only the field inside the order window (`within` its title), only behind the trade
    /// switch, and the account is read afresh first. The caller reads the field back before any press.
    public static async Task TypeMinimumVolume(Locator volume)
    {
        ArgumentNullException.ThrowIfNull(volume);
        if (!Enabled) Assert.Fail("PANTOMIMA_CTRADER_TRADE=1 is not set: no trades");
        if (volume.Selector is not { TestId: Ids.Volume, Within: { Role: Role.Window, Text: BehaviourIds.OrderWindowTitle } })
            Assert.Fail($"{volume}: only the volume field of the order window");
        await Safety.RequireDemoAsync(TimeSpan.Zero);
        await Keys.ClickToFocus(volume);
        await Keys.Press(CTrader.App, "Control+A");
        await CTrader.App.TypeAsync(Lots);
    }

    /// Whether the volume the order window shows is exactly 0.01 lots (either decimal separator).
    public static bool IsMinimum(string? value) => value?.Trim() is "0.01" or "0,01";
}

/// S30: one market order of 0.01 lots (typed by <see cref="TradeSafety.TypeMinimumVolume"/>, read back before the press)
/// on the demo account, through the order window, then exactly that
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
        await Safety.RequireDemoAsync(TimeSpan.Zero);
        await Safety.Click(App.GetByTestId(Ids.PositionsTab));
        var start = await ReadUntil(t => Tree.ById(t, Ids.PositionsGrid).Any(Tree.Visible));
        var before = Rows(start);
        TestContext.Out.WriteLine($"balance before: {Tree.BalanceValue(start, "Balance")} at {DateTime.UtcNow:HH:mm:ss} UTC");

        // An order window left open (a run cut short) would make New order ask to close it first.
        await CloseOrderWindow();
        await Safety.Click(App.GetByTestId(Ids.NewOrder));
        // The window is waited for by reading the tree: a filtered expect inside it can hang (fact
        // win.ctrader.filtered-offscreen-read-hangs).
        await ReadUntil(OrderWindowOpen);
        try
        {
            await TradeSafety.TypeMinimumVolume(OrderWindow.GetByTestId(Ids.Volume));
            var shown = await ReadUntil(t => Volumes(t) is [var v] && TradeSafety.IsMinimum(v), TimeSpan.FromSeconds(3));
            var volumes = Volumes(shown);
            if (volumes is not [var only] || !TradeSafety.IsMinimum(only))
                Assert.Fail($"the order window shows volume [{string.Join(", ", volumes)}], not {TradeSafety.Lots}: Place order is not pressed");
            TestContext.Out.WriteLine($"volume: {volumes[0]} lots");
            await TradeSafety.Press(OrderWindow.GetByTestId(BehaviourIds.PlaceOrder));
        }
        catch
        {
            // Nothing was placed: the order window is closed before the failure is reported.
            await CloseOrderWindow();
            throw;
        }

        var opened = await ReadUntil(t => Opened(t).Except(Opened(before)).Any(), TimeSpan.FromSeconds(15));
        var mine = Rows(opened).Where(r => OpenTime(r) is { } o && !Opened(before).Contains(o)).ToList();
        Assert.That(mine, Has.Count.EqualTo(1), $"one new position row; before {before.Count}, now {Rows(opened).Count}");
        TestContext.Out.WriteLine($"opened at {DateTime.UtcNow:HH:mm:ss} UTC: {mine[0]}");
        await CloseOrderWindow();

        // The row is picked by its open time (a cell no other row has and that does not change, unlike the P&L).
        var key = OpenTime(mine[0]);
        Assert.That(key, Is.Not.Null, "the new row's open time");
        await ClosePosition(key!);

        var after = await ReadUntil(t => !Opened(t).Contains(key!), TimeSpan.FromSeconds(15));
        Assert.Multiple(() =>
        {
            Assert.That(Opened(after), Does.Not.Contain(key), "the new position is closed");
            Assert.That(Opened(after), Is.EquivalentTo(Opened(before)), "every other position is still open");
        });
        var end = await ReadUntil(t => Tree.BalanceValue(t, "Balance") is not null);
        TestContext.Out.WriteLine($"closed at {DateTime.UtcNow:HH:mm:ss} UTC; balance after: {Tree.BalanceValue(end, "Balance")}");
    });

    /// Closes a position that S30 opened and left open (a failure between the press and the close): run explicitly
    /// with PANTOMIMA_CTRADER_TRADE=1 and PANTOMIMA_CTRADER_CLOSE_OPENED set to the row's open time exactly as the
    /// grid shows it. Only a 0.01-lot row with that open time, and only when exactly one row has it.
    [Test]
    [Explicit("recovery: closes the one position S30 left open")]
    public Task S30_Close_the_position_it_left_open() => Run("S30-close", "recovery: close the 0.01-lot position S30 left open", async () =>
    {
        if (!TradeSafety.Enabled) Assert.Ignore("PANTOMIMA_CTRADER_TRADE=1 is not set");
        var opened = Environment.GetEnvironmentVariable("PANTOMIMA_CTRADER_CLOSE_OPENED");
        if (string.IsNullOrWhiteSpace(opened)) Assert.Fail("PANTOMIMA_CTRADER_CLOSE_OPENED: the open time of the row to close");
        await Safety.RequireDemoAsync(TimeSpan.Zero);
        await Safety.Click(App.GetByTestId(Ids.PositionsTab));
        var t = await ReadUntil(x => Tree.ById(x, Ids.PositionsGrid).Any(Tree.Visible));
        var rows = Rows(t).Where(r => OpenTime(r) == opened).ToList();
        Assert.That(rows, Has.Count.EqualTo(1), $"exactly one row opened at {opened}");
        Assert.That(rows[0].Split(" | "), Does.Contain($"{TradeSafety.Lots} Lots"), "the row is 0.01 lots");
        TestContext.Out.WriteLine($"balance before: {Tree.BalanceValue(t, "Balance")}; closing: {rows[0]}");
        await ClosePosition(opened!);
        var after = await ReadUntil(x => !Opened(x).Contains(opened!), TimeSpan.FromSeconds(15));
        Assert.That(Opened(after), Does.Not.Contain(opened), "the position is closed");
        var end = await ReadUntil(x => Tree.BalanceValue(x, "Balance") is not null);
        TestContext.Out.WriteLine($"closed at {DateTime.UtcNow:HH:mm:ss} UTC; balance after: {Tree.BalanceValue(end, "Balance")}");
    });

    /// Presses the close button of the one row whose open time is <paramref name="openTime"/>. The button is waited
    /// for by reading the tree: a filtered expect in the grid can hang (fact win.ctrader.filtered-offscreen-read-hangs).
    private static async Task ClosePosition(string openTime)
    {
        var row = new Selector(Role: Role.Row, Has: new Selector(Role: Role.Text, Name: openTime));
        var t = await ReadUntil(x => CloseButtons(x, openTime) == 1);
        Assert.That(CloseButtons(t, openTime), Is.EqualTo(1), $"one close button in the row opened at {openTime}");
        await TradeSafety.Press(App.Locator(new Selector(TestId: Ids.ClosePosition, Within: row)));

        // Until its terms are accepted on the profile, the close button opens the Quick Trade terms window instead of
        // closing. The suite never accepts terms: it closes that window untouched and fails, naming it.
        var shown = await ReadUntil(x => QuickTradeTerms(x) || !Opened(x).Contains(openTime), TimeSpan.FromSeconds(5));
        if (QuickTradeTerms(shown))
        {
            await Safety.Click(App.Locator(new Selector(TestId: Safety.CloseButton, Within: new Selector(Role: Role.Window, Text: QuickTradeTitle))));
            Assert.Fail($"the close button opened the Quick Trade terms instead of closing; the position opened at {openTime} is still open (the profile has not accepted Quick Trade, and the suite does not)");
        }
    }

    /// Closes the order window by its own close button: after a trade it stays open on its result page behind the main window, where
    /// Escape does not reach it, and once its fields were edited cTrader asks "close Place order window?", answered Yes
    /// (closing the window places nothing).
    private static async Task CloseOrderWindow()
    {
        // The confirmation is a child window of the order window with its own close button, so a close "within the
        // order window" would match two: an open confirmation is answered first.
        await ConfirmClose(await Read());
        if (!OrderWindowShown(await Read())) return;
        await Safety.Click(App.Locator(new Selector(TestId: Safety.CloseButton, Within: new Selector(Role: Role.Window, Text: BehaviourIds.OrderWindowTitle))));
        var t = await ReadUntil(x => !OrderWindowShown(x) || Confirming(x), TimeSpan.FromSeconds(3));
        await ConfirmClose(t);
        t = await ReadUntil(x => !OrderWindowShown(x), TimeSpan.FromSeconds(3));
        Assert.That(OrderWindowShown(t), Is.False, "the order window is closed");
    }

    private static bool Confirming(Node t) =>
        Tree.ById(t, ConfirmYes).Any(Tree.Visible) && Tree.All(t).Any(n => n.Name == ConfirmCloseText);

    private static async Task ConfirmClose(Node t)
    {
        if (!Confirming(t)) return;
        await Safety.Click(App.Locator(new Selector(TestId: ConfirmYes, Name: "Yes")));
        await ReadUntil(x => !Confirming(x), TimeSpan.FromSeconds(3));
    }

    /// A visible order window by its title, whatever page it shows (after a trade: "Thank you!", no Place order).
    private static bool OrderWindowShown(Node t) => Tree.All(t).Any(w =>
        w.Role == Role.Window && w.Name?.StartsWith(BehaviourIds.OrderWindowTitle, StringComparison.Ordinal) == true && Tree.Visible(w));

    private const string ConfirmYes = "Dialogs_MessageBoxView__Button_PositiveButtonText_AId";
    private const string ConfirmCloseText = "Are you sure that you want to close Place order window?";

    private const string QuickTradeTitle = "Quick Trade - ";

    private static bool QuickTradeTerms(Node t) => Tree.All(t).Any(w =>
        w.Role == Role.Window && w.Name?.StartsWith(QuickTradeTitle, StringComparison.Ordinal) == true && Tree.Visible(w));

    private static int CloseButtons(Node t, string openTime) => Tree.ById(t, Ids.PositionsGrid).Where(Tree.Visible)
        .SelectMany(g => Tree.All(g).Where(r => r.Role == Role.Row && Tree.Visible(r)
            && Tree.All(r).Any(n => n.Role == Role.Text && n.Name == openTime)))
        .Sum(r => Tree.ById(r, Ids.ClosePosition).Count(Tree.Visible));

    /// The open times of the visible rows: what tells positions apart (a row's other cells, the P&L, change by the tick).
    private static HashSet<string> Opened(IEnumerable<string> rows) => rows.Select(OpenTime).OfType<string>().ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> Opened(Node t) => Opened(Rows(t));

    /// The open time cell of a row, as the grid shows it (date and time).
    private static string? OpenTime(string row) => row.Split(" | ").FirstOrDefault(c =>
        System.Text.RegularExpressions.Regex.IsMatch(c, @"^\d{1,2}/\d{1,2}/\d{4} \d{1,2}:\d{2}:\d{2}$"));

    /// The volumes the open order window shows: its visible, enabled volume fields.
    private static List<string?> Volumes(Node t) => Tree.All(t)
        .Where(w => w.Role == Role.Window && w.Name?.StartsWith(BehaviourIds.OrderWindowTitle, StringComparison.Ordinal) == true && Tree.Visible(w))
        .SelectMany(w => Tree.ById(w, Ids.Volume).Where(n => Tree.Visible(n) && n.Enabled != false))
        .Select(n => n.Value).ToList();

    /// Visible rows of the Positions grid, each as the texts of its cells.
    private static HashSet<string> Rows(Node t) => Tree.ById(t, Ids.PositionsGrid).Where(Tree.Visible)
        .SelectMany(g => Tree.All(g).Where(r => r.Role == Role.Row && Tree.Visible(r)))
        .Select(r => string.Join(" | ", Tree.All(r).Skip(1).Where(n => n.Role == Role.Text && !string.IsNullOrWhiteSpace(n.Name)).Select(n => n.Name)))
        .Where(s => s.Length > 0).ToHashSet(StringComparer.Ordinal);
}
