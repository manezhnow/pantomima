using System.Globalization;
using Pantomima.Model;

namespace Pantomima.Client.CTrader;

/// The macOS twins of the 15 gate scenarios (ADR 0009: one set on both OSes). cTrader for Mac is an AppKit app with
/// its own AXIdentifiers, so each twin checks the same user-visible result as its Windows scenario through the Mac
/// controls: same UITest id, same read-back, same "read-only, leaves it as it found it". Where the Mac app has another
/// control for the same thing (the order window closes by Cancel, the main menu hotkey is Cmd+Shift+M), the twin uses
/// it and says so. Ids from cTrader for Mac 0.1.227 on the Tart stand (docs/ctrader-stand.md).
public sealed partial class GateScenarios
{
    private static bool Mac => OperatingSystem.IsMacOS();

    private static async Task MacBackToTrade()
    {
        await MacOpenApp("Trade");
        await Click(Segment("Watchlists"));
        await Click(TradeWatchTab("Positions"));
    }

    /// Opens an app of the sidebar ("Trade", "Algo") with the sidebar expanded. On the Mac a click on the app that is
    /// already open collapses or expands the sidebar instead (docs/ctrader-stand.md), so the app is clicked only when
    /// another one is open, and its icon only to expand the sidebar again.
    internal static async Task MacOpenApp(string app)
    {
        var t = await Read();
        if (MacOpenNow(t) != app)
        {
            await Click(MacOpen(t) ? Sidebar(app) : Id(MacIds.SidebarIcon, MacIds.Icons[app]));
            t = await ReadUntil(x => MacOpenNow(x) == app);
        }
        if (!MacOpen(t))
        {
            await Click(Id(MacIds.SidebarIcon, MacIds.Icons[app]));
            await ReadUntil(MacOpen);
        }
    }

    /// The sidebar is expanded while its app titles show.
    internal static bool MacOpen(Node t) => Tree.ById(t, MacIds.SidebarTitle).Any(Tree.Visible);

    /// The app in the main area: Trade shows its chart group, Algo its automate view.
    internal static string? MacOpenNow(Node t) =>
        Tree.ById(t, MacIds.TradeAppView).Any(Tree.Visible) ? "Trade" : Tree.ById(t, MacIds.AlgoAppView).Any(Tree.Visible) ? "Algo" : null;

    /// A Market Watch or Algo segment ("Watchlists", "All symbols", "cBots"): its segments have no id of their own.
    private static Locator Segment(string name, string control = MacIds.MarketWatchSegments) =>
        App.Locator(new Selector(Name: name, Within: new Selector(TestId: control)));

    private static Locator Sidebar(string app) => Id(MacIds.SidebarTitle, app);

    private static Locator TradeWatchTab(string name) => Id(MacIds.TradeWatchTab, name);

    private static async Task MacS01()
    {
        var t = await Read();
        var seen = AccountGuard.Read(t);
        Assert.Multiple(() =>
        {
            Assert.That(seen.Type, Is.EqualTo("Demo"));
            Assert.That(seen.Number, Is.Not.Null.And.Not.Empty);
            Assert.That(Tree.Money(MacAccount.Balance(t)), Is.Not.Null, "balance in the account selector");
        });
    }

    private static async Task MacS02()
    {
        await MacOpenApp("Algo");
        await TradeWatchTab("Positions").ExpectHiddenAsync(Scenario.Timeout);
        await MacOpenApp("Trade");
        await TradeWatchTab("Positions").ExpectVisibleAsync(Scenario.Timeout);
    }

    private static async Task MacS03()
    {
        static int Hits(Node t) => Tree.ById(t, MacIds.SearchResultSymbol).Count(n => Tree.Visible(n) && n.Name == "EURUSD");
        var before = Hits(await Read());
        try
        {
            await Fill(Id(MacIds.Search), "EURUSD");
            await Id(MacIds.Search).ExpectTextAsync("EURUSD", Scenario.Timeout);
            var after = Hits(await ReadUntil(t => Hits(t) > before));
            Assert.That(after, Is.GreaterThan(before), "visible EURUSD rows in the search results");
        }
        finally
        {
            await Fill(Id(MacIds.Search), "");
        }
    }

    private static async Task MacS04()
    {
        // The toolbar's New order opens the order window; Escape does not close it on the Mac, its Cancel does.
        static bool Open(Node t) => Tree.ById(t, MacIds.OrderWindowPlace).Any(Tree.Visible);
        await Click(Id(MacIds.ToolbarNewOrder));
        try
        {
            Assert.That(Open(await ReadUntil(Open)), Is.True, "the order window shows Place order");
        }
        finally
        {
            await Click(Id(MacIds.OrderWindowCancel));
        }
        Assert.That(Open(await ReadUntil(t => !Open(t))), Is.False, "Cancel closed the order window");
    }

    private static async Task MacS05()
    {
        var t = await Read();
        // "1.08011 ± 0 pip(s)": the price is the text before the ±.
        decimal? Price(string button) => Tree.ById(t, button).Where(Tree.Visible)
            .Select(b => Tree.Money(Tree.ById(b, MacIds.TradeButtonPrice).Select(n => n.Value ?? n.Name).FirstOrDefault()?.Split('±')[0]))
            .FirstOrDefault();
        var sell = Price(MacIds.AspSell);
        var buy = Price(MacIds.AspBuy);
        Assert.That(sell, Is.Not.Null, "Sell price");
        Assert.That(buy, Is.Not.Null, "Buy price");
        Assert.That(buy!.Value, Is.GreaterThanOrEqualTo(sell!.Value), "Buy ≥ Sell (spread)");
    }

    private static async Task MacS06()
    {
        await Click(TradeWatchTab("Positions"));
        var t = await ReadUntil(x => MacPositions(x) is not null);
        var grid = MacPositions(t);
        Assert.That(grid, Is.Not.Null, "the Positions table");
        var headers = Tree.All(grid!).Where(n => n.Role == Role.Button).Select(n => n.Name).ToHashSet();
        Assert.That(headers, Does.Contain("SL").And.Contain("TP"), "column headers");
    }

    private static async Task MacS07()
    {
        await Click(TradeWatchTab("Positions"));
        var t = await Read();
        var rows = MacPositions(t) is { } g ? Tree.All(g).Count(n => n.Role == Role.Row && Tree.Visible(n)) : 0;
        if (rows == 0) Assert.Inconclusive("no open positions on the demo account; nothing to read");
        // A row of the Mac Positions table ends with its own close button (an image button with no id).
        var withClose = Tree.All(MacPositions(t)!).Where(n => n.Role == Role.Row && Tree.Visible(n))
            .Count(r => Tree.All(r).Any(c => c.Role == Role.Button));
        Assert.That(withClose, Is.EqualTo(rows), "a close button in every position row");
    }

    private static Node? MacPositions(Node t) =>
        Tree.ById(t, MacIds.PositionsScroll).Where(Tree.Visible).SelectMany(s => s.Children).FirstOrDefault(c => c.Role == Role.Table);

    private static async Task MacS08()
    {
        var t = await Read();
        var balance = Tree.Money(MacAccount.Line(t, "Balance"));
        var equity = Tree.Money(MacAccount.Line(t, "Equity"));
        var selector = Tree.Money(MacAccount.Balance(t));
        Assert.Multiple(() =>
        {
            Assert.That(balance, Is.Not.Null, "Balance");
            Assert.That(equity, Is.Not.Null, "Equity");
            Assert.That(selector, Is.EqualTo(balance), "the account selector shows the same balance");
        });
    }

    private static async Task MacS09()
    {
        await Click(TradeWatchTab("History"));
        static int Rows(Node t) => Tree.ById(t, MacIds.HistoryScroll).Where(Tree.Visible)
            .Sum(g => Tree.All(g).Count(r => r.Role == Role.Row && Tree.Visible(r)));
        var t = await ReadUntil(t => Rows(t) > 0);
        Assert.That(Rows(t), Is.GreaterThan(0), "visible rows in the History table");
    }

    private static async Task MacS10()
    {
        // The Mac chart trades from its quick-trade panel: Sell and Buy with their prices and the volume above them.
        var t = await Read();
        var sell = Tree.ById(t, MacIds.ChartSell).FirstOrDefault(Tree.Visible);
        var buy = Tree.ById(t, MacIds.ChartBuy).FirstOrDefault(Tree.Visible);
        Assert.That(sell, Is.Not.Null, "a visible chart Sell control");
        Assert.That(buy, Is.Not.Null, "a visible chart Buy control");
        Assert.That(Tree.Money(sell!.Name), Is.GreaterThan(0m), $"price on the chart Sell control: '{sell.Name}'");
        var volume = Tree.ById(t, MacIds.ChartVolume).Where(Tree.Visible)
            .SelectMany(v => Tree.ById(v, MacIds.VolumeField)).Select(n => n.Value).FirstOrDefault();
        Assert.That(Tree.Money(volume), Is.GreaterThan(0m), $"volume on the chart: '{volume}'");
    }

    private static async Task MacS11()
    {
        // The first chart's header: its period as a letter and a number, its own period popover (the Standard column).
        static string? Frame(Node t) =>
            Tree.ById(t, MacIds.FrameLetter).FirstOrDefault(Tree.Visible)?.Value + Tree.ById(t, MacIds.FrameNumber).FirstOrDefault(Tree.Visible)?.Value;
        var start = Frame(await Read());
        var label = MacPeriodLabel(start);
        if (label is null) Assert.Inconclusive($"the chart is on {start}, which the scenario cannot put back (minutes or hours)");
        var (to, toFrame) = start == "h1" ? ("15 minutes", "m15") : ("1 hour", "h1");
        try
        {
            await PickPeriod(to);
            Assert.That(Frame(await ReadUntil(x => Frame(x) == toFrame)), Is.EqualTo(toFrame), "period of the chart");
        }
        finally
        {
            await PickPeriod(label!);
            Assert.That(Frame(await ReadUntil(x => Frame(x) == start)), Is.EqualTo(start), "period restored");
        }

        // The popover stays open after a pick; the period button closes it, as it opened it.
        static bool Popover(Node x) => Tree.ById(x, MacIds.FrameStandardColumn).Any(Tree.Visible);
        static async Task PickPeriod(string name)
        {
            if (!Popover(await Read())) await Click(Id(MacIds.FrameToggle));
            var cell = App.Locator(new Selector(TestId: MacIds.FramePeriodLabel, Name: name, Within: new Selector(TestId: MacIds.FrameStandardColumn)));
            await cell.ExpectVisibleAsync(Scenario.Timeout);
            await Click(cell);
            if (Popover(await ReadUntil(x => !Popover(x), TimeSpan.FromSeconds(1)))) await Click(Id(MacIds.FrameToggle));
            await ReadUntil(x => !Popover(x));
        }
    }

    internal static string? MacPeriodLabel(string? frame) => frame switch
    {
        "m1" => "1 minute",
        ['m', .. var n] when int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out _) => $"{n} minutes",
        "h1" => "1 hour",
        ['h', .. var n] when int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out _) => $"{n} hours",
        _ => null,
    };

    private static async Task MacS12()
    {
        var before = await Luminance();
        await Click(Id(MacIds.SwitchTheme));
        double after = before;
        try
        {
            for (var i = 0; i < 10 && Math.Abs(after - before) < 20; i++)
            {
                await Task.Delay(200);
                after = await Luminance();
            }
            Assert.That(Math.Abs(after - before), Is.GreaterThanOrEqualTo(20), $"mean luminance {before:F0} → {after:F0}");
        }
        finally
        {
            await Click(Id(MacIds.SwitchTheme));
        }
    }

    private static async Task MacS13()
    {
        // Algo on the Mac is native: its cBots segment lists the cBots and offers New, which is not pressed.
        await MacOpenApp("Algo");
        await TradeWatchTab("Positions").ExpectHiddenAsync(Scenario.Timeout);
        var cbots = Segment("cBots", MacIds.AlgoSegments);
        if ((await Read()) is var t && !Tree.ById(t, MacIds.AlgoSegments).Any(s => s.Children.Any(c => c.Name == "cBots" && c.Checked == true)))
            await Click(cbots);
        var after = await ReadUntil(x => Tree.ById(x, MacIds.AlgoNew).Any(Tree.Visible));
        Assert.Multiple(() =>
        {
            Assert.That(Tree.ById(after, MacIds.AlgoSegments).SelectMany(s => s.Children).Any(c => c.Name == "cBots" && c.Checked == true), Is.True, "cBots is the selected segment");
            Assert.That(Tree.ById(after, MacIds.AlgoNew).Any(Tree.Visible), Is.True, "New (a cBot) is offered");
            Assert.That(Tree.ById(after, MacIds.AlgoList).Any(Tree.Visible), Is.True, "the cBots list");
        });
    }

    private static async Task MacS14()
    {
        // A category of All symbols is a row named after its asset class; its disclosure checkbox is its state.
        static bool? Open(Node t) => Tree.ById(t, MacIds.CategoryBox).Where(b => Tree.Visible(b) && b.Children.Any(c => c.Name == Forex))
            .SelectMany(b => Tree.ById(b, MacIds.CategoryToggle)).Select(c => c.Checked).FirstOrDefault();
        await Click(Segment("All symbols"));
        var t = await ReadUntil(x => Open(x) is not null);
        var start = Open(t);
        if (start is null)
            Assert.Fail($"no visible '{Forex}' under All symbols; visible categories: {string.Join(" | ", Tree.ById(t, MacIds.CategoryLabel).Where(Tree.Visible).Select(n => n.Name))}");
        await Safety.ClickCategory(App, Forex);
        try
        {
            Assert.That(Open(await ReadUntil(x => Open(x) == !start)), Is.EqualTo(!start), $"{Forex} flipped");
        }
        finally
        {
            await Safety.ClickCategory(App, Forex);
        }
        Assert.That(Open(await ReadUntil(x => Open(x) == start)), Is.EqualTo(start), $"{Forex} is back");
    }

    private static async Task MacS15()
    {
        // The Mac default of "Show/hide left-side menu" is Cmd+Shift+M (Settings → Hotkeys); a text field with the focus
        // eats it, so the focus goes to the Positions table by a click first. The sidebar is open while its titles show.
        static bool Open(Node t) => Tree.ById(t, MacIds.SidebarTitle).Any(Tree.Visible);
        var start = Open(await Read());
        await Keys.PressOn(App.Locator(new Selector(Role: Role.Table, Within: new Selector(TestId: MacIds.PositionsScroll))), Keys.MacMenu);
        try
        {
            Assert.That(Open(await ReadUntil(t => Open(t) != start)), Is.Not.EqualTo(start), "the hotkey flipped the sidebar");
        }
        finally
        {
            if (Open(await Read()) != start)
                await Keys.Press(App, Keys.MacMenu);
        }
        Assert.That(Open(await ReadUntil(t => Open(t) == start)), Is.EqualTo(start), "the hotkey flipped it back");
    }
}

/// AXIdentifiers of cTrader for Mac 0.1.227 (dumps of the Tart stand, 10 December 2026).
public static class MacIds
{
    public const string AccountSelector = "AccountSelectorControl_RootView";
    public const string SidebarTitle = "MergedMenuItem_HeaderTitle";
    /// The icon of a sidebar app, named by its image: it stays when the sidebar is collapsed.
    public const string SidebarIcon = "MergedMenuItem_RootStackView";
    public static readonly IReadOnlyDictionary<string, string> Icons = new Dictionary<string, string> { ["Trade"] = "IconTrade", ["Algo"] = "IconBot" };
    public const string TradeAppView = "AppController_CTraderAppViewControllerProxy";
    public const string AlgoAppView = "AppController_AutomateAppViewControllerProxy";
    public const string MarketWatchSegments = "MarketWatch_SegmentedControl";
    public const string Search = "MarketWatch_SearchField";
    public const string SearchResultSymbol = "MarketWatchSymbolCell_textField";
    public const string TradeWatchTab = "TradeWatchTabHeader_StackView";
    public const string PositionsScroll = "PositionList_ScrollView";
    public const string HistoryScroll = "HistoricalTradeList_ScrollView";
    public const string ToolbarNewOrder = "NewOrderCommandToolbarMenuItemIdentifier";
    public const string OrderWindowPlace = "CreateOrders_PlaceOrderButton";
    public const string OrderWindowCancel = "CreateOrders_CancelButton";
    public const string AspSell = "AspNewMarketOrder_SellButton";
    public const string AspBuy = "AspNewMarketOrder_BuyButton";
    public const string TradeButtonPrice = "TradeButton_SecondLineLabel";
    public const string BalanceTitle = "BalanceLineElement_TitleLabel";
    public const string BalanceValue = "BalanceLineElement_BottomTextField";
    public const string ChartSell = "ChartQuickTrade_SellButton";
    public const string ChartBuy = "ChartQuickTrade_BuyButton";
    public const string ChartVolume = "ChartQuickTrade_QuantityOrVolumeView";
    public const string VolumeField = "QuantityOrVolume_VolumeTextField";
    public const string FrameLetter = "ChartFrameMenu_BorderlessStyleTypeLabel";
    public const string FrameNumber = "ChartFrameMenu_ChartFrameDurationLabel";
    public const string FrameToggle = "ChartFrameMenu_TogglePopoverButton";
    public const string FrameStandardColumn = "ChartFrameMenuPopoverController_TimeFrameCategoryProxyView";
    public const string FramePeriodLabel = "ChartFrameItemCell_ChartFramePeriodLabel";
    public const string SwitchTheme = "SwitchThemeMergedMenuToolbarItemIdentifier";
    public const string AlgoSegments = "Automate3Menu_MenuTabSegmentedControl";
    public const string AlgoNew = "AutomateTypePanelItem_CreateAutomateTypeButton";
    public const string AlgoList = "AutomateTypePanelItem_FilteredView";
    public const string CategoryBox = "MarketWatchAssetClassCell_BackgroundBox";
    public const string CategoryLabel = "MarketWatchAssetClassCell_HeaderLabel";
    public const string CategoryToggle = "MarketWatchAssetClassCell_DisclosureImageButton";

    /// Controls of the Mac app that place, modify or close orders and positions, move money, or create or stop algos.
    public static readonly IReadOnlySet<string> Forbidden = new HashSet<string>(StringComparer.Ordinal)
    {
        AspSell, AspBuy, ChartSell, ChartBuy, OrderWindowPlace, "NewOrderSectionCell_PlaceOrderButton",
        "NewMarketOrder_SellButton", "NewMarketOrder_BuyButton", "PositionList_ClosePositionsButton",
        "DepositToolbarMenuItemIdentifier", "WithdrawalToolbarMenuItemIdentifier", "RobotChartGroupToolbarMenuItemIdentifier",
        AlgoNew, "AutomateTypePanelItem_StopAllButton", "QuantityOrVolume_VolumeTextField",
    };
}

/// The account selector of cTrader for Mac: a group of texts "login • Demo • 9010137 • € 90 847.83 • 1:10" next to
/// the selector button, all with the description "Trading accounts" and their own values.
public static class MacAccount
{
    /// The parts of the selector's text, split at the bullets; empty when there is no Mac selector in the tree.
    public static IReadOnlyList<string> Parts(Node root)
    {
        var groups = Tree.All(root).Where(g => g.Children.Any(c => c.TestId == MacIds.AccountSelector)).ToList();
        if (groups.Count != 1) return [];
        var text = string.Concat(groups[0].Children.Where(c => c.Role == Role.Text).Select(c => c.Value ?? c.Name));
        return text.Split('•').Select(p => p.Trim()).ToList();
    }

    public static bool Present(Node root) => Tree.ById(root, MacIds.AccountSelector).Any();

    /// "Demo"; null when the parts do not read as login, type, number, balance.
    public static string? Type(Node root) => Parts(root) is { Count: >= 4 } p ? p[1] : null;

    public static string? Number(Node root) => Parts(root) is { Count: >= 4 } p ? p[2] : null;

    public static string? Balance(Node root) => Parts(root) is { Count: >= 4 } p ? p[3] : null;

    /// The value of a balance-line item ("Balance", "Equity"): the title and its value are siblings.
    public static string? Line(Node root, string title) =>
        Tree.All(root).Where(g => g.Children.Any(c => c.TestId == MacIds.BalanceTitle && (c.Value ?? c.Name) == title))
            .SelectMany(g => g.Children).Where(c => c.TestId == MacIds.BalanceValue).Select(c => c.Value ?? c.Name).FirstOrDefault();
}
