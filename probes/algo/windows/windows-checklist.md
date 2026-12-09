# Algo in cTrader on Windows: what UIA3 sees (phase 0 probe)

Read-only probe for ADR 0006. Dumps were taken with `scripts/probes/uia-dump.cs` (COM `CUIAutomation8`,
RawViewWalker and ControlViewWalker, per-monitor DPI aware, so rectangles are physical pixels).

## Environment

| | |
|---|---|
| cTrader | 5.10.22.54872, internal dev build (shows a "Test Tools" menu and the embedded page URL) |
| Account during the dumps | Spotware demo (the app was on a live account; switched to demo for the probe and back afterwards) |
| Windows | Windows 11 Pro 10.0.26200.8246, 3840x2160 at 150 % |
| Date | 2026-12-09 |

## Files

| File | State | Raw / control nodes | Dump time |
|---|---|---|---|
| `00-trade.json` | Trade view | 2374 / 1023 | 9.2 s |
| `01-algo-cbots.json` | Algo, cBots tab (cloud instance page open) | 1348 / 429 | 6.0 s |
| `02-algo-indicators.json` | Algo, Indicators tab (Algo home web page on the right) | 2860 / 1489 | 10.1 s |
| `03-cbot-expanded.json` | the cBots list only (`AlgoInstancesScrollView_AId`) | 362 / 141 | 1.8 s |
| `04-instance-selected.json` | a local instance selected: chart, Parameters panel, Positions tab | 1216 / 559 | 6.0 s |
| `05-log.json` | the same instance, Logs tab | 1018 / 476 | 5.0 s |
| `06-automate.json` | a cBot's code editor view (Build, Monaco host, help WebView) | 1196 / 764 | 4.7 s |

Each `.json` has a `.txt` next to it, an indented text view of the same tree. Nodes marked `rawOnly` (`[raw-only]` in the text view)
are missing from the control view. Screenshots were taken for each state but are kept out of the repository: the build prints an auth
token and account ids on screen. In the dumps, URL query strings, e-mail addresses, the login and 6-10 digit numbers (account and
instance ids) are masked.

## Checklist

| # | Item | Node visible | Name or value as text | Semantic action | AutomationId | Path / selector |
|---|---|---|---|---|---|---|
| 1 | Algo button in the left menu; Trade↔Algo | yes | no Name; label text "Algo" is a raw-only child TextBlock | Invoke and LegacyIAccessible.DoDefaultAction both return OK but **do nothing**; only a real mouse click switches | yes | `Button#AlgoTab_AId`, `Button#TradeTab_AId` (children of `#MenuControl_AId`) |
| 2 | Algo view root | no single root; the Algo menu items are direct children of `#MenuControl_AId` | – | – | partly | `#Apps_Automate2App_AutomateMenu__*` ids, `#AlgoInstancesScrollView_AId` |
| 3 | cBots / Indicators / Plugins / WebView plugins switch | yes | no Name; label is a raw-only TextBlock | SelectionItem.Select **works** | yes | `RadioButton#Apps_Automate2App_AutomateMenu__TabRadioButton_{CBots,Indicators,Plugins,WebPlugins}Tab_AId` |
| 4 | cBot rows with names | yes | ListItem Name is the view-model type name; the real name is `Text#RobotName_AId`, **raw-only** and reported `IsOffscreen=true` though on screen | SelectionItem on the ListItem and on the inner `RadioButton#AlgoTitleButton_AId` does nothing; a click on the title opens the code editor | name text yes, row no | `List#AlgoInstancesScrollView_AId > ListItem > RadioButton#AlgoTitleButton_AId > Text#RobotName_AId` (raw view) |
| 5 | Indicator rows | yes (3 indicators on this account) | `Text#…_IndicatorName_AId`, raw-only | as for cBots | name text yes | same list (another instance of `#AlgoInstancesScrollView_AId`), raw view |
| 6 | Search in the Algo list | yes | Value (empty) | Value, Text | yes | `Edit#AlgoApplicationSearchField_AId` |
| 7 | cBot instances: symbol, timeframe, state | yes (groups are always expanded, no ExpandCollapse anywhere) | account `#AccountType_AId`/`#AccountName_AId`/`#AccountBroker_AId`, symbol `…SelectedSymbolTextBlock_AId` / `#SymbolSelectorControlTextBlock_AId`, timeframe `…HeaderTextTimeframeSelector_AId`: all raw-only text; state only as `IsEnabled` of Start/Stop and ROI text | row selection: SelectionItem on ListItem and inner `RadioButton#Content` does nothing; a click on the row text selects it | text yes, row no | ListItem names `…LocalFakeAlgoInstanceViewModel`, `…CloudFakeAlgoInstanceViewModel`, `…CloudAlgoInstanceViewModel`, `…AutomateRobotGroupViewModel` |
| 8 | Add instance ("New run"), local instance (found, not pressed) | yes | "New run" text | Invoke | yes | `ListItem(…AddRobotInstanceViewModel) > Button#AlgoAddInstanceButton_AId`; New cBot `#AlgoApplicationCreateAlgoButton_AId` |
| 9 | Instance parameters | yes (local instance) | yes: name `Text#…_FriendlyName_AId`, value as Value (`0.01`, `10`, string label) | Value; numeric spinners have Invoke up/down buttons | yes | `Pane#Apps_Automate2App_AutomateParameters__ScrollViewer_Parameters_AId > DataItem(…DoubleParameterViewModel) > Edit#SpinnerContent_AId`; string `Edit#…_TextBox_StringParameter_AId`; Load/Save `#AutomateParameters{Load,Save}SettingsButton_AId`; Apply/Reset raw-only |
| 10 | Start/Stop of an instance (found, not pressed) | yes | no Name (icon buttons) | Invoke; state by IsEnabled | yes | `#StartBotButton_AId`, `#StopBotButton_AId` in each row (raw-only); chart overlay play button; cloud page: WebView `Button "Start cBot Instance"` |
| 11 | Instance log | yes | the whole log is one Value string of a TextBox (empty here: the instance never ran) | Value, Text, Scroll; filter Edit, instance ComboBox, Autoscroll Toggle | yes | `TabItem#AutomateRealtimeInstanceLogTabItem_AId` (SelectionItem works) `> Edit#Apps_Automate2App_ArenaWatch_AutomateAppArenaWatchStyles__TextBox_Content_AId`; other tabs Positions/Orders/History/Transactions/Journal with `#AutomateRealtimeInstance*TabItem_AId` |
| 12 | Code editor, Build, Automate2App | partly | toolbar texts ("Code editor", "Build", "Save", "Edit in Visual Studio") readable; Monaco host `Custom#SharedCodeEditorContainer` (`SharedMonacoCodeEditorContainer`) is raw-only and offscreen: both cBots I opened showed "Source code is not available", so the editor content was not probed | Build is a TextBlock under a toolbar button, disabled | ids `Apps_TradeApp_ChartGroupToolbarMenu__*` | help pane is a WebView2 Document (`#RootWebArea`) fully readable; every Algo control id starts `Apps_Automate2App_` |

## Web content

The cloud instance page, the Algo home page (cBot cards with "Start cBot") and the help pane are WebView2 (`.WebView2Control >
HwndHost > Chrome_WidgetWin_1`). Chromium's UIA provider exposes them completely through the same walk: texts with the Text pattern,
buttons with Invoke, links with Value. No AutomationIds except a few element ids (`#ic_info`, `#RootWebArea`). Class names are
generated CSS (`root_bm root_bn …`) and not stable.

## Virtualization

`AlgoInstancesScrollView_AId` has 21 children in the tree (5 cBots with their instance rows). Its ItemContainer pattern enumerates
**267** items in 68 ms. `VirtualizedItem.Realize()` plus `ScrollItem.ScrollIntoView()` on the last one realizes it and scrolls the
list. The vertical view size is 7 %. A locator therefore needs ItemContainer (`FindItemByProperty`) to reach rows out of view.
`scripts/probes/uia-dump.cs virt --visible --aid AlgoInstancesScrollView_AId` reproduces this.

## Unexpected

- Invoke (and DoDefaultAction) on the left-menu buttons Trade, Copy and Algo succeed and change nothing. The "Back" toolbar
  button does respond to Invoke.
- SelectionItem.Select on cBot and instance rows (ListItem and the inner RadioButton) changes nothing; the tabs above the list do switch with it.
- Control view hides most of the Algo content: row names, account, symbol and timeframe texts and all row buttons are raw-only.
  Many of them report `IsOffscreen=true` while visible, and the raw view also contains hidden copies of the lists of the
  other tabs (zero rectangles), so `IsOffscreen` and rectangle checks must be combined.
- The account selector: Toggle sets IsChecked but does not open the popup; only a real click does. The popup's account rows have
  no list or item patterns (plain texts in a ScrollViewer), and after the list re-sorted their rectangles stayed at 0.
- A transparent toast window (`PopupNotificationWindow`, top-level, full screen height on the right) covered the account selector;
  the first click hit it. Its toasts are a readable list with Invoke close buttons.
- The build shows the embedded page URL with an auth token, account id and debug key in the window (WPF TextBlock and Hyperlink).
- No provider hangs. A full-window dump took 5-10 s (control view walk 0.4-0.7 s). UIA actions did not steal focus; the real clicks needed
  the window in front.
