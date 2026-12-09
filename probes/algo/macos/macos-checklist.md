# Algo in cTrader for Mac: what AX sees (phase 0 probe)

Read-only probe for ADR 0006, the macOS counterpart of `../windows/windows-checklist.md`. Dumps were taken with
`scripts/probes/ax-dump.swift` (AXUIElement API, a walk over `AXChildren`, one `AXUIElementCopyMultipleAttributeValues`
per node plus action names and list counts), compiled with `swiftc -O` inside the VM and run through `tart exec`
(the process is trusted for Accessibility via `tart-guest-agent`). Positions and sizes are in screen points.

## Environment

| | |
|---|---|
| cTrader | cTrader for Mac 0.1 (build 227), bundle id `com.dev.mac.stage`, dev/stage build, preinstalled in the image |
| Account during the dumps | demo (`… • Demo • …`), already open when the VM started, so no switch was needed |
| macOS | 27.2 (26B123), Tart VM cloned from `macos-golden-gate`, 6 vCPU, 10 GB, 1920x1080; Swift 6.4.2 |
| Host | Apple M2 Pro; another Tart VM (`ctrader-perf`) was running the whole time |
| Date | 2026-12-09 |

## Files

| File | State | Nodes (with AXIdentifier) | Dump time |
|---|---|---|---|
| `00-trade.json` | Trade view, whole window | 825 (581) | 6.2 s |
| `01-algo-cbots.json` | Algo, cBots tab, Algo home web page on the right (stays on a spinner) | 84 (58) | 0.12 s |
| `02-algo-indicators.json` | Algo, Indicators tab | 83 (57) | 0.11 s |
| `02b-algo-webview-plugins.json` | Algo, WebView plugins tab (Plugins looked the same: empty) | 80 (57) | 0.10 s |
| `03-cbot-expanded` | **not created**: the account has no cBots (`~/cAlgo/Sources` is empty, the cBots list has 0 rows) | – | – |
| `04-instance-selected` | **not created**: no cBot instances to select; creating one (New) was out of scope | – | – |
| `05-log.json` | Trade view, TradeWatch `Algo` tab (indicator instance log), subtree `#CTraderApp_TradeWatch` | 79 (68) | 0.10 s |
| `06-automate` | **not created**: the code editor opens only for an existing algo; New/Build were out of scope | – | – |

Each `.json` has a `.txt` next to it: an indented text view, one node per line, ending with the node path (`@0/16/0/…`,
child indices from the window). The JSON has the attributes per node (`Role`, `Subrole`, `RoleDescription`, `Title`,
`Description`, `Value`, `Identifier`, `Help`, `Enabled`, `Focused`, `Selected`, `Expanded`, `Position`, `Size`, `actions`,
`childCount`, and for lists `RowsCount`/`VisibleRowsCount`/`VisibleChildrenCount`/`ColumnsCount`) and a `meta` block
with the counts and timings. Masked: URL hosts and query strings, e-mail addresses, `token=`, 6-10 digit numbers (the
account number), the broker/login name (`<masked>`, it is also the app's display name). Screenshots were taken inside
the VM for orientation only and are not in the repository.

## Checklist

The Algo lists were empty on this account, so items 4, 5, 7-10 and 12 could not be probed on the Algo view. What the
Trade view shows for algos (indicator instances on the chart, the TradeWatch Algo log) is recorded instead.

| # | Item | Node visible | Name or value as text | Semantic action | AXIdentifier | Path / selector |
|---|---|---|---|---|---|---|
| 1 | Algo item in the left menu; Trade↔Algo | yes | yes: `AXStaticText` value "Algo" (+ `AXImage` desc "IconBot") | **none**: no actions; AXPress → -25206 (unsupported); setting AXSelected returns 0 but changes nothing (not settable). **Only a CGEvent click switches** (both ways) | shared, not unique: every menu item is `#MergedMenuItem_HeaderTitle` / `#MergedMenuItem_RootStackView` | `AXSplitGroup > AXStaticText#MergedMenuItem_HeaderTitle[value=Algo]` (sibling index changes: `@0/10` in Trade, `@0/5` in Algo) |
| 2 | Algo view root | yes, two roots | – | – | yes | left: `#Automate3Menu_TabView > #Automate3Menu_CBotsPanelProxy` (or `…IndicatorsPanelProxy`); right: `#AppController_TabView > #AppController_AutomateAppViewControllerProxy` |
| 3 | cBots / Indicators / Plugins / WebView plugins switch | yes | description ("cBots", "Indicators", …), value 1/0 | **AXPress works** on each segment | group yes (`#Automate3Menu_MenuTabSegmentedControl`), segments no | `AXRadioGroup#Automate3Menu_MenuTabSegmentedControl > AXRadioButton[AXSegment][desc=Indicators]` |
| 4 | cBot rows with names | list yes, **0 rows** (no cBots on the account) | – | – | list: `#AutomateTypePanelFilteredItem_ScrollView`, outline has a generated id `#_NS:29` | `#AutomateTypePanelItem_FilteredView > AXScrollArea > AXOutline > AXRow` (empty) |
| 5 | Indicator rows | list yes, **0 rows**, though SMA and Aroon run on the chart; the "Show all algos" eye button responds to AXPress and to a click but changes nothing visible | – | – | as for cBots | as for cBots |
| 6 | Search in the Algo list | yes | value (empty), search button | AXConfirm, AXShowMenu; value settable (not changed here) | yes | `AXTextField[AXSearchField]#AutomateTypePanelItem_SearchField`; New `#AutomateTypePanelItem_CreateAutomateTypeButton`, Stop all `#AutomateTypePanelItem_StopAllButton` (found, not pressed) |
| 7 | cBot instances: symbol, timeframe, state | not probed: no cBots | – | – | – | – |
| 8 | Add instance, local instance | not probed: no cBots; "New" (new algo) found, not pressed | title "New" | AXPress | yes | `#AutomateTypePanelItem_CreateAutomateTypeButton` |
| 9 | Instance parameters | not probed: no instances | – | – | – | – |
| 10 | Start/Stop of an instance | not probed: no instances; "Stop all" found, not pressed | title "Stop all" | AXPress | yes | `#AutomateTypePanelItem_StopAllButton` |
| 11 | Instance log (TradeWatch Algo tab, indicator instances) | yes | **the whole log is the value of one `AXTextArea`**; instance picker is an `AXMenuButton` whose title/value is "Simple Moving Average, EURUSD, h1" | tab header: **no action**, AXSelected not settable, only a click switches; instance picker: AXPress opens an `AXMenu`, `AXMenuItem` AXPress picks an instance (worked), AXCancel closes; Autoselect/Autoscroll checkboxes AXPress | yes | tab: `#TradeWatchTabHeader_StackView[value=Algo]` (all tabs share the id); log `#ArenaLog_ContentTextView`; picker `#ArenaLog_InstancesDropDownButton`; menu items `#OnMenuItemAction:` (shared); filter `#ArenaLog_SearchField`; Refresh/Clear/Show in folder `#ArenaLog_{Refresh,Clear,ShowInFolder}Button` (no title or description) |
| 12 | Code editor, Build, Automate | not probed: no algo to open. The Algo home on the right is an `AXWebArea` (WKWebView) with **no children**: the page stayed on a spinner for minutes (landing URL `…/desktop-embed/algo/landing`) | web area description only | AXShowMenu, AXScrollToVisible | no | `#AutomateHomeViewController > AXGroup > AXScrollArea > AXWebArea` |

Indicator instances on the chart (Trade view, `00-trade`): the legends are readable texts
(`AXStaticText#IndicatorToolsPanel_IndicatorToolsPanelView` "Simple Moving Average (Close, 14, 0)", "Aroon (25)"); the
close button of an indicator panel is `AXButton#IndicatorPanel_IndicatorPanelView` with help "Close indicator" and AXPress.
The plot itself is an image (`#Chart_BackgroundImageView`).

## Web content

The Algo home page is a WKWebView. The AX tree reaches the `AXWebArea` (description = page title, `URL` attribute set),
but it had no children while the page showed a spinner, so WebKit's content was not probed. In the Trade view
the web panels were not on screen.

## Virtualization

No long Algo list was available (both Algo lists had 0 rows). On other NSOutlineViews of the same window:
- Symbol panel outline (`#ActiveSymbolPanelOrderTab_ScrollView > AXOutline`): `AXRows` 17, `AXVisibleRows` 5, all 17 rows
  in `AXChildren` with real frames, also those below the visible area (frame y up to 2066 in a 960 pt window).
  So for short lists the tree holds every row and `AXVisibleRows` tells which are on screen.
- Market Watch, All symbols: 5 group rows; setting `AXDisclosing=true` on a group row expanded it (7 symbol rows appeared,
  `AXRows` 5 → 12) **although the call returned -25205**; setting it back to false collapsed it and returned 0.
  `AXScrollToVisible` is not supported on these rows (-25206); scrolling would need `AXScrollDownByPage` on the scroll area
  or the scroll bar value.
- Not checked: whether a list with hundreds of rows (the Windows build had 267 Algo items) keeps every row in the tree.

`scripts/probes/ax-dump.swift virt --path <outline path> [--scroll-last]` reproduces the counts.

## Unexpected

- The left menu (Trade, Copy, Algo, Invite, Analyze) has no AX action at all; the only route is a real click. On Windows
  Invoke returned OK and did nothing; on Mac AXPress is honestly unsupported (-25206), but setting `AXSelected` returns
  success (0) on an element where it is not settable and changes nothing. The TradeWatch tab headers behave the same.
- AXIdentifiers are not unique: all left-menu items share `#MergedMenuItem_HeaderTitle`, all TradeWatch tabs share
  `#TradeWatchTabHeader_StackView`, all instance menu items share `#OnMenuItemAction:`; some lists only have generated
  ids (`#_NS:29`, `#_NS:8`). A locator needs id + value/title.
- `AXDisclosing` set returns an error but works. Action result codes cannot be trusted either way; a driver has to re-read.
- Toolbar items expose custom actions whose names are multi-line strings ("Name:Move next\nTarget:0x0\nSelector:(null)").
- When the VM started, the frontmost app was `AccessibilityUIServer`, not cTrader; the first CGEvent click went
  through anyway and cTrader became frontmost. No probe action stole focus afterwards (frontmost before and after
  every action and dump was cTrader). `NSRunningApplication.activate()` from the probe did not bring cTrader forward.
- Speed: a full Trade-window dump (825 nodes, about 18 attributes each) took 6.2 s; a `find` that walks the whole Trade
  window took 3.5-4.4 s; the Algo view is small (about 80 nodes, 0.1 s). No hangs, no AX timeouts, one
  `kAXErrorInvalidUIElement` during the Trade dump (an element went away mid-walk).
- The Algo home page never loaded in the VM (spinner for several minutes); the left Algo panel worked without it.
- The window title and the app's display name carry the broker/login name; they are masked in the dumps.
