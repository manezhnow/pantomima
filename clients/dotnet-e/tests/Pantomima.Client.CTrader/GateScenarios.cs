using Pantomima.Model;

namespace Pantomima.Client.CTrader;

/// The 15 gate scenarios of docs/benchmark/baseline-2026-12-08.md, read-only. A scenario that trades in
/// cTrader.UITests (4–8, 10) reads the same controls and values here and never presses them; the login
/// scenario (1) reads the signed-in account instead of typing a password. Each scenario leaves cTrader as
/// it found it. Every result is read back (G8, G9): a click that returned "ok" proves nothing.
[TestFixture]
[Category("ctrader")]
[NonParallelizable]
public sealed partial class GateScenarios : Scenario
{
    [TearDown]
    public async Task BackToTrade()
    {
        // Whatever a scenario did, the next one starts in Trade with Watchlists and Positions.
        if (!Safety.Armed || App is null) return;
        try
        {
            if (Mac)
            {
                await MacBackToTrade();
                return;
            }
            await BackToTradeAsync();
        }
        catch (PantomimaException e)
        {
            TestContext.Progress.WriteLine($"teardown: {e.Kind}: {e.Message}");
        }
    }

    [Test, Order(1)]
    public Task S01_Signed_in_account_is_readable() => Run("C218453", "cTID account is signed in (read-only)", Mac ? MacS01 : async () =>
    {
        var t = await Read();
        Assert.Multiple(() =>
        {
            Assert.That(Tree.AccountType(t), Is.EqualTo("Demo"));
            Assert.That(Tree.Text(t, Ids.AccountNumber), Is.Not.Null.And.Not.Empty);
            Assert.That(Tree.Money(Tree.Text(t, Ids.AccountDetails)), Is.Not.Null, "balance in the account selector");
        });
    });

    [Test, Order(2)]
    public Task S02_Trade_to_Algo_and_back() => Run("C289876", "Trade → Algo → Trade", Mac ? MacS02 : async () =>
    {
        // Side-menu buttons ignore Invoke (fact), so the pointer. In 5.12 Algo is a web page, so the check is that
        // Trade goes away and comes back.
        await Click(Id(Ids.AlgoTab));
        await Id(Ids.PositionsTab).ExpectHiddenAsync(Timeout);
        await Click(Id(Ids.TradeTab));
        await Id(Ids.PositionsTab).ExpectVisibleAsync(Timeout);
    });

    [Test, Order(3)]
    public Task S03_Search_symbol_in_Market_Watch() => Run("C238847", "Search a symbol in Market Watch", Mac ? MacS03 : async () =>
    {
        // A result row names its symbol in FinderSymbolViewSymbolName_AId (in UIA only with allowautomation=true).
        static int Hits(Node t) => Tree.ById(t, Ids.FinderSymbolName).Count(n => Tree.Visible(n) && n.Name == "EURUSD");
        var before = Hits(await Read());
        try
        {
            await Fill(Id(Ids.Search), "EURUSD");
            await Id(Ids.Search).ExpectTextAsync("EURUSD", Timeout);
            var after = Hits(await ReadUntil(t => Hits(t) > before));
            Assert.That(after, Is.GreaterThan(before), "visible EURUSD rows in the search results");
        }
        finally
        {
            await Fill(Id(Ids.Search), "");
        }
    });

    [Test, Order(4)]
    public Task S04_New_order_window_opens_and_closes() => Run("C218710", "Order window opens and closes without an order", Mac ? MacS04 : async () =>
    {
        await Click(Id(Ids.NewOrder));
        try
        {
            // The order window is read, never submitted: its Place order button stays untouched.
            Assert.That(OrderWindowOpen(await ReadUntil(OrderWindowOpen)), Is.True, "the order window shows Place order");
        }
        finally
        {
            await Keys.Press(App, "Escape");
        }
        Assert.That(OrderWindowOpen(await ReadUntil(t => !OrderWindowOpen(t))), Is.False, "Escape closed the order window");
    });

    [Test, Order(5)]
    public Task S05_Quick_trade_prices_are_readable() => Run("C229131", "Sell and Buy prices read as numbers (no order)", Mac ? MacS05 : async () =>
    {
        var t = await Read();
        decimal? Price(string button) => Tree.ById(t, button).Select(b =>
            Tree.Money(string.Concat(b.Children.Where(c => c.TestId == Ids.QuickTradePrice).Select(c => c.Name)))).FirstOrDefault();
        var sell = Price(Ids.Sell);
        var buy = Price(Ids.Buy);
        Assert.That(sell, Is.Not.Null, "Sell price");
        Assert.That(buy, Is.Not.Null, "Buy price");
        Assert.That(buy!.Value, Is.GreaterThanOrEqualTo(sell!.Value), "Buy ≥ Sell (spread)");
    });

    [Test, Order(6)]
    public Task S06_Positions_show_SL_and_TP() => Run("C218661", "Positions grid has SL/TP columns and rows (no modify)", Mac ? MacS06 : async () =>
    {
        await Click(Id(Ids.PositionsTab));
        var t = await ReadUntil(t => Tree.ById(t, Ids.PositionsGrid).Any(Tree.Visible));
        var grid = Tree.VisibleById(t, Ids.PositionsGrid);
        var headers = Tree.All(grid).Where(n => n.Role != Role.Row).Select(n => n.Name).ToHashSet();
        var n = int.Parse(Tree.ById(t, Ids.PositionsTab).First().Children.FirstOrDefault(c => c.TestId == Ids.TabCount)?.Name ?? "0",
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.Multiple(() =>
        {
            Assert.That(headers, Does.Contain("SL").And.Contain("TP"), "column headers");
            if (n > 0) Assert.That(Tree.All(grid).Count(x => x.Role == Role.Row), Is.GreaterThan(0), $"the tab says {n} positions; rows in the grid");
        });
    });

    [Test, Order(7)]
    public Task S07_Each_position_has_a_close_button() => Run("C218664", "Close button per position is present (not pressed)", Mac ? MacS07 : async () =>
    {
        await Click(Id(Ids.PositionsTab));
        var t = await Read();
        var n = int.Parse(Tree.ById(t, Ids.PositionsTab).First().Children.FirstOrDefault(c => c.TestId == Ids.TabCount)?.Name ?? "0",
            System.Globalization.CultureInfo.InvariantCulture);
        if (n == 0) Assert.Inconclusive("no open positions on the demo account; nothing to read");
        // One per row; the header has none of its own in 5.10 but carries one template copy.
        Assert.That(Tree.ById(t, Ids.ClosePosition).Count(), Is.GreaterThanOrEqualTo(n));
    });

    [Test, Order(8)]
    public Task S08_Balance_and_equity_are_numbers() => Run("C219628", "Balance and equity read as numbers", Mac ? MacS08 : async () =>
    {
        var t = await Read();
        var balance = Tree.Money(Tree.BalanceValue(t, "Balance"));
        var equity = Tree.Money(Tree.BalanceValue(t, "Equity"));
        var selector = Tree.Money(Tree.Text(t, Ids.AccountDetails)?.Split('•')[0]);
        Assert.Multiple(() =>
        {
            Assert.That(balance, Is.Not.Null, "Balance");
            Assert.That(equity, Is.Not.Null, "Equity");
            Assert.That(selector, Is.EqualTo(balance), "the account selector shows the same balance");
        });
    });

    [Test, Order(9)]
    public Task S09_History_tab_has_rows() => Run("SRE_History", "History tab shows rows", Mac ? MacS09 : async () =>
    {
        await Click(Id(Ids.HistoryTab));
        static int Rows(Node t) => Tree.ById(t, Ids.HistoryGrid).Where(Tree.Visible)
            .Sum(g => Tree.All(g).Count(r => r.Role == Role.Row && Tree.Visible(r)));
        var t = await ReadUntil(t => Rows(t) > 0);
        // Without allowautomation=true a TradeWatch tab picked after start shows only its title in UIA (win.ctrader.allowautomation).
        Assert.That(Rows(t), Is.GreaterThan(0), "visible rows in the History grid");
    });

    [Test, Order(10)]
    public Task S10_Chart_limit_controls_are_readable() => Run("SRE_LimitViaChart", "Chart limit-order controls and volume read (no order)", Mac ? MacS10 : async () =>
    {
        var t = await Read();
        // One pair per chart in the workspace; the first visible chart is enough for a read.
        var sell = Tree.ById(t, Ids.SellLimit).FirstOrDefault(Tree.Visible);
        Assert.That(sell, Is.Not.Null, "a visible Sell limit control");
        Assert.That(Tree.ById(t, Ids.BuyLimit).Any(Tree.Visible), "a visible Buy limit control");
        var lots = Tree.All(sell!).Select(x => x.Name).FirstOrDefault(s => s?.Contains("Lots", StringComparison.Ordinal) == true);
        Assert.That(Tree.Money(lots), Is.GreaterThan(0m), $"volume on the limit button: '{lots}'");
    });

    [Test, Order(11)]
    public Task S11_Change_chart_period_and_restore() => Run("C219419", "Change chart period, then restore it", Mac ? MacS11 : async () =>
    {
        // Every chart has its own period button; the chart is picked by its symbol (within + has, rule 15).
        // The chart's own list has minutes and hours only, so the chart is one whose period that list can put back
        // (on the stand's workspace EURJPY is on D1, GBPUSD on h6).
        var t = await Read();
        var charts = Tree.All(t).Where(c => c.Name == Ids.ChartContainer && Tree.Visible(c)).ToList();
        Assert.That(charts.SelectMany(c => Tree.ById(c, Ids.SymbolName)).Any(n => !string.IsNullOrEmpty(n.Name)), Is.True, "a chart symbol");
        var symbol = charts.Where(c => Label(Tree.Text(c, Ids.TimeframeLetter) ?? "", Tree.Text(c, Ids.TimeframeNumber) ?? "") is not null)
            .SelectMany(c => Tree.ById(c, Ids.SymbolName)).Select(n => n.Name).FirstOrDefault(n => !string.IsNullOrEmpty(n));
        if (symbol is null) Assert.Inconclusive("no visible chart is on a period its own list can restore (minutes or hours)");
        var chart = App.GetByName(Ids.ChartContainer).Has(new Selector(TestId: Ids.SymbolName, Name: symbol));
        var button = chart.GetByTestId(Ids.Timeframe);
        string? Frame(Node tree, string id) => Tree.All(tree)
            .Where(n => n.Name == Ids.ChartContainer && Tree.Visible(n) && Tree.All(n).Any(c => c.TestId == Ids.SymbolName && c.Name == symbol))
            .Select(c => Tree.Text(c, id)).FirstOrDefault(x => x is not null);
        var letter = Frame(t, Ids.TimeframeLetter);
        var number = Frame(t, Ids.TimeframeNumber);
        Assert.That(letter, Is.Not.Null, $"period of the {symbol} chart");
        // The toolbar's quick periods act on the active chart, not this one: the period is set from this chart's own
        // list (StandartTimeframe_AId), which has minutes and hours only. Another period could not be put back, so stop.
        if (Label(letter!, number!) is null) Assert.Inconclusive($"the {symbol} chart is on {letter}{number}, which its list cannot restore");
        var (toLetter, toNumber) = letter == "h" && number == "1" ? ("m", "15") : ("h", "1");
        try
        {
            await Pick(toLetter, toNumber);
            var after = await ReadUntil(x => Frame(x, Ids.TimeframeLetter) == toLetter && Frame(x, Ids.TimeframeNumber) == toNumber);
            Assert.That($"{Frame(after, Ids.TimeframeLetter)}{Frame(after, Ids.TimeframeNumber)}", Is.EqualTo($"{toLetter}{toNumber}"), $"period of the {symbol} chart");
        }
        finally
        {
            await Pick(letter!, number!);
            var back = await ReadUntil(x => Frame(x, Ids.TimeframeLetter) == letter && Frame(x, Ids.TimeframeNumber) == number);
            Assert.That($"{Frame(back, Ids.TimeframeLetter)}{Frame(back, Ids.TimeframeNumber)}", Is.EqualTo($"{letter}{number}"), "period restored");
        }

        async Task Pick(string l, string n)
        {
            // The period button is a toggle that stays On after a pick, and then a click only turns it Off: reset it first.
            bool? On(Node x) => Tree.All(x).Where(c => c.Name == Ids.ChartContainer && Tree.Visible(c) && Tree.All(c).Any(d => d.TestId == Ids.SymbolName && d.Name == symbol))
                .SelectMany(c => Tree.ById(c, Ids.Timeframe)).Select(b => b.Checked).FirstOrDefault();
            if (On(await Read()) == true) await Safety.Click(button);
            await Safety.Click(button);
            var list = Id(Ids.TimeframeList);
            await list.ExpectVisibleAsync(Timeout);
            await Click(list.Locate(new Selector(TestId: Ids.TimeframeChoice, Name: Label(l, n))));
            if (Tree.ById(await Read(), Ids.TimeframeList).Any(Tree.Visible)) await Keys.Press(App, "Escape");
            // The list fades out on its own after a pick, sometimes slower than 5 s; the period read back is the check.
            await ReadUntil(x => !Tree.ById(x, Ids.TimeframeList).Any(Tree.Visible), TimeSpan.FromSeconds(10));
        }

        static string? Label(string l, string n) => (l, n) switch
        {
            ("m", "1") => "1 minute",
            ("m", _) => $"{n} minutes",
            ("h", "1") => "1 hour",
            ("h", _) => $"{n} hours",
            _ => null,
        };
    });

    [Test, Order(12)]
    public Task S12_Switch_colour_theme_and_back() => Run("C218896", "Switch colour theme, then back", Mac ? MacS12 : async () =>
    {
        var before = await Luminance();
        await Click(Id(Ids.SwitchTheme));
        double after = before;
        try
        {
            // The theme has no text in the tree; the window's brightness must move by at least 20 of 255.
            for (var i = 0; i < 10 && Math.Abs(after - before) < 20; i++)
            {
                await Task.Delay(200);
                after = await Luminance();
            }
            Assert.That(Math.Abs(after - before), Is.GreaterThanOrEqualTo(20), $"mean luminance {before:F0} → {after:F0}");
        }
        finally
        {
            await Click(Id(Ids.SwitchTheme));
        }
    });

    [Test, Order(13)]
    public Task S13_cBot_list_offers_add_instance() => Run("C219044", "Algo opens its cBots page (Add instance is web content)", Mac ? MacS13 : async () =>
    {
        // 5.12: Algo is a WebView2 page; its DOM is in UIA under RootWebArea, but reading web content is a later phase
        // (ADR 0006, item 6). The gate checks that Trade gives way to a visible web root; Add instance is a known limit.
        static int Roots(Node t) => Tree.ById(t, Ids.WebRoot).Count(Tree.Visible);
        var before = Roots(await Read());
        await Click(Id(Ids.AlgoTab));
        await Id(Ids.PositionsTab).ExpectHiddenAsync(Timeout);
        var t = await ReadUntil(t => Roots(t) > 0 && Tree.ById(t, Ids.PositionsTab).All(n => !Tree.Visible(n)));
        Assert.That(Roots(t), Is.GreaterThan(0), $"a visible web root in Algo (before: {before})");
    });

    [Test, Order(14)]
    public Task S14_All_symbols_category_expands_and_collapses() => Run("C239439", "All symbols: a category expands and collapses", Mac ? MacS14 : async () =>
    {
        // A category is an Expander named after its asset class ("Forex (Spot)" on this broker); its header is a
        // WatchlistToggleButton_AId with that name, a ToggleButton whose state is the category's. Its rows are no
        // proof: a collapsed category keeps them in UIA with their last bounds (fact win.wpf.collapsed-stale-bounds),
        // and the search results keep a collapsed copy of the whole list whose headers follow the same state, so the
        // scenario counts the headers that are on.
        static bool Header(Node t) => Tree.ById(t, Ids.CategoryToggle).Any(n => Tree.Visible(n) && n.Name == Forex);
        static int Open(Node t) => Tree.ById(t, Ids.CategoryToggle).Count(n => n.Name == Forex && n.Checked == true);
        await Click(Id(Ids.AllSymbols));
        var t = await ReadUntil(Header);
        if (!Header(t))
            Assert.Fail($"no visible '{Forex}' under All symbols; visible headers: {string.Join(" | ", Tree.ById(t, Ids.CategoryToggle).Where(Tree.Visible).Select(n => n.Name))}");
        var closed = Open(t);
        await Safety.ClickCategory(App, Forex);
        try
        {
            Assert.That(Open(await ReadUntil(x => Open(x) > closed)), Is.GreaterThan(closed), $"{Forex} is expanded");
        }
        finally
        {
            await Safety.ClickCategory(App, Forex);
        }
        Assert.That(Open(await ReadUntil(x => Open(x) == closed)), Is.EqualTo(closed), $"{Forex} is collapsed again");
    });

    private const string Forex = "Forex (Spot)";

    [Test, Order(15)]
    public Task S15_Hotkey_hides_and_shows_main_menu() => Run("C249043", "Ctrl+Q collapses and expands the main menu", Mac ? MacS15 : async () =>
    {
        // 5.12: "show/hide menu" collapses the left sidebar to its icons; the toggle's UIA Name says which. expect text
        // reads "" on this button (the Name is not its text), so the Name is read from the tree.
        static string? Toggle(Node t) => Tree.Text(t, Ids.SidebarToggle);
        // Opening Algo collapses the sidebar, so the start state varies: Ctrl+Q must flip it, and flip it back.
        var start = Toggle(await Read());
        Assert.That(start, Is.EqualTo(Ids.SidebarOpen).Or.EqualTo(Ids.SidebarClosed), "sidebar toggle readable");
        var flipped = start == Ids.SidebarOpen ? Ids.SidebarClosed : Ids.SidebarOpen;
        await Keys.PressOn(Id(Ids.PositionsTab), "Control+Q");
        try
        {
            Assert.That(Toggle(await ReadUntil(t => Toggle(t) == flipped)), Is.EqualTo(flipped), "Ctrl+Q flipped the sidebar");
        }
        finally
        {
            if (Toggle(await Read()) == flipped)
                await Keys.Press(App, "Control+Q");
        }
        Assert.That(Toggle(await ReadUntil(t => Toggle(t) == start)), Is.EqualTo(start), "Ctrl+Q flipped it back");
    });
}
