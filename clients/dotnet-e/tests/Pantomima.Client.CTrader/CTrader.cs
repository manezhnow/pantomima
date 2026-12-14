using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Pantomima.Client.NUnit;
using Pantomima.Model;

namespace Pantomima.Client.CTrader;

/// One driver and one attached cTrader for the whole run. Before any scenario it checks that the
/// account in the top-right selector is the pinned demo account (<see cref="AccountGuard"/>); on anything
/// else every scenario fails and nothing is clicked.
[SetUpFixture]
public sealed class CTrader
{
    public static Desktop Desktop { get; private set; } = null!;
    public static App App { get; private set; } = null!;
    public static Recorder Recorder { get; } = new();

    /// The demo account the run was checked on in the set-up (type and number); the pin it matched.
    public static AccountSeen Account { get; private set; } = new(null, null);

    [OneTimeSetUp]
    public async Task Attach()
    {
        if (Environment.GetEnvironmentVariable("PANTOMIMA_CTRADER") != "1")
            Assert.Ignore("PANTOMIMA_CTRADER=1 is not set: the cTrader scenarios run only against a live cTrader on a demo account");

        Desktop = await Desktop.LaunchAsync(new DriverOptions { Path = Required("PANTOMIMA_DRIVER") });
        // Every client call inside a scenario becomes an Allure step (outside a test it records nothing).
        Desktop.Observer = new AllureSteps();
        App = await Desktop.AttachAsync(Pid());

        var tree = (await App.SnapshotAsync()).Tree;
        Account = AccountGuard.Read(tree);
        Recorder.Meta["accountType"] = Account.Type;
        Recorder.Meta["account"] = AccountSeen.Mask(Account.Number);
        Recorder.Meta["driver"] = $"{Desktop.Driver.Name} {Desktop.Driver.Version} ({Desktop.Driver.Stack})";
        if (AccountGuard.Refusal(Account, AccountGuard.PinFromEnvironment()) is { } refusal)
        {
            Safety.Armed = false;
            Assert.Fail($"{refusal}: nothing is clicked. A stand left on its login window: run.ps1 -Restart (docs/ctrader-stand.md)");
        }
        Safety.Verified();

        if (OperatingSystem.IsMacOS())
        {
            await StartInTradeOnMac();
            return;
        }

        // cTrader reopens the app it was closed in (Algo, Copy...). The scenarios start in Trade.
        await Safety.Click(App.GetByTestId(Ids.TradeTab), TimeSpan.FromSeconds(10));
        await App.GetByTestId(Ids.PositionsTab).ExpectVisibleAsync(TimeSpan.FromSeconds(15));

        // Market Watch and the theme button live in the open sidebar (5.12); open it if the user left it closed.
        var toggle = Tree.Text((await App.SnapshotAsync()).Tree, Ids.SidebarToggle);
        Recorder.Meta["sidebarAtStart"] = toggle;
        if (toggle == Ids.SidebarClosed)
        {
            await Safety.Click(App.GetByTestId(Ids.SidebarToggle));
            await App.GetByTestId(Ids.MarketWatchScroll).ExpectVisibleAsync(TimeSpan.FromSeconds(5));
        }
    }

    /// cTrader for Mac: Trade with its sidebar open (its app titles show), Watchlists and Positions.
    private static async Task StartInTradeOnMac()
    {
        Recorder.Meta["sidebarAtStart"] = GateScenarios.MacOpen((await App.SnapshotAsync()).Tree) ? "open" : "collapsed";
        await GateScenarios.MacOpenApp("Trade");
        await Safety.Click(App.Locator(new Selector(TestId: MacIds.TradeWatchTab, Name: "Positions")), TimeSpan.FromSeconds(15));
    }

    [OneTimeTearDown]
    public async Task Detach()
    {
        Recorder.Write(Environment.GetEnvironmentVariable("PANTOMIMA_CTRADER_OUT") ?? TestContext.CurrentContext.WorkDirectory);
        if (Desktop is not null) await Desktop.DisposeAsync();
    }

    /// The stand's cTrader: PANTOMIMA_CTRADER_PID, else the instance of the stand's profile (its window is titled
    /// "Pantomima - ..."), else the only cTrader. A person's own cTrader next to the stand is never picked by guess.
    private static int Pid()
    {
        if (Environment.GetEnvironmentVariable("PANTOMIMA_CTRADER_PID") is { Length: > 0 } s)
            return int.Parse(s, CultureInfo.InvariantCulture);
        if (OperatingSystem.IsMacOS())
        {
            // cTrader for Mac runs as cTrader.Mac; a stand VM has one.
            var mac = Process.GetProcessesByName("cTrader.Mac");
            return mac.Length == 1 ? mac[0].Id : throw new InvalidOperationException($"{mac.Length} processes named cTrader.Mac; set PANTOMIMA_CTRADER_PID");
        }
        var found = Process.GetProcessesByName("cTrader");
        var stand = found.Where(p => p.MainWindowTitle.StartsWith(StandProfile + " - ", StringComparison.Ordinal)).ToList();
        if (stand.Count == 1) return stand[0].Id;
        return found.Length == 1 && stand.Count == 0
            ? found[0].Id
            : throw new InvalidOperationException($"{found.Length} processes named cTrader, {stand.Count} of the profile {StandProfile}; set PANTOMIMA_CTRADER_PID (run.ps1 does)");
    }

    /// The cTrader profile of the stand (start-ctrader.ps1, docs/ctrader-stand.md).
    public const string StandProfile = "Pantomima";

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } v
            ? v
            : throw new InvalidOperationException($"{name} is not set (PANTOMIMA_CTRADER=1 requires it)");
}

/// The UI-test path (ADR 0009): like a user, every click is a real pointer click and every text and key goes in
/// through the keyboard (SendInput, CGEvent). Before a click the engine checks that the target is what is under the
/// point (rule 16), after it that a toggle flipped or an item got selected; the scenario reads back the rest.
/// Invoke and the other accessibility patterns are the agent's path (MCP, scripts/e/ctrader-mcp-gate.py).
///
/// Read-only by construction: the scenarios click only through <see cref="Click"/>, which refuses every
/// control that can open, change or close a trade, and every click and key happens only on the pinned demo
/// account: checked in the set-up and again whenever the last check is older than <see cref="Recheck"/>.
public static class Safety
{
    internal static bool Armed { get; set; } = true;

    /// How old an account check may be before a click or a key reads the account again. cTrader can change the
    /// active account under a run (a person, a reconnect, a scenario that opened the selector), so the set-up
    /// check alone is not enough; a fresh snapshot before every click would add about a second to each.
    public static readonly TimeSpan Recheck = TimeSpan.FromSeconds(20);

    private static long _verifiedAt = long.MinValue;

    internal static void Verified() => Interlocked.Exchange(ref _verifiedAt, Environment.TickCount64);

    /// Fails the test unless the active account is the pinned demo account, read no longer than
    /// <paramref name="maxAge"/> ago. Code that trades on the demo account calls it with <see cref="TimeSpan.Zero"/>
    /// right before the order. On a refusal the suite disarms: no later click or key goes out either.
    public static async Task RequireDemoAsync(TimeSpan maxAge)
    {
        if (!Armed) Assert.Fail("not on the pinned demo account: no clicks");
        var last = Interlocked.Read(ref _verifiedAt);
        if (last != long.MinValue && Environment.TickCount64 - last <= (long)maxAge.TotalMilliseconds) return;
        AccountSeen seen;
        using (AllureSteps.Mute())
            seen = AccountGuard.Read((await CTrader.App.SnapshotAsync()).Tree);
        if (AccountGuard.Refusal(seen, AccountGuard.PinFromEnvironment()) is { } refusal)
        {
            Armed = false;
            Assert.Fail($"{refusal}: the account changed during the run, every later click is refused");
        }
        Verified();
    }

    /// AutomationIds that place, modify or close orders and positions. A click on any of them is a bug in a scenario.
    public static readonly IReadOnlySet<string> Forbidden = new HashSet<string>(StringComparer.Ordinal)
    {
        "SellButton_AId", "BuyButton_AId", "SellLimitButton_AId", "BuyLimitButton_AId",
        "ClosePositionButton_AId", "CloseAllPositionsButton_AId", "TradeWatch_CloseAll_CloseAllButton__Button_ButtonContent_AId",
        "ReversePositionButton_AId", "DoublePositionButton_AId", "CancelPendingOrderButton_AId",
        "TradeWatchModifyOrderOrPosition_AId", "PendingOrder_AId", "PlaceOrderButton_AId", "CreateOrderButton_AId",
        "ChartAddBotButton_AId", "AlgoApplicationCreateAlgoButton_AId", "Apps_Automate2App_AutomateMenu__Button_AlgoMainWindowStopAll_AId",
    };

    /// Controls that change the active account. Never clicked by a scenario.
    public static readonly IReadOnlySet<string> AccountControls = new HashSet<string>(StringComparer.Ordinal)
    {
        Ids.AccountSelector, Ids.AccountType, Ids.AccountNumber, Ids.AccountDetails, "AccountType_AId", MacIds.AccountSelector,
    };

    public static async Task<ActionResult> Click(Locator locator, TimeSpan? timeout = null)
    {
        Allow(locator);
        await RequireDemoAsync(Recheck);
        return await locator.ClickAsync(ClickVia.Pointer, timeout ?? Scenario.Timeout);
    }

    /// Fails the test unless a click on the locator is harmless: by AutomationId, not on the deny-list, not the account selector.
    internal static void Allow(Locator locator)
    {
        if (Refusal(locator.Selector) is { } why) Assert.Fail($"{locator}: {why}");
    }

    /// The window close button: the main window and the order window share this AutomationId, so a click on it
    /// is allowed only inside a named window (`within`), never on its own (it closed cTrader once, S26).
    public const string CloseButton = "TitleBar_CloseButton_AId";

    /// Why a click on <paramref name="selector"/> is not harmless, or null when it is. The target is known by its own
    /// id or (cTrader for Mac: segments, a table) by the id of a control it is within; every id on that chain is checked.
    public static string? Refusal(Selector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        var ids = Chain(selector).Select(x => x.TestId).OfType<string>().ToList();
        if (ids.Count == 0)
            return "scenarios click only by AutomationId, so the deny-list can see the target";
        if (ids.Any(i => Forbidden.Contains(i) || MacIds.Forbidden.Contains(i)))
            return "this control trades; the cTrader scenarios are read-only";
        // The account selector opens the list of every account of the login, Live ones included: one click there
        // and the next one can switch the run onto a real account.
        if (ids.Any(AccountControls.Contains))
            return "the account selector is off limits; the stand stays on its pinned demo account";
        if (selector.TestId == CloseButton && selector.Within is null)
            return "close button only inside a named window";
        return null;
    }

    private static IEnumerable<Selector> Chain(Selector s)
    {
        for (Selector? x = s; x is not null; x = x.Within) yield return x;
    }

    /// Types into a field as a user does: a pointer click into it, Control+A, then the text through the keyboard (or
    /// Backspace for an empty value). Only by AutomationId, never into a control that trades or picks the account (an
    /// order's volume or price is a trade in the making). The caller reads the field back.
    public static async Task<ActionResult> Fill(Locator locator, string value, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (locator.Selector.TestId is not { } id || Forbidden.Contains(id) || MacIds.Forbidden.Contains(id) || AccountControls.Contains(id) || id == Ids.Volume)
            Assert.Fail($"{locator}: not a harmless text field");
        await Keys.ClickToFocus(locator, timeout);
        await Keys.Press(CTrader.App, Keys.SelectAll);
        return value.Length == 0 ? await Keys.Press(CTrader.App, "Backspace") : await CTrader.App.TypeAsync(value);
    }

    /// Market Watch category headers share one AutomationId (the expander's toggle), so a header is clicked by that id
    /// and its exact name, and only for these names (the asset classes of All symbols on the demo broker).
    public static readonly IReadOnlySet<string> Categories = new HashSet<string>(StringComparer.Ordinal)
    {
        "Forex (Spot)", "Metals (Spot)", "Oil (Spot)", "Cryptocurrencies",
    };

    public static async Task<ActionResult> ClickCategory(App app, string name)
    {
        await RequireDemoAsync(Recheck);
        if (!Categories.Contains(name)) Assert.Fail($"'{name}' is not a Market Watch category");
        if (OperatingSystem.IsMacOS())
            return await app.Locator(new Selector(TestId: MacIds.CategoryToggle,
                Within: new Selector(TestId: MacIds.CategoryBox, Has: new Selector(Name: name)))).ClickAsync(ClickVia.Pointer, Scenario.Timeout);
        return await app.Locator(new Selector(TestId: Ids.CategoryToggle, Name: name)).ClickAsync(ClickVia.Pointer, Scenario.Timeout);
    }
}

/// Reads values out of a snapshot: the client has no text read yet, so a scenario reads the tree (G9).
public static class Tree
{
    public static IEnumerable<Node> All(Node n)
    {
        yield return n;
        foreach (var c in n.Children)
            foreach (var d in All(c))
                yield return d;
    }

    public static IEnumerable<Node> ById(Node root, string testId) => All(root).Where(n => n.TestId == testId);

    /// On screen: cTrader keeps hidden copies of charts and tabs in the raw view (offscreen, empty bounds).
    public static bool Visible(Node n) => n.Offscreen != true && n.Bounds is { IsEmpty: false };

    /// The one visible node with this id; fails with how many there were.
    public static Node VisibleById(Node root, string testId)
    {
        var all = ById(root, testId).ToList();
        var shown = all.Where(Visible).ToList();
        if (shown.Count != 1) Assert.Fail($"{testId}: {shown.Count} visible of {all.Count} in the tree");
        return shown[0];
    }

    /// The account type in the top-right selector. With allowautomation=true its name also carries the bullet that
    /// follows it on screen ("Demo •"), so the type is the text before the bullet.
    public static string? AccountType(Node root) => Text(root, Ids.AccountType)?.Split('•')[0].Trim();

    /// Name, else value, of the first node with this id.
    public static string? Text(Node root, string testId) =>
        ById(root, testId).Select(n => n.Name ?? n.Value).FirstOrDefault(t => t is not null);

    /// The value next to a label in the balance line ("Balance" → "€ 10 027.47"): labels and values are siblings in order.
    public static string? BalanceValue(Node root, string label)
    {
        var flat = All(root).ToList();
        var i = flat.FindIndex(n => n.TestId == Ids.BalanceLabel && n.Name == label);
        if (i < 0) return null;
        return flat.Skip(i + 1).FirstOrDefault(n => n.TestId == Ids.BalanceValue)?.Name;
    }

    /// "€ 10 027.47", "$1,234.50", "-12.3" → a number; null when the text has no number.
    public static decimal? Money(string? text)
    {
        if (text is null) return null;
        var digits = new string(text.Where(c => char.IsDigit(c) || c is '.' or '-' or ',').ToArray()).Replace(",", "", StringComparison.Ordinal);
        return decimal.TryParse(digits, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}

/// AutomationIds from the cTrader 5.10 dump (docs/probes/algo/windows/00-trade.txt).
public static class Ids
{
    public const string AccountType = "CTraderAccountTypeTextBlock_AId";
    public const string AccountNumber = "CTraderAccountNumberTextBlock_AId";
    public const string AccountDetails = "CTraderAccountDetailsTextBlock_AId";
    public const string AccountSelector = "CTraderAccountSelectorButton_AId";
    public const string TradeTab = "TradeTab_AId";
    public const string AlgoTab = "AlgoTab_AId";
    public const string CBotsTab = "Apps_Automate2App_AutomateMenu__TabRadioButton_CBotsTab_AId";
    public const string AlgoSearch = "AlgoApplicationSearchField_AId";
    public const string AddInstance = "Apps_Automate2App_AutomateMenu__TextBlock_AlgoMainWindowAddInstance_AId";
    public const string Watchlists = "MarketWatchWatchlistTab_AId";
    public const string AllSymbols = "MarketWatchAllSymbolsTab_AId";
    public const string Search = "MarketWatchSearchTextBox_AId";
    public const string MarketWatchScroll = "MarketWatchScrollViewer_AId";
    public const string CreateWatchlist = "CreateNewWatchlist_AId";
    public const string NewOrder = "CreateNewMarketOrderButton_AId";
    public const string Sell = "SellButton_AId";
    public const string Buy = "BuyButton_AId";
    public const string SellLimit = "SellLimitButton_AId";
    public const string BuyLimit = "BuyLimitButton_AId";
    public const string QuickTradePrice = "Charts_QuickTrade_ChartQuickTradeButtonsStyles__TextBlock_QuickTradeViewModel_AId";
    public const string Volume = "QuantityOrVolumeTextBox_AId";
    public const string PositionsTab = "PositionsTab_AId";
    public const string PositionsGrid = "PositionListDataGrid_AId";
    public const string ClosePosition = "ClosePositionButton_AId";
    public const string TabCount = "Resources_CTraderDictionary__TextBlock_Number_AId";
    public const string HistoryTab = "HistoryTab_AId";
    public const string HistoryGrid = "DealListDataGrid_AId";
    /// The symbol name in a row of the Market Watch search results and of All symbols (MergedMenuFinderSymbolView).
    public const string FinderSymbolName = "FinderSymbolViewSymbolName_AId";
    /// The header of a Market Watch category or watchlist (the toggle of its Expander), named after it.
    public const string CategoryToggle = "WatchlistToggleButton_AId";
    public const string Timeframe = "TimeframeSelectorButton_AId";
    public const string TimeframeOption = "TimeframeButton_AId";
    /// 5.12: the period list a chart's own button opens; its items are ChangeFrameButton named "15 minutes", "6 hours"...
    public const string TimeframeList = "StandartTimeframe_AId";
    public const string TimeframeChoice = "ChangeFrameButton";
    public const string TimeframeLetter = "LetterChartFrame_AId";
    public const string TimeframeNumber = "NumericChartFrame_AId";
    public const string SymbolName = "SymbolSelectorControlTextBlock_AId";
    public const string ChartContainer = "cTrader.ViewModels.Charts.Detached.Container.ChartContainerViewModel";
    public const string SwitchTheme = "SwitchThemeButton_AId";
    public const string Hamburger = "HamburgerMenuButton_AId";
    /// 5.12: the left sidebar holds Market Watch and the theme button; Name is "Collapse sidebar" when it is open.
    public const string SidebarToggle = "MainWindow_TitleBar_SidebarToggle_AId";
    public const string SidebarOpen = "Collapse sidebar";
    public const string SidebarClosed = "Expand sidebar";
    public const string WebRoot = "RootWebArea";
    public const string MenuControl = "MenuControl_AId";
    public const string BalanceLabel = "TradeWatch_BalanceLine_BalanceLineElementResources__TextBlockWithAutomationPeerSupport_Label_AId";
    public const string BalanceValue = "TradeWatch_BalanceLine_BalanceLineTextElement__TextBlockWithAutomationPeerSupport_Value_AId";
}

/// Per scenario: time, pass or fail with the reason, whether the foreground window changed (G7).
public sealed class Recorder
{
    private readonly List<Dictionary<string, object?>> _rows = [];
    public Dictionary<string, object?> Meta { get; } = new();

    public void Add(Dictionary<string, object?> row)
    {
        lock (_rows) _rows.Add(row);
    }

    public void Write(string dir)
    {
        Directory.CreateDirectory(dir);
        Meta["finishedUtc"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        Meta["machine"] = Environment.MachineName;
        var path = Path.Combine(dir, "ctrader-results.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { meta = Meta, scenarios = _rows }, Json));
        TestContext.Progress.WriteLine($"results: {path}");
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
}
