# Algo in cTrader for Mac: what AX sees (phase 0 probe)

Read-only probe for ADR 0006, the macOS counterpart of `../windows/windows-checklist.md`. Dumps were taken with
`scripts/probes/ax-dump.swift` (AXUIElement API, a walk over `AXChildren`, one `AXUIElementCopyMultipleAttributeValues`
per node plus action names and list counts), compiled with `swiftc -O` inside the VM and run through `tart exec`
(the process is trusted for Accessibility via `tart-guest-agent`). Positions and sizes are in screen points.

Two disposable VMs were used. In the first nothing was created: the account had no cBots. In the second, with
Roman's OK, **a cBot was created for the probe only** ("Sample Trend cBot" from the built-in templates; cTrader added
one local instance by itself). Build was pressed and failed (see Unexpected). The instance was never started and no
parameter was changed. Before the VM was deleted the cBot was deleted in cTrader (the instance went with it; the
cBots list had 0 rows and `~/cAlgo/Sources/Robots` was empty again). Cloud sync was disabled on this account throughout.

## Environment

| | |
|---|---|
| cTrader | cTrader for Mac 0.1 (build 227), bundle id `com.dev.mac.stage`, dev/stage build, preinstalled in the image |
| Account during the dumps | demo (`… • Demo • …`), already open when the VM started, so no switch was needed |
| macOS | 27.2 (26B123), Tart VMs cloned from `macos-golden-gate`, 6 vCPU, 10 GB, 1920x1080; Swift 6.4.2 |
| Host | Apple M2 Pro; another Tart VM (`ctrader-perf`) was running the whole time |
| Date | 2026-12-09 |

## Files

| File | State | Nodes (with AXIdentifier) | Dump time |
|---|---|---|---|
| `00-trade.json` | Trade view, whole window | 825 (581) | 6.2 s |
| `01-algo-cbots.json` | Algo, cBots tab (empty), Algo home web page on the right (stays on a spinner) | 84 (58) | 0.12 s |
| `02-algo-indicators.json` | Algo, Indicators tab (empty) | 83 (57) | 0.11 s |
| `02b-algo-webview-plugins.json` | Algo, WebView plugins tab (Plugins looked the same: empty) | 80 (57) | 0.10 s |
| `03-cbot-expanded.json` | cBots panel `#Automate3Menu_TabView` with the created cBot, its local instance and "New run" | 45 (37) | 0.06 s |
| `04-instance-selected.json` | the same panel with the instance's parameters popover open (the instance could not be selected, see #7) | 48 (39) | 0.06 s |
| `05-log.json` | Trade view, TradeWatch `Algo` tab (indicator instance log), subtree `#CTraderApp_TradeWatch` | 79 (68) | 0.10 s |
| `05b-log-instance` | **not created**: the cBot instance never ran, so the log's instance picker does not list it | – | – |
| `06-automate.json` | Algo, the cBot's code editor (Monaco in a WKWebView), Build toolbar, failed Build Result, help centre web page | 473 (109) | 0.69 s |
| `07-new-algo-dialog.json` | the "New algorithm" window before choosing a template | 43 (30) | 0.18 s |
| `08-template-list.json` | the template list of that window (126 templates), subtree `#NewAlgorithmWizardPage_RootScrollView` | 542 (276) | 1.8 s |

Each `.json` has a `.txt` next to it: an indented text view, one node per line, ending with the node path (`@0/16/0/…`,
child indices from the window). The JSON has the attributes per node (`Role`, `Subrole`, `RoleDescription`, `Title`,
`Description`, `Value`, `Identifier`, `Help`, `Enabled`, `Focused`, `Selected`, `Expanded`, `Position`, `Size`, `actions`,
`childCount`, and for lists `RowsCount`/`VisibleRowsCount`/`VisibleChildrenCount`/`ColumnsCount`) and a `meta` block
with the counts and timings. Masked: URL hosts and query strings, e-mail addresses, `token=`, 6-10 digit numbers (the
account number), the broker/login name (`<masked>`, it is also the app's display name). Screenshots were taken inside
the VM for orientation only and are not in the repository.

## Checklist

| # | Item | Node visible | Name or value as text | Semantic action | AXIdentifier | Path / selector |
|---|---|---|---|---|---|---|
| 1 | Algo item in the left menu; Trade↔Algo | yes | yes: `AXStaticText` value "Algo" (+ `AXImage` desc "IconBot") | **none**: no actions; AXPress → -25206 (unsupported); setting AXSelected returns 0 but changes nothing (not settable). **Only a CGEvent click switches** (both ways) | shared, not unique: every menu item is `#MergedMenuItem_HeaderTitle` / `#MergedMenuItem_RootStackView` | `AXSplitGroup > AXStaticText#MergedMenuItem_HeaderTitle[value=Algo]` (sibling index changes: `@0/10` in Trade, `@0/5` in Algo) |
| 2 | Algo view root | yes, two roots | – | – | yes | left: `#Automate3Menu_TabView > #Automate3Menu_CBotsPanelProxy` (or `…IndicatorsPanelProxy`); right: `#AppController_TabView > #AppController_AutomateAppViewControllerProxy` |
| 3 | cBots / Indicators / Plugins / WebView plugins switch | yes | description ("cBots", "Indicators", …), value 1/0 | **AXPress works** on each segment | group yes (`#Automate3Menu_MenuTabSegmentedControl`), segments no | `AXRadioGroup#Automate3Menu_MenuTabSegmentedControl > AXRadioButton[AXSegment][desc=Indicators]` |
| 4 | cBot rows with names | yes (after creating one) | **yes, plain text**: `AXStaticText#AutomateRobot_TitleTextField` value and help "Sample Trend cBot" (reported `disabled`); language icon desc `IconCSharp`, `#AutomateRobot_CloudUnavailableImage` | the row is an `AXRow[AXOutlineRow]` with only AXShowDefaultUI/AXShowAlternateUI; a click on the title opens the code editor; context menu (right click) has Start cBot, Build, Export, Public settings, Duplicate, Delete, Show in the Finder, Move to category, Hide, all with AXPress | name and row parts yes, row no; outline `#_NS:29` (generated); menu items `#_NS:…` | `#AutomateTypePanelFilteredItem_ScrollView > AXOutline > AXRow > AXCell > #AutomateRobotProxyCell_Content > #AutomateRobot_TitleTextField` |
| 5 | Indicator rows | list yes, **0 rows**, though SMA and Aroon run on the chart; the "Show all algos" eye button responds to AXPress and to a click but changes nothing visible | – | – | as for cBots | as for cBots |
| 6 | Search in the Algo list | yes | value (empty), search button | AXConfirm, AXShowMenu; value settable. In the New algorithm window, setting AXValue of the template search field **filtered the list** (126 → 1 rows) | yes | `AXTextField[AXSearchField]#AutomateTypePanelItem_SearchField`; template search `#NewAlgorithmWizardPage_SearchField` |
| 7 | cBot instance: account, symbol, timeframe, state | yes | **yes, texts**: `#AccountSelectorItem_EnvironmentLabel` "Demo", `#AccountSelectorItem_AccountLabel` (masked), `#AccountSelectorItem_BrokerNameLabel`, `#SymbolSelectorMenu_SymbolNameLabel` "EURUSD", timeframe as two texts `#ChartFrameMenu_BorderlessStyleTypeLabel` "h" + `#ChartFrameMenu_ChartFrameDurationLabel` "1"; state: `AXCheckBox[AXToggle]#AutomateLocalFakeAlgoInstance_IsRunningImageButton` value 0 | **row selection failed every way**: AXSelected=true on the row (settable, returns 0), AXPress on the content (-25206), AXShowDefaultUI (0), and a real click on the row text: none selected it. The instance is a `LocalFakeAlgoInstance` (the cBot was never built), which may not be selectable at all; untested on a built cBot | yes (`AutomateLocalFakeAlgoInstance_*`) | `AXOutline > AXRow[1] > AXCell > #AutomateLocalFakeAlgoInstanceProxyCell_Content > #AutomateLocalFakeAlgoInstance_HeaderView > …` |
| 8 | Add instance ("New run"), local instance | yes | title "New run" | AXPress (reported **disabled**: no build) | yes | `AXRow[2] > AXCell > AXButton#AddRobotInstanceCell_AddButton`; new algo `#AutomateTypePanelItem_CreateAutomateTypeButton` (AXPress opened the "New algorithm" window **but returned -25205**) |
| 9 | Instance parameters | partly | the parameters popover shows only "No parameters defined" (`#RobotParametersPopup_NoParametersLabel`): parameters appear only after a successful build, and Build failed in the VM | the gear `#AutomateLocalFakeAlgoInstance_SettingsButton` AXPress opens an `AXPopover` (returned -25205 though it worked); AXCancel closes it | yes | `… #AutomateLocalFakeAlgoInstance_SettingsButton > AXPopover > #RobotParametersPopup_ScrollView` |
| 10 | Start/Stop of an instance (found, not pressed) | yes | description "play" (no title) | AXPress, reported **disabled** (the screenshot shows a green button); the row's context menu has "Start cBot instance"/"Stop cBot instance" (disabled), Load/Save parameters (disabled), "Start in external process" | yes for the button, menu items `#_NS:…` | `#AutomateLocalFakeAlgoInstance_StartButton`; "Stop all" `#AutomateTypePanelItem_StopAllButton` |
| 11 | Instance log (TradeWatch Algo tab) | yes | **the whole log is the value of one `AXTextArea`**; instance picker is an `AXMenuButton` whose title/value is "Simple Moving Average, EURUSD, h1" | tab header: **no action**, AXSelected not settable, only a click switches; picker: AXPress opens an `AXMenu`, `AXMenuItem` AXPress picks an instance (worked), AXCancel closes; Autoselect/Autoscroll checkboxes AXPress. The never-run cBot instance is not in the picker | yes | tab: `#TradeWatchTabHeader_StackView[value=Algo]` (all tabs share the id); log `#ArenaLog_ContentTextView`; picker `#ArenaLog_InstancesDropDownButton`; menu items `#OnMenuItemAction:` (shared); filter `#ArenaLog_SearchField`; Refresh/Clear/Show in folder `#ArenaLog_{Refresh,Clear,ShowInFolder}Button` (no title or description) |
| 12 | Code editor, Build, Automate | yes | **Monaco in a WKWebView**: `AXTextArea` (Monaco's input area, desc "Editor content;Press Alt+F1 for Accessibility Options.") whose value is **only a 493-character window of the source** (the first lines around the cursor), not the whole file; the rendered lines are one `AXStaticText` per visible block. Build Result: `#AutomateTypeBuildOutput_TitleTextField` "Build failed (1 errors)" and an error table with texts. Toolbar: Save, Copy, **Build** (help "Build cBot (updated since the last build)"), Project settings, Edit in Visual Studio Code, Public settings | Build: **AXPress works** (the build started and its result appeared); toolbar items AXPress; the editor area has AXPress/AXShowMenu | toolbar yes (`#BuildCommandWithHeaderChartGroupToolbarMenuItemIdentifier`, `#SaveCommandWithHeaderChartGroupToolbarMenuItemIdentifier`, …); editor container `#TopAutomateType_CodeEditor > #CodeEditor_WebView`; inside the web view only DOM ids (`dom#testToolsContainer`, `dom#testToolsInputContent`: an empty, 2x2 test-tools text area) | `#CodeEditor_WebView > AXGroup > AXScrollArea > AXWebArea > AXGroup[AXCodeStyleGroup] > AXTextArea` |

Indicator instances on the chart (Trade view, `00-trade`): the legends are readable texts
(`AXStaticText#IndicatorToolsPanel_IndicatorToolsPanelView` "Simple Moving Average (Close, 14, 0)", "Aroon (25)"); the
close button of an indicator panel is `AXButton#IndicatorPanel_IndicatorPanelView` with help "Close indicator" and AXPress.
The plot itself is an image (`#Chart_BackgroundImageView`).

## Web content

- Code editor: Monaco's accessibility layer, see #12. Reading the full source through AX is not possible; only the
  textarea window and the visible rendered lines.
- Help centre pane next to the editor (`#AutomateHelpCenter_HelpCenterWebView`): a WKWebView whose `AXWebArea` has the
  full page tree (links, headings, landmarks, texts with AXPress/AXShowMenu); most of the 473 nodes of `06-automate`.
- Algo home page (`#AutomateHomeViewController`): `AXWebArea` with no children; it stayed on a spinner in both VMs.

## Virtualization

- **Long list: the template list of the New algorithm window** (`08-template-list`, an NSTableView): `AXRows` 126,
  `AXVisibleRows` 10, and **all 126 rows are in `AXChildren`** with their name texts (`#GithubAlgorithm_TitleLabel`)
  and real frames far below the view (y up to 4262 in a 1080 pt screen). The AX tree is not virtualized here; a locator
  can find "Sample Trend cBot" (row 94) without scrolling, and `AXVisibleRows` tells what is on screen. Finding it by text
  took 0.9 s. `AXScrollToVisible` is not supported on these rows (-25206).
- Selecting a row of that list: AXSelected=true on the row is settable and returns 0, but nothing is selected; after
  filtering with the search field, **a click selected it** (the name field filled, Create became enabled) while
  `AXSelectedRows` still reported 0.
- Symbol panel outline: `AXRows` 17, `AXVisibleRows` 5, all 17 in the tree. Market Watch, All symbols: 5 group rows;
  `AXDisclosing=true` on a group expanded it (`AXRows` 5 → 12) although the call returned -25205. The demo server has
  only a few symbols, so All symbols is not a long list.

`scripts/probes/ax-dump.swift virt --path <list path> [--scroll-last]` reproduces the counts.

## Unexpected

- The left menu (Trade, Copy, Algo, Invite, Analyze) and the TradeWatch tab headers have no AX action at all; the only
  route is a real click. On Windows Invoke returned OK and did nothing; on Mac AXPress is honestly unsupported (-25206).
- **AX result codes cannot be trusted either way.** Success that does nothing: AXSelected on menu items, tab headers,
  template rows and instance rows (settable or not). Errors that worked: AXPress on New (-25205, the window opened),
  AXPress on the instance gear (-25205, the popover opened), AXDisclosing (-25205, the group expanded). A driver has
  to re-read the tree after every action.
- `AXSelectedRows` stayed 0 after a click had visibly selected a template row.
- The created instance's Start button is reported `disabled` while it is drawn green.
- **Build fails in the VM**: "Error: The build host process stopped unexpectedly before the build completed." twice;
  `algohost.netcore` (inside the app bundle) aborts with SIGABRT, two crash reports in `~/Library/Logs/DiagnosticReports`.
  So parameters and a real (non-fake) instance could not be probed. This looks like an image problem, not an AX one.
- AXIdentifiers are not unique: all left-menu items share `#MergedMenuItem_HeaderTitle`, all TradeWatch tabs share
  `#TradeWatchTabHeader_StackView`, all instance menu items share `#OnMenuItemAction:`; context menu items, some
  lists and tables only have generated ids (`#_NS:29`, `#_NS:203`). A locator needs id + value/title.
- Toolbar items expose custom actions whose names are multi-line strings ("Name:Move next\nTarget:0x0\nSelector:(null)").
- When a VM started, the frontmost app was `AccessibilityUIServer` or Finder, not cTrader; the first CGEvent click went
  through anyway. No probe action stole focus (frontmost before and after every action and dump was cTrader; opening
  the New algorithm window and the confirmation sheet moved focus inside cTrader, as expected).
  `NSRunningApplication.activate()` from the probe did not bring cTrader forward.
- Speed: a full Trade-window dump (825 nodes, about 18 attributes each) took 6.2 s; a `find` over the whole Trade
  window 3.5-4.4 s; the Algo view is small (45-150 nodes, 0.06-0.25 s); the 126-row template list 1.8 s.
  No hangs, no AX timeouts, one `kAXErrorInvalidUIElement` during the Trade dump.
- The window title and the app's display name carry the broker/login name; they are masked in the dumps.
