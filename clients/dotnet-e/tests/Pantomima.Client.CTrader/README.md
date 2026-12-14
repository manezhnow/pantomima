# cTrader gate scenarios (phase 2, read-only)

The 15 scenarios of [the baseline](../../../../docs/benchmark/baseline-2026-12-08.md) through the C# client of E,
against a cTrader that is already running and signed in to a **demo** account. On Windows:
`pwsh clients/dotnet-e/tests/Pantomima.Client.CTrader/run.ps1 -Rounds 1` publishes the NativeAOT driver and runs
them; each round writes `ctrader-results.json` (time, outcome, focus per scenario) and a `.trx`.

Without `PANTOMIMA_CTRADER=1` every scenario is ignored, so CI only builds them.

Report (phase 3): the scenarios run on `Pantomima.Client.NUnit` (`Scenario : PantomimaTest`). Each round also writes
`round-N/allure-results`: one step per scenario named by its title, the UITest id as a parameter, every client call a
sub-step, a tree poll (`ReadUntil`) as one step with its number of reads, and on a failure cTrader's tree and a
screenshot taken before the tear-down goes back to Trade. `allure serve artifacts/ctrader/round-1/allure-results`.

cTrader must run in its UI-test mode: started with the command-line argument `allowautomation=true` (as cTrader.UITests
start it) and with the user environment variable `ctrader-test-tools=1`. Without them cTrader builds no automation peers
for its TradeWatch tabs and Market Watch rows, so S03, S09 and S14 cannot read them (fact `win.ctrader.allowautomation`);
`run.ps1` refuses to run unless the cTrader process has the argument. S07 needs at least one open position on the demo
account; with none it is inconclusive, and the suite never opens one.

The stand and its account: [docs/ctrader-stand.md](../../../../docs/ctrader-stand.md). `run.ps1` starts (or finds) the
stand's own cTrader instance, profile `Pantomima` (`start-ctrader.ps1`), and needs the pinned demo account
(`-Account` or the user variable `PANTOMIMA_CTRADER_ACCOUNT`).

Read-only by construction:

- before any click the suite reads the top-right account selector and stops unless the account is `Demo` and the pinned
  one (`AccountGuard`); every click, fill and key reads it again when the last check is older than 20 s, and the account
  selector itself is never clicked;
- scenarios click only by AutomationId through `Safety.Click`, which refuses every control that places, modifies or
  closes an order or a position (`Safety.Forbidden`); Market Watch categories are clicked by exact name only;
- the trading UITests (4–8, 10) become reads of the same controls and values, the login test (1) reads the
  signed-in account; every scenario that changes the view (period, theme, tabs) restores it.

| # | UITest | Here |
| --- | --- | --- |
| 1 | C218453 login | account type, number and balance are readable |
| 2 | C289876 Algo app | Trade → Algo → Trade, checked in the tree |
| 3 | C238847 search | fill `EURUSD`, a result row is visible, clear |
| 4 | C218710 Sell market | order window opens and closes by Escape, nothing placed |
| 5 | C229131 Buy via ASP | Sell and Buy prices read as numbers, Buy ≥ Sell |
| 6 | C218661 SL/TP | SL and TP columns, one row per position |
| 7 | C218664 close from window | a close button per position, not pressed |
| 8 | C219628 balance | Balance and Equity are numbers, the selector shows the same balance |
| 9 | SRE History | History tab has rows |
| 10 | SRE limit via chart | limit buttons and their volume read |
| 11 | C219419 period | change the period, read it back, restore |
| 12 | C218896 theme | switch the theme (window brightness moves), switch back |
| 13 | C219044 cBot | Algo → cBots shows Add instance, nothing added |
| 14 | C239439 categories | All symbols: "Forex (Spot)" expands and collapses (its toggle turns on, then off) |
| 15 | C249043 menu hotkey | Ctrl+Q hides and shows the main menu |

Keys: only Escape, Control+Q, Control+A and Backspace, through the client's focus-confirmed `PressAsync` (`Keys` in `Scenario.cs`).

## macOS (cTrader for Mac, Tart VM)

The same 15 scenarios run on cTrader for Mac (ADR 0009: one set on both OSes). The app has its own AXIdentifiers, so each
scenario has a macOS twin in [GateScenarios.Mac.cs](GateScenarios.Mac.cs) that checks the same result through the Mac
controls; the differences (Cancel closes the order window, the main-menu hotkey is Cmd+Shift+M, a click on the open app
toggles the sidebar) are in [docs/ctrader-stand.md](../../../../docs/ctrader-stand.md#стенд-macos-tart-vm). Inside the VM:

    PANTOMIMA_CTRADER=1 PANTOMIMA_DRIVER=<signed NativeAOT driver> PANTOMIMA_CTRADER_ACCOUNT=<demo number> \
      dotnet test clients/dotnet-e/tests/Pantomima.Client.CTrader --filter FullyQualifiedName~GateScenarios

The behaviour scenarios S16–S30 read Windows ids and are ignored on macOS.

## Two paths (ADR 0009)

This suite is the **UI-test path**: it drives cTrader as a user does, so a scenario cannot pass on something a user
could not do. Every click is a real pointer click (`Safety.Click`, `via: pointer`): the engine checks that the target is
what is under the point before it clicks and, after it, that a toggle flipped or an item got selected (otherwise the
effect is `unverified` and the scenario's own read-back decides). Text goes in as keys: `Safety.Fill` clicks into the
field, presses Control+A and types (`keyboard.type`), Backspace for an empty value. `Keys.PressOn` gives the focus by a
click too. No scenario calls Invoke, Toggle, SetValue or SetFocus, except S24, which checks that cTrader's refusal of
SetFocus comes back at once.
The cursor moves and cTrader comes to the front, so `focusStolen` and `cursorMoved` in the results are expected here.

The **agent path** runs the same scenarios through MCP (`scripts/e/ctrader-mcp-gate.py`): clicks by the semantic
route only, `no_semantic_route` where cTrader has none (docs/mcp-e.md).

## Behaviour scenarios (S16–S30)

`BehaviourScenarios` (category `ctrader`) checks one class of engine behaviour per scenario on the same cTrader:
strict matching, timeout diagnostics, cancellation, typing and chords, an empty result, `within` + `has`, live
prices, a popup window, focus, a virtualized `count`, a form in the order window, a partial snapshot, selector
kinds and a checked state. The table, and what reconnaissance replaced, is in [BEHAVIOURS.md](BEHAVIOURS.md). They
run with the gate scenarios (`run.ps1`), under the same `Safety`, and each puts back what it changed.

S30 (`TradeScenarios`, category `ctrader-trade`) is the one that writes: on the pinned demo account it opens
0.01 lot through the order window, finds its own new row and closes exactly that one. It is ignored unless
`PANTOMIMA_CTRADER_TRADE=1`; only the controls in `TradeSafety.Allowed` (Place order, a position's Close) are pressed,
each after `Safety.RequireDemoAsync`, and the volume is read, never typed.

    $env:PANTOMIMA_CTRADER_TRADE = '1'; pwsh clients/dotnet-e/tests/Pantomima.Client.CTrader/run.ps1 -Rounds 1
