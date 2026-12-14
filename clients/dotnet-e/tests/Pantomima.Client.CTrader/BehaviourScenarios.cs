using System.Diagnostics;
using System.Globalization;
using Pantomima.Model;

namespace Pantomima.Client.CTrader;

/// S16–S29 of BEHAVIOURS.md: one class of engine behaviour per scenario, on the live cTrader, read-only and
/// demo-only like the gate (the same <see cref="Safety"/>, the same demo check before any click). Each scenario
/// puts back what it changed. S30, the one that trades, is <see cref="TradeScenarios"/>.
[TestFixture]
[Category("ctrader")]
[NonParallelizable]
public sealed class BehaviourScenarios : Scenario
{
    /// S16–S29 read Windows AutomationIds; their macOS twins are not written (the gate needs S01–S15 only).
    [OneTimeSetUp]
    public void WindowsOnly()
    {
        if (OperatingSystem.IsMacOS()) Assert.Ignore("S16–S29 use cTrader's Windows ids; the macOS gate is S01–S15 (GateScenarios.Mac.cs)");
    }

    [TearDown]
    public async Task BackToTrade()
    {
        if (!Safety.Armed || App is null) return;
        try
        {
            await BackToTradeAsync();
        }
        catch (PantomimaException e)
        {
            TestContext.Progress.WriteLine($"teardown: {e.Kind}: {e.Message}");
        }
    }

    [Test, Order(16)]
    public Task S16_Ambiguous_click_is_a_strict_error_and_clicks_nothing() => Run("S16", "strict: a click that matches two charts' period buttons", async () =>
    {
        // Two charts, each with its own period button: without within the selector names both.
        var t = await Read();
        var shown = Tree.ById(t, Ids.Timeframe).Count(Tree.Visible);
        if (shown < 2) Assert.Inconclusive($"{shown} visible period buttons; the scenario needs two charts in the workspace");
        var e = Assert.CatchAsync<PantomimaException>(() => Click(Id(Ids.Timeframe)));
        Assert.Multiple(() =>
        {
            Assert.That(e!.Kind, Is.EqualTo(ErrorKind.Strict), e.Message);
            Assert.That(e.Candidates, Has.Count.GreaterThanOrEqualTo(2), "the error lists the candidates");
        });
        // Nothing was clicked: no period list opened and no period button turned on.
        var after = await Read();
        Assert.Multiple(() =>
        {
            Assert.That(Tree.ById(after, Ids.TimeframeList).Any(Tree.Visible), Is.False, "the period list stayed closed");
            Assert.That(Tree.ById(after, Ids.Timeframe).Count(n => n.Checked == true), Is.EqualTo(Tree.ById(t, Ids.Timeframe).Count(n => n.Checked == true)), "no period button changed");
        });
        Note("candidates", e!.Candidates!.Count);
    });

    [Test, Order(17)]
    public Task S17_Expect_times_out_on_time_and_says_what_it_saw() => Run("S17", "timeout: expect visible on a control that does not exist", async () =>
    {
        var sw = Stopwatch.StartNew();
        var e = Assert.CatchAsync<PantomimaException>(() => Id(BehaviourIds.Missing).ExpectVisibleAsync(TimeSpan.FromMilliseconds(750)));
        sw.Stop();
        Assert.Multiple(() =>
        {
            Assert.That(e!.Kind, Is.EqualTo(ErrorKind.Timeout), e.Message);
            Assert.That(sw.Elapsed, Is.InRange(TimeSpan.FromMilliseconds(700), TimeSpan.FromSeconds(2)), "the timeout is kept");
            Assert.That(e.Last, Is.Not.Null, "the error says what the engine last saw");
            Assert.That(e.Last!.Matches, Is.Zero);
        });
        Note("timeoutReturnMs", Math.Round(sw.Elapsed.TotalMilliseconds));
    });

    [Test, Order(18)]
    public Task S18_Cancelled_wait_stops_and_the_driver_answers_next() => Run("S18", "cancel: a 30 s expect cancelled after 300 ms", async () =>
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var sw = Stopwatch.StartNew();
        Assert.CatchAsync<OperationCanceledException>(() => Id(BehaviourIds.Missing).ExpectVisibleAsync(TimeSpan.FromSeconds(30), cts.Token));
        var cancelled = sw.Elapsed;
        sw.Restart();
        var count = await Id(Ids.TradeTab).CountAsync();
        var next = sw.Elapsed;
        Note("cancelReturnMs", Math.Round(cancelled.TotalMilliseconds));
        Note("nextCallMs", Math.Round(next.TotalMilliseconds));
        Assert.Multiple(() =>
        {
            Assert.That(cancelled, Is.LessThan(TimeSpan.FromSeconds(1.5)), "the call returns when the token fires");
            Assert.That(count, Is.GreaterThanOrEqualTo(1), "the driver is alive");
            Assert.That(next, Is.LessThan(TimeSpan.FromSeconds(3)), "the next call is not held behind the cancelled wait");
        });
    });

    [Test, Order(19)]
    public Task S19_Type_key_by_key_then_select_all_and_delete() => Run("S19", "keyboard: type into the search, then Control+A and Backspace", async () =>
    {
        static int Hits(Node t) => Tree.ById(t, Ids.FinderSymbolName).Count(n => Tree.Visible(n) && n.Name == "GBPJPY");
        var search = Id(Ids.Search);
        try
        {
            await Type(search, "gbpjpy");
            var t = await ReadUntil(x => Hits(x) > 0);
            var value = Tree.VisibleById(t, Ids.Search).Value;
            Assert.That(value, Is.EqualTo("gbpjpy").IgnoreCase, "the field holds what was typed");
            Assert.That(Hits(t), Is.GreaterThan(0), "a GBPJPY row in the results");
            // One click into the field, then both chords: a click between them would drop the selection, and
            // Backspace would delete one letter instead of the text.
            await Keys.PressOn(search, "Control+A");
            await Keys.Press(App, "Backspace");
            await search.ExpectTextAsync("", Timeout);
        }
        finally
        {
            await Fill(search, "");
        }
    });

    [Test, Order(20)]
    public Task S20_Search_with_no_result_shows_no_rows() => Run("S20", "empty result: a search that finds nothing", async () =>
    {
        var search = Id(Ids.Search);
        // A search that finds nothing leaves the search list shown with recycled rows that keep their bounds and
        // report IsOffscreen=false (only the collapsed groups around them say offscreen; fact
        // win.wpf.collapsed-stale-bounds), so by bounds they look visible and their count says nothing. What can be
        // told is that no row carries the query; S03 is the other half (a real query adds its rows).
        static int Shown(Node t) => Tree.ById(t, Ids.FinderSymbolName).Count(Tree.Visible);
        var before = Shown(await Read());
        try
        {
            await Fill(search, "QQZZXX9");
            await search.ExpectTextAsync("QQZZXX9", Timeout);
            var t = await Read();
            Note("rowsBefore", before);
            Note("rowsAfter", Shown(t));
            Assert.That(Tree.ById(t, Ids.FinderSymbolName).Any(n => n.Name?.Contains("QQZZXX9", StringComparison.Ordinal) == true), Is.False, "no row named like the query");
        }
        finally
        {
            await Fill(search, "");
        }
        await search.ExpectTextAsync("", Timeout);
    });

    [Test, Order(21)]
    public Task S21_Same_control_in_every_chart_is_reached_through_its_chart() => Run("S21", "within + has: Sell and Buy of each chart, the chart picked by its symbol", async () =>
    {
        var symbols = ChartSymbols(await Read());
        if (symbols.Count < 2) Assert.Inconclusive($"{symbols.Count} charts; the scenario needs two");
        var prices = new Dictionary<string, decimal>();
        foreach (var symbol in symbols)
        {
            var chart = Chart(symbol);
            // One visible match each, or the engine says strict.
            await chart.GetByTestId(Ids.Sell).ExpectVisibleAsync(Timeout);
            await chart.GetByTestId(Ids.Buy).ExpectVisibleAsync(Timeout);
            var sell = Price(await Read(), symbol, Ids.Sell);
            Assert.That(sell, Is.Not.Null, $"Sell of {symbol}");
            prices[symbol] = sell!.Value;
        }
        Assert.That(prices.Values.Distinct().Count(), Is.EqualTo(prices.Count), $"each chart has its own price: {string.Join(", ", prices.Select(p => $"{p.Key} {p.Value}"))}");
        Note("charts", string.Join(" ", symbols));
    });

    [Test, Order(22)]
    public Task S22_Live_price_changes() => Run("S22", "live data: wait for the next tick of a chart's price", async () =>
    {
        var symbol = ChartSymbols(await Read()).FirstOrDefault();
        Assert.That(symbol, Is.Not.Null, "a chart");
        var first = Price(await Read(), symbol!, Ids.Sell);
        Assert.That(first, Is.Not.Null, $"Sell of {symbol}");
        var sw = Stopwatch.StartNew();
        var t = await ReadUntil(x => Price(x, symbol!, Ids.Sell) is { } p && p != first, TimeSpan.FromSeconds(30));
        var next = Price(t, symbol!, Ids.Sell);
        if (next == first) Assert.Inconclusive($"{symbol} did not tick in 30 s (market closed?)");
        Note("firstTickSeconds", Math.Round(sw.Elapsed.TotalSeconds, 2));
        Note("tick", $"{symbol} {first} → {next}");
    });

    [Test, Order(23)]
    public Task S23_Popup_window_opens_reads_and_closes() => Run("S23", "popup: a chart's symbol list opens, is read and closes", async () =>
    {
        var symbol = ChartSymbols(await Read()).FirstOrDefault();
        Assert.That(symbol, Is.Not.Null, "a chart");
        var button = Chart(symbol!).GetByTestId(BehaviourIds.SymbolButton);
        // The button's Toggle turns it on without opening the list (silent no-op), so the pointer.
        await Click(button);
        Locator? expanded = null;
        try
        {
            await Id(BehaviourIds.SymbolPopupSearch).ExpectVisibleAsync(Timeout);
            var t = await ReadUntil(x => Tree.ById(x, BehaviourIds.PopupSymbol).Any(Tree.Visible) || Tree.ById(x, BehaviourIds.PopupGroup).Any(Tree.Visible));
            // The list keeps its groups as the user left them; when they are all folded, the first one is opened
            // for the read and folded again afterwards.
            if (!Tree.ById(t, BehaviourIds.PopupSymbol).Any(Tree.Visible)
                && Tree.ById(t, BehaviourIds.PopupGroup).FirstOrDefault(Tree.Visible)?.Name is { } group)
            {
                expanded = Id(BehaviourIds.PopupGroup, group);
                await Click(expanded);
            }
            t = await ReadUntil(x => Tree.ById(x, BehaviourIds.PopupSymbol).Count(Tree.Visible) >= 3);
            var names = Tree.ById(t, BehaviourIds.PopupSymbol).Where(Tree.Visible).Select(n => n.Name).ToList();
            Assert.That(names, Has.Count.GreaterThanOrEqualTo(3), "symbols in the popup");
            Assert.That(names, Does.Contain(symbol), "the chart's own symbol is in its list");
            Note("popupSymbols", names.Count);
        }
        finally
        {
            if (expanded is not null) await Click(expanded);
            await Keys.PressOn(Id(BehaviourIds.SymbolPopupSearch), "Escape");
            if (!await Gone(BehaviourIds.SymbolPopupSearch)) await Click(button);
        }
        Assert.That(await Gone(BehaviourIds.SymbolPopupSearch), Is.True, "the popup closed");
        Assert.That(Checked(await Read(), symbol!, BehaviourIds.SymbolButton), Is.Not.True, "the symbol button is off again");
    });

    [Test, Order(24)]
    public Task S24_Focus_refused_is_reported_and_a_click_gives_it() => Run("S24", "focus: SetFocus refused on the Watchlists tab fails at once naming it; a click gives the search field the focus; the Positions tab takes it by SetFocus", async () =>
    {
        // cTrader 5.12: the Watchlists tab refuses UIA SetFocus (InvalidOperation), the search field and the
        // Positions tab accept it.
        var search = Id(Ids.Search);
        var watch = Stopwatch.StartNew();
        var refused = Assert.ThrowsAsync<PantomimaException>(async () => await Focus(Id(Ids.Watchlists)));
        Note("focusRefusedMs", watch.ElapsedMilliseconds);
        Note("focusRefused", refused!.Message);
        Assert.Multiple(() =>
        {
            Assert.That(refused.Kind, Is.EqualTo(ErrorKind.NotActionable), "a refusal, not a timeout");
            Assert.That(watch.Elapsed, Is.LessThan(Timeout), "refused at once, not after the whole timeout");
        });
        await Click(search);
        var t = await ReadUntil(x => Tree.ById(x, Ids.Search).Any(n => Tree.Visible(n) && n.Focused == true));
        Assert.That(Tree.ById(t, Ids.Search).Any(n => Tree.Visible(n) && n.Focused == true), Is.True, "the click gave the search field the focus");
        await Focus(Id(Ids.PositionsTab));
        t = await ReadUntil(x => !Tree.ById(x, Ids.Search).Any(n => n.Focused == true));
        Assert.That(Tree.ById(t, Ids.Search).Any(n => n.Focused == true), Is.False, "the focus left the search field");
        Assert.That(Tree.All(t).Count(n => n.Focused == true), Is.LessThanOrEqualTo(1), "one focused element");
    });

    [Test, Order(25)]
    public Task S25_Row_count_includes_rows_the_grid_has_not_realized() => Run("S25", "virtualized: count rows by the grids' own counts", async () =>
    {
        await Click(Id(Ids.HistoryTab));
        static int Rows(Node t) => Tree.ById(t, Ids.HistoryGrid).Where(Tree.Visible).Sum(g => Tree.All(g).Count(r => r.Role == Role.Row));
        var t = await ReadUntil(x => Rows(x) > 0);
        var realized = Tree.All(t).Count(n => n.Role == Role.Row);
        var count = await App.GetByRole(Role.Row).CountAsync();
        Note("realizedRows", realized);
        Note("countedRows", count);
        Assert.Multiple(() =>
        {
            Assert.That(Rows(t), Is.GreaterThan(0), "History has rows");
            Assert.That(count, Is.GreaterThanOrEqualTo(realized), "count is never below the rows in the tree");
        });
    });

    [Test, Order(26)]
    public Task S26_Modal_form_control_enables_another() => Run("S26", "modal form: in the order window Stop loss enables its field (nothing placed)", async () =>
    {
        await Click(Id(Ids.NewOrder));
        var window = OrderWindow;
        var stopLoss = window.GetByTestId(BehaviourIds.StopLoss);
        try
        {
            await window.GetByTestId(BehaviourIds.PlaceOrder).ExpectVisibleAsync(Timeout);
            var t = await Read();
            var start = StopLossOn(t);
            Assert.That(start, Is.False, "Stop loss starts off");
            Assert.That(StopLossFieldEnabled(t), Is.False, "its field starts disabled");
            await Click(stopLoss);
            t = await ReadUntil(x => StopLossOn(x) == true && StopLossFieldEnabled(x) == true);
            Assert.That((StopLossOn(t), StopLossFieldEnabled(t)), Is.EqualTo((true, true)), "Stop loss on enables its field");
            await Click(stopLoss);
            t = await ReadUntil(x => StopLossOn(x) == false && StopLossFieldEnabled(x) == false);
            Assert.That((StopLossOn(t), StopLossFieldEnabled(t)), Is.EqualTo((false, false)), "Stop loss off disables it again");
        }
        finally
        {
            if (StopLossOn(await Read()) == true) await Click(stopLoss);
            await Keys.Press(App, "Escape"); // the order window has the focus since the clicks on its SL box
            if (OrderWindowOpen(await ReadUntil(x => !OrderWindowOpen(x))))
                await Click(window.GetByTestId(BehaviourIds.WindowClose)); // its Invoke closes nothing
        }
        Assert.That(OrderWindowOpen(await ReadUntil(x => !OrderWindowOpen(x))), Is.False, "the order window closed");
    });

    /// The Stop loss checkbox of the open order window.
    private static bool? StopLossOn(Node t) =>
        Tree.ById(t, BehaviourIds.StopLoss).Where(Tree.Visible).Select(n => (bool?)(n.Checked ?? false)).FirstOrDefault();

    /// The first input field after the Stop loss checkbox (its pips) in document order: whether it takes input.
    private static bool? StopLossFieldEnabled(Node t)
    {
        var flat = Tree.All(t).ToList();
        var i = flat.FindIndex(n => n.TestId == BehaviourIds.StopLoss && Tree.Visible(n));
        if (i < 0) return null;
        return flat.Skip(i + 1).FirstOrDefault(n => n.TestId == BehaviourIds.Spinner)?.Enabled ?? true;
    }

    [Test, Order(27)]
    public Task S27_Snapshot_with_depth_and_node_budget() => Run("S27", "partial read: snapshot with depth and maxNodes against the full tree", async () =>
    {
        var full = await App.SnapshotAsync();
        var part = await App.SnapshotAsync(depth: 6, maxNodes: 300);
        Note("fullNodes", full.NodeCount);
        Note("fullMs", Math.Round(full.ElapsedMs));
        Note("partNodes", part.NodeCount);
        Note("partMs", Math.Round(part.ElapsedMs));
        Assert.Multiple(() =>
        {
            Assert.That(part.Truncated, Is.True, "300 nodes cut the tree short");
            Assert.That(full.Truncated, Is.False);
            Assert.That(part.NodeCount, Is.LessThanOrEqualTo(300).And.LessThan(full.NodeCount));
            Assert.That(Depth(part.Tree), Is.LessThanOrEqualTo(7), "depth 6 below the application");
            // On Windows the budget trims the walk, not the cross-process read: one ElementFromHandleBuildCache
            // fetches the whole subtree either way (fact win.uia.budget-trims-the-walk), so the partial read costs
            // about what the full one does. It must not cost more.
            Assert.That(part.ElapsedMs, Is.LessThanOrEqualTo((full.ElapsedMs * 1.25) + 100), "the partial read costs no more than the full one");
        });

        static int Depth(Node n) => 1 + (n.Children.Count == 0 ? 0 : n.Children.Max(Depth));
    });

    [Test, Order(28)]
    public Task S28_Three_kinds_of_selector_reach_one_element() => Run("S28", "selectors: the History tab by testId, by role and name, by text", async () =>
    {
        var byId = new Selector(TestId: Ids.HistoryTab);
        var byRole = new Selector(Role: Role.Tabitem, Name: BehaviourIds.HistoryTabName);
        var byText = new Selector(Text: "HistoricalTradeList");
        var all = new Selector(Role: Role.Tabitem, Name: BehaviourIds.HistoryTabName, TestId: Ids.HistoryTab, Text: "HistoricalTradeList");
        // Each alone has one visible match, and so does their AND: the three are the same element.
        foreach (var s in new[] { byId, byRole, byText, all })
            await App.Locator(s).ExpectVisibleAsync(Timeout);
        Assert.That(await App.Locator(byText).CountAsync(), Is.GreaterThanOrEqualTo(1));
    });

    [Test, Order(29)]
    public Task S29_Checkbox_toggles_and_is_restored() => Run("S29", "checked: the sound switch turns off and on again", async () =>
    {
        var start = SoundOn(await Read());
        Assert.That(start, Is.Not.Null, "the sound switch is on screen with a state");
        await Click(Id(BehaviourIds.Sound));
        try
        {
            var t = await ReadUntil(x => SoundOn(x) == !start);
            Assert.That(SoundOn(t), Is.EqualTo(!start), "the switch flipped");
        }
        finally
        {
            if (SoundOn(await Read()) != start) await Click(Id(BehaviourIds.Sound));
        }
        Assert.That(SoundOn(await ReadUntil(x => SoundOn(x) == start)), Is.EqualTo(start), "the switch is back");

        static bool? SoundOn(Node t) => Tree.ById(t, BehaviourIds.Sound).Where(Tree.Visible).Select(n => n.Checked ?? false).Cast<bool?>().FirstOrDefault();
    });

    // --- helpers --------------------------------------------------------------------------------------

    private static void Note(string key, object? value) =>
        TestContext.Out.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{key}: {value}"));

    private static List<string> ChartSymbols(Node t) => Tree.All(t)
        .Where(c => c.Name == Ids.ChartContainer && Tree.Visible(c))
        .Select(c => Tree.ById(c, Ids.SymbolName).Select(n => n.Name).FirstOrDefault(n => !string.IsNullOrEmpty(n)))
        .OfType<string>().Distinct().ToList();

    private static Locator Chart(string symbol) =>
        App.GetByName(Ids.ChartContainer).Has(new Selector(TestId: Ids.SymbolName, Name: symbol));

    private static IEnumerable<Node> ChartNodes(Node t, string symbol) => Tree.All(t)
        .Where(c => c.Name == Ids.ChartContainer && Tree.Visible(c) && Tree.ById(c, Ids.SymbolName).Any(n => n.Name == symbol));

    private static decimal? Price(Node t, string symbol, string button) => ChartNodes(t, symbol)
        .SelectMany(c => Tree.ById(c, button)).Where(Tree.Visible)
        .Select(b => Tree.Money(string.Concat(b.Children.Where(c => c.TestId == Ids.QuickTradePrice).Select(c => c.Name))))
        .FirstOrDefault(p => p is not null);

    private static bool? Checked(Node t, string symbol, string testId) =>
        ChartNodes(t, symbol).SelectMany(c => Tree.ById(c, testId)).Select(n => n.Checked).FirstOrDefault();

    /// No visible element with this id within 5 s.
    private static async Task<bool> Gone(string testId) =>
        !Tree.ById(await ReadUntil(x => !Tree.ById(x, testId).Any(Tree.Visible)), testId).Any(Tree.Visible);

    /// Key by key into a field as a user does: a pointer click gives it the focus, then keyboard.type. Only by
    /// AutomationId and only into a field the deny-lists allow (Safety.Fill also selects what was there first).
    private static async Task<ActionResult> Type(Locator field, string text)
    {
        await Guard(field);
        await Keys.ClickToFocus(field);
        return await App.TypeAsync(text);
    }

    private static async Task<ActionResult> Focus(Locator target)
    {
        await Guard(target);
        return await target.FocusAsync(Timeout);
    }

    private static async Task Guard(Locator target)
    {
        if (target.Selector.TestId is not { } id || Safety.Forbidden.Contains(id) || Safety.AccountControls.Contains(id)
            || TradeSafety.Allowed.Contains(id) || id == Ids.Volume)
            Assert.Fail($"{target}: not a harmless target");
        await Safety.RequireDemoAsync(Safety.Recheck);
    }
}

/// AutomationIds the behaviour scenarios read (5.12, allowautomation=true), beside <see cref="Ids"/>.
public static class BehaviourIds
{
    /// Never in cTrader: the scenarios that wait for nothing.
    public const string Missing = "PantomimaNoSuchControl_AId";
    /// A chart's symbol button; it opens the symbol list popup.
    public const string SymbolButton = "SymbolSelectorControlButton_AId";
    /// The search field of the symbol list popup.
    public const string SymbolPopupSearch = "SymbolSelectorTextBox_AId";
    /// A symbol name in the popup's list.
    public const string PopupSymbol = "LightSymbolName_AId";
    /// The header of a symbol group in that list (Popular markets, a watchlist), which folds and opens it.
    public const string PopupGroup = "Controls_SymbolSelector_Styles__ToggleButton_Name_AId";
    /// Place order in the order window (5.12); the scenarios only read it.
    public const string PlaceOrder = "Button_PlaceOrder_AId";
    /// The close button in the title bar of the order window.
    public const string WindowClose = Safety.CloseButton;

    /// The start of the order window's title. `{role: window, has: Place order}` also matches the main window: its
    /// side panel has a Place order of its own (and its close button opens Exit application), and in UIA the order
    /// window is a child of the main window, so the main window "has" whatever the order window has.
    public const string OrderWindowTitle = "Place order - ";

    public const string MainWindow = "MainWindow_AId";
    /// The Stop loss checkbox of the order window and the numeric fields (SL, TP) it governs.
    public const string StopLoss = "CheckBoxStopLoss_AId";
    public const string Spinner = "SpinnerContent_AId";
    /// The sound on/off switch in the side menu.
    public const string Sound = "SoundSwitchBox_AId";
    public const string HistoryTabName = "cTrader.ViewModels.TradeWatch.Deals.HistoricalTradeListViewModel";
}
