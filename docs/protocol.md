# Pantomima driver protocol (draft, version 1)

Clients talk to `pantomima-driver` with [JSON-RPC 2.0](https://www.jsonrpc.org/specification),
one JSON object per line over the driver's stdin and stdout. The driver logs to stderr only.

The Rust types in `crates/pantomima-protocol` are the source of truth, params included. They
generate [`protocol/pantomima.schema.json`](../protocol/pantomima.schema.json), a JSON Schema
(2020-12) of every method's params and result, the error data and all shapes, which a test keeps
up to date. The TypeScript copy lives in `packages/pantomima/src/protocol.ts` and the C# copy in
`clients/dotnet/src/Pantomima/Protocol.cs`; both clients' tests check them, and the methods they
call, against the schema. New clients can generate their types from it.

## Starting the driver

```text
pantomima-driver [--backend auto|mock|windows-uia|macos-ax|linux-atspi] [--fixture PATH]
```

`auto` picks the backend for the current OS. `mock` serves a JSON fixture
(see `fixtures/notepad.json`) and runs anywhere. If the backend cannot start, the driver
prints the reason to stderr and exits with code 2.

With `PANTOMIMA_TRACE=<file>` (or `stderr`) the driver appends one JSON line per request:
`{ method, selector, ok, ms, backendMs, otherMs, backend: { <method>: { calls, ms, nodes } } }`.
`backend` is the time spent in each backend method (tree reads, actions); `otherMs` is the rest
(engine polling and waits). The dogfood harness turns it on and adds the lines up per step.

## Methods

| Method | Params | Result |
| --- | --- | --- |
| `hello` | none | `{ protocolVersion, driverVersion, backend, platform }` |
| `windows.list` | none | `ElementInfo[]` for top-level windows and dialogs |
| `app.launch` | `{ path, args?, cwd?, env?, timeoutMs?, waitForWindow?, detach? }` | `{ pid, window? }` |
| `app.close` | `{ pid }` | `{ exitCode }` (`null` when killed by a signal) |
| `snapshot` | `{ scope?: selector, depth?: number }` | `{ snapshotId, text }` |
| `inspect` | `{ scope?: selector, depth?: number, ignorePids?: number[] }` | `Inspection` (see below) |
| `recorder.start` | `{ ignorePids?: number[] }` | `null`; starts recording what a person does |
| `recorder.poll` | none | `RecordedAction[]` since the last poll (see below) |
| `recorder.stop` | none | `null` |
| `locator.count` | `{ selector }` | `number` |
| `locator.info` | `{ selector, timeoutMs? }` | `ElementInfo` of the single match; waits for a match like actions do, `timeoutMs: 0` reads once |
| `locator.click` | `{ selector, button?: left\|right\|middle, clickCount?: 1-3, timeoutMs? }` | `ActionResult` |
| `locator.hover` | `{ selector, timeoutMs? }` | `ActionResult` |
| `locator.scroll` | `{ selector, deltaX?, deltaY?, timeoutMs? }` | `ActionResult`; deltas are wheel notches, positive is right and down |
| `locator.dragTo` | `{ selector, target: selector, timeoutMs? }` | `ActionResult` |
| `locator.fill` | `{ selector, text, timeoutMs? }` | `ActionResult` |
| `locator.press` | `{ selector, key, timeoutMs? }` | `ActionResult` |
| `element.screenshot` | `{ selector, timeoutMs? }` | `Screenshot` of the single match's bounds |
| `window.screenshot` | `{ selector, timeoutMs? }` | `Screenshot` of the top-level window or dialog the selector matches |
| `locator.select` | `{ selector, timeoutMs? }` | `ActionResult` |
| `locator.selectOption` | `{ selector, option, timeoutMs? }` | `ActionResult` |
| `locator.expand` | `{ selector, timeoutMs? }` | `ActionResult` |
| `locator.collapse` | `{ selector, timeoutMs? }` | `ActionResult` |
| `locator.waitFor` | `{ selector, state?: attached\|detached\|visible\|hidden, timeoutMs? }` | `null` |
| `shutdown` | none | `null`, then the driver exits |

Actions wait up to `timeoutMs` (default 5000) for exactly one match that is visible and
enabled. More than one match fails at once with `strict_mode_violation`.

`app.launch` starts the program and, unless `waitForWindow` is `false`, waits up to
`timeoutMs` (default 30000) for a visible top-level element owned by the new process.
Launched apps belong to the driver: `app.close` stops one, and the driver stops the rest when
it shuts down. `detach: true` leaves the app running and out of the driver's hands. A launcher
that exits successfully before showing a window may have handed off to another process
(`calc.exe` on Windows starts the Store Calculator; the Store Notepad passes a new window to
the Notepad that is already running): the driver then waits for a top-level window that was
not shown before the launch (by process, title and place), preferring one of a process that
showed none, and returns that window's process `pid`; the result then has `handedOff: true`.
If that process showed no window before the launch, the driver owns it: `app.close` and
shutdown end it by pid (`taskkill`, then `taskkill /F` after 2 s; `SIGTERM`, then `SIGKILL`
elsewhere). If it was already running, such as the Notepad holding the user's tabs, the
driver leaves it alone and `app.close` refuses it. Any other app that opens a window during
the wait, such as an updater, could be taken for it. A launcher that stays up
while another process opens the window (the Store Notepad's first start) is handled the same
way after 0.5 s, but only for a new process whose window title contains the program's name
(`notepad` for `notepad.exe`); a splash window that a helper process of the app opens first, or the window of a second launch of the same program, can be taken for it. A hand-off that opens no new window (a tab in an existing
one) fails once `timeoutMs` runs out; `windows.list` finds the window. A macOS app bundle path
(`/System/Applications/TextEdit.app`) runs the executable inside it, named by its Info.plist
`CFBundleExecutable`, so the driver owns the process.

`ElementInfo.pid` is the owning process id, where the platform reports one.

`locator.press` takes a key or a chord: `Enter`, `Tab`, `Escape`, `Backspace`, `Delete`,
`Insert`, `Space`, `Home`, `End`, `PageUp`, `PageDown`, `ArrowLeft`/`Up`/`Right`/`Down`,
`ContextMenu`, `F1` to `F24`, a single character, or modifiers (`Mod`, `Ctrl`, `Shift`,
`Alt`/`Option`, `Meta`/`Cmd`/`Win`/`Super`) joined with `+` (`Mod+S`, `Shift+Tab`, `Mod++`).
`Mod` is Ctrl on Windows and Linux and Cmd on macOS. With a modifier, a letter names its key
(`Mod+S` is not `Mod+Shift+S`); on its own, `A` types a capital A. An unknown key or modifier
is `invalid_params`; a key the platform can't send yet (macOS: `Insert`, `ContextMenu`,
`F13` and up; Windows: `ContextMenu`) is `unsupported`. The element gets keyboard focus first, unless it
already has it. On Linux, keys go through the AT-SPI registry, which needs X11 with XTest.
On macOS, keys are posted to the app's process (`background_input`), except in a sheet
such as a save panel: a sandboxed app's panel is drawn by another process, so the app is
raised and the keys go to the HID stream (`foreground_input`).

`locator.fill` on a slider takes a number as its text (`"75"`) and sets the slider's value.
A slider's `ElementInfo.value` is that number as a string, and a combobox's value is its
selected option.

On Windows, `locator.fill` on the file name box of an Open or Save as dialog types the text
(Ctrl+A, then the characters in one `SendInput` call), so its route is `foreground_input`.
The Windows 11 dialog shows a Value pattern fill but saves under its default name.

`locator.select` selects a list item, table row, tab or tree item: UIA SelectionItem, AT-SPI
Selection on the parent, `AXSelected` (or a press, for tabs) on macOS.
`locator.selectOption` selects the child with exactly the name `option` inside a combobox,
list or tab list. A combobox or macOS pop-up button whose options only exist while it is open
is opened for the choice and closed again. An unknown option fails with `not_actionable`, and
the hint lists the options.

`locator.expand` and `locator.collapse` open and close comboboxes, menus and tree items
(UIA ExpandCollapse, `AXExpanded` or the pop-up menu on macOS, AT-SPI actions on Linux).
They report `confirmed` once `states.expanded` reads back as asked. Closing a GTK menu
sends Escape, so that one reports `foreground_input`. An element that cannot expand fails
with `unsupported`.

`ActionResult` is `{ route, effect }`:

- `route`: `semantic` (an accessibility action), `background_input` (synthesized input
  delivered to the app without taking focus or moving the cursor) or `foreground_input`
  (real input the user would notice: keys to the focused element, or a click that moves
  the cursor).
- `effect`: `confirmed` (read back from the tree), `unverifiable` or `suspected_noop`. Before
  reporting `suspected_noop` for a click on a checkable element, a fill, a select, an expand
  or a collapse, the engine re-reads the element every 25 ms for up to 1.5 s (never past the
  call's timeout) and reports `confirmed` once the change shows: the check state flips, the
  value equals the text (or reads back as one mask character per typed character), the item
  is selected, or the expanded state is the requested one. A real no-op therefore costs up to
  1.5 s more than the backend's own wait.

`locator.click` uses the element's accessibility action (UIA Invoke, Toggle, SelectionItem
or ExpandCollapse; AXPress; an AT-SPI action) when it has one. An element without one, such
as a custom control with only a click handler, is clicked with the pointer at the centre of
its bounds:

| Platform | Input | Route |
| --- | --- | --- |
| Windows | `SendInput` (the cursor moves) | `foreground_input` |
| macOS | `CGEventPost` to the HID stream after raising the app (the cursor moves) | `foreground_input` |
| Linux (X11) | `DeviceEventController.GenerateMouseEvent`, injected with XTest: a move, 50 ms for the app to see it (GTK 4 picks the target from motion), then the click | `foreground_input` |

The click fails with `not_actionable` when the element reports no bounds, its centre is
off-screen (on Linux: outside its window), or a hit test finds another element on top
(Windows and macOS; AT-SPI hit tests ignore z-order, so Linux cannot check this).

On Windows a click on a list, tree or grid item that can be selected selects it (and focuses
it), like a single click, instead of invoking it: Invoke on those is a double click, which
opens the file in 7-Zip or Explorer. On Linux a click on a table row whose parent has the
AT-SPI Selection interface selects it the same way, through Selection.

On Linux, `locator.select` uses the parent's AT-SPI Selection. A GTK 4 list view selects by
the row's place in its whole model, so a row scrolled into view would select another one:
when the row is not selected afterwards, that is undone and the row is clicked with the
pointer (`foreground_input`).

A click on the title of an open GTK 3 menu closes it (with Escape), as a real click does.

Before any action (and a screenshot), an element that is scrolled out of view is scrolled
into view once: when it is not visible, or when its pointer target is off-screen. This uses
UIA ScrollItem, AXScrollToVisible or AT-SPI `Component.ScrollTo`. An element the platform
cannot scroll fails as before. Items a virtualized list has not created yet are not in the
tree at all, so they are still not found.

Known issue: in a GTK 4 list view scrolled far down (row 750 of 1500 in the zenity dogfood,
after about 780 wheel notches), a click on a row may select nothing, by `SelectChild` or by
the pointer. It happens only on the CI runners (Ubuntu 24.04, GTK 4.14, Xvfb with openbox),
not on the same versions locally. The click reports `suspected_noop`.

On Windows an editable UIA Document (Value pattern, not read-only), such as the RichEdit
editor of the new Notepad, has role `textbox`. A read-only one, such as a browser page, stays a
`pane`.

On Linux, GTK 4 answers AT-SPI screen extents with (0, 0) for every element, so for GTK 4
apps the driver reads window extents and adds where the window's content starts on screen,
from X11 (`_NET_WM_PID` and the title pick the window, `_GTK_FRAME_EXTENTS` the shadow). Under
Wayland that is not known, and GTK 4 bounds stay relative to the window.

GTK 4 apps on Linux differ from GTK 3 in what AT-SPI shows, and the driver evens that out:

- Roles carry ARIA names (`generic`, `text box`, `tab panel`, `menu item radio`...), which map
  to the same roles as their GTK 3 counterparts.
- Popover menu items and list rows often have no name. An element without a name takes the
  names of what labels it (the LABELLED_BY relation), and a list item, menu item, tree item,
  tab, row or cell without either takes the labels inside it.
- `GetText(0, -1)` answers with nothing, so text is read up to the character count.
- There is no `GrabFocus`. `locator.press` clicks an editable text to focus it, and otherwise
  sends the key to whatever has the focus in the element's window.
- A drop-down (GtkDropDown) has no Selection interface. `locator.selectOption` opens its popup
  and moves to the option with the arrow keys, watching the focused row, then presses Enter
  (`foreground_input`). A click on the drop-down opens its popup, and a click on a row of the
  popup chooses that row the same way, since the popup's screen position is not known. The
  drop-down's value is the label on its button.

On Linux, keys (`locator.press`) first make the element's window the active one over X11
(`_NET_ACTIVE_WINDOW`, or the input focus without a window manager) when the X input focus is
elsewhere: a dialog the app opened is not always made active by the window manager. Keys on a
menu or menu item go to the open menu, which holds the keyboard.

A key also waits until 300 ms after the last click or fill: a GTK button emits `clicked` 250 ms
after its AT-SPI click, so a key sent right away landed first, and Enter right after filling
the file chooser's name did not save.

On Linux a showing menu item (`menu item`, `check menu item`, `radio menu item`) is clicked
with the pointer (`foreground_input`), not with its AT-SPI action: GTK 3 runs the command
inside the action call, so a command that opens a modal dialog (File > Save As...) blocked the
call and left the app answering no AT-SPI call until the dialog closed. A hidden menu item, or
one without bounds, still uses its action.

### Pointer gestures

Some gestures only a pointer can make, so these always use pointer input at the centre of
the element, never an accessibility action, with the same checks as the click fallback:

- `locator.click` with `button: "right"` or `"middle"`, or `clickCount` 2 or 3 (a double or
  triple click). A plain left click (`clickCount: 1`) still prefers the accessibility action.
- `locator.hover` moves the pointer onto the element and leaves it there.
- `locator.scroll` turns the wheel over the element, one event per notch. At least one of
  `deltaX` and `deltaY` must be non-zero, and each is at most 100.
- `locator.dragTo` presses the left button on the element, moves in steps to the centre of
  the element `target` matches, and releases there. Both must be single, visible and enabled
  matches, found within the one `timeoutMs`. The button is released even if a move fails.

| Platform | Input | Route |
| --- | --- | --- |
| Windows | `SendInput`: moves, button events, `WHEEL`/`HWHEEL` (the cursor moves) | `foreground_input` |
| macOS | mouse and line-unit wheel events posted to the HID stream with `CGEventPost`, after raising the app and window (the cursor moves) | `foreground_input` |
| Linux (X11) | `DeviceEventController.GenerateMouseEvent` (`abs`, `b<n>p/r/c`), injected with XTest; the wheel is buttons 4 to 7 | `foreground_input` |

The effect is `unverifiable`: whatever the gesture does is up to the app, so read the
result back with `locator.info` or `locator.waitFor`.

## Screenshots

`element.screenshot` and `window.screenshot` wait up to `timeoutMs` (default 5000) for
exactly one visible match with bounds, like actions do; disabled elements are fine.
`window.screenshot` only takes a top-level window or dialog (start the selector with
`window=` or `app=`) and fails with `invalid_params` otherwise. The result is:

```json
{ "mimeType": "image/png", "data": "<base64>", "width": 160, "height": 48, "scale": 2,
  "bounds": { "x": 120, "y": 500, "width": 80, "height": 24 } }
```

`width` and `height` are the image size in pixels, `scale` is image pixels per unit of
`bounds` (2 on a Retina display, where bounds are in points) and `bounds` is the area
captured, in the coordinates of `ElementInfo.bounds`. An element that sticks out of its
window, or off the screen, is cut to the visible part.

| Platform | How | Notes |
| --- | --- | --- |
| Windows | `PrintWindow` of the element's top-level window, cropped; `BitBlt` from the screen as a fallback | Covered windows are captured as they are. The driver is per-monitor DPI aware, so bounds are physical pixels |
| macOS 14+ | ScreenCaptureKit (`SCScreenshotManager`) of the element's window, cropped | Covered windows are captured as they are. Needs the Screen Recording permission |
| Linux | X11 `GetImage` of the element's screen extents on the root window | Whatever covers the element shows. Wayland is not supported yet |

## Selectors

```text
role=button[name="Save"]              exact name
role=button[name~="save"]             name contains, case-insensitive
role=window[name~="Notepad"] >> role=textbox
text="Welcome"   text~="welcome"      match on the accessible name
testid=saveButton                     AutomationId / AXIdentifier / accessible-id
role=listitem >> nth=2                pick one match; negative counts from the end
ref=s3e12                             a ref from the latest snapshot
window="Untitled - Notepad"           a top-level window or dialog by title; window~= contains
app=4242 >> role=button               top-level windows and dialogs of one process
role=window[pid=4242]                 elements owned by one process
```

`ref=`, `window=` and `app=` must come first in a selector. `window=` and `app=` only
check top-level elements, and leave out hidden ones when a visible one matches too (apps
keep invisible top-level windows around, such as the Store Notepad and Character Map on
Windows 11), so they are much cheaper than `role=window[name=...]`, which
searches every subtree. Modal and owned dialogs count as top-level everywhere: on Windows,
where UI Automation puts an owned dialog (Font, Save As, "Save changes?") under its owner
window, it is listed both there and among the top-level windows, just before its owner.
So are owned menus, and the popup windows in which WinUI 3 and XAML apps (the Windows 11
Notepad) draw a context menu or flyout. The XAML `Popup` element at the root of such a menu
reports itself offscreen with empty bounds; the Windows backend counts it as visible, so the
menu under it is.
On macOS each app's menu bar is the last child of each of the app's windows, because it
belongs to the application and not to a window: use
`app=4242 >> role=menuitem[name="Make Plain Text"]`. It is visible only while its app is
frontmost.

Roles are a normalized, ARIA-based vocabulary shared by every platform. See `Role` in
`crates/pantomima-protocol/src/lib.rs`.

Grids and lists that virtualize (a WPF `DataGrid`, a virtualizing `ListBox`) build only the
rows on screen; the others are not in the tree. A `row`, `listitem` or `treeitem` part
with an exact name (`role=row[name="…"]`) inside a `table`, `list` or `tree` also asks that
container for its items by name (UI Automation `ItemContainerPattern`, Windows only for now),
so a row scrolled out of view is found, counted for strictness, and scrolled into view by an
action. A query itself never scrolls. Matches found this way come after the ones in the tree,
and at most 20 are returned per container. `text=`, `name~=`, or a part with no name still
sees only the rows on screen.
On Windows a UI Automation `DataItem` (a grid row, a row of a details list) has the role
`row`, as table rows have on macOS and Linux.

## Snapshots

```yaml
- window "Untitled - Notepad" [ref=s1e1]:
  - textbox "Text editor" [ref=s1e2]: "hello"
  - button "Save" [ref=s1e3]
  - button "Cancel" [disabled] [ref=s1e4]
```

Only visible elements appear. A ref carries the id of its snapshot (`s1`), and a ref from
an older snapshot fails with `stale_ref` instead of acting on the wrong element.

## Inspections

`inspect` is a snapshot of one window (the focused one, or `scope`) that also suggests a
selector for every element: the shortest that matches it and nothing else right now,
checked against the whole window, hidden elements included. In order of preference: a
test id, a role and name, a role; then the same under the nearest ancestor that has a
unique selector; then `nth=`. Selectors start from the window: `window="Title"` when the
title is unique among top-level windows, otherwise `app=<pid>` or the title with `nth=`.

```json
{
  "snapshotId": "s4",
  "window": { "role": "window", "name": "Untitled - Notepad", "pid": 101, "states": { "...": "..." } },
  "elements": [
    { "ref": "s4e1", "depth": 0, "selector": "window=\"Untitled - Notepad\"", "info": { "...": "..." } },
    { "ref": "s4e7", "depth": 2, "selector": "window=\"Untitled - Notepad\" >> testid=save", "info": { "...": "..." } }
  ],
  "text": "- window \"Untitled - Notepad\" [pid=101] [ref=s4e1]  → window=\"Untitled - Notepad\"\n..."
}
```

`elements` lists visible elements in tree order, cut at `depth`; `text` is the same tree as
an outline, each line ending with the selector relative to the window. Its refs replace the
previous snapshot's. The focused window is the platform's (`GetForegroundWindow`, the
focused application's `AXFocusedWindow`, the AT-SPI window with the `active` state), or
else the first visible window that reports focus, or else the first visible window. While
a window of a process in `ignorePids` has focus (the terminal running the inspector), the
window inspected last is inspected again; with none, `window` is absent and `elements` empty.

## Recording

Between `recorder.start` and `recorder.stop` the driver listens to what a person does in
any app, except in processes listed in `ignorePids` (the recorder's own terminal), and
`recorder.poll` returns it as actions on selectors chosen the way `inspect` chooses them:

```json
[
  { "action": "fill", "selector": "window=\"Untitled - Notepad\" >> testid=editor", "value": "hello", "info": { "...": "..." } },
  { "action": "click", "selector": "window=\"Untitled - Notepad\" >> testid=save", "info": { "...": "..." } }
]
```

Clicks are left button presses and releases at about the same point, on the element
under the press: from a low-level mouse hook and `ElementFromPoint` on Windows, a
listen-only `CGEventTap` and `AXUIElementCopyElementAtPosition` on macOS, and the X
RECORD extension (or the AT-SPI registry's `mouse:button` events) with
`GetAccessibleAtPoint` on Linux. Text edits come from UI Automation `Value` property
changes, `AXValueChanged` notifications and AT-SPI `object:text-changed` events; several
edits of one field in a row become one `fill` with the latest text. Key presses are not
recorded yet. Polling while not recording fails with `invalid_params`.

## Errors

Errors use JSON-RPC codes (`-32700` parse, `-32601` unknown method, `-32602` invalid
params, `-32000` engine errors) and always carry `error.data`:

```json
{
  "kind": "strict_mode_violation",
  "candidates": [{ "role": "button", "name": "Save", "states": { "visible": true, "enabled": true } }],
  "hint": "narrow the selector, for example with an exact name, a parent, or nth="
}
```

`kind` is one of `invalid_selector`, `timeout`, `strict_mode_violation`, `stale_ref`,
`not_actionable`, `unsupported`, `backend`, `invalid_params`, `method_not_found`.

## Sessions

A session (`pantomima session start`, or `serveSession` in the TypeScript package) keeps
one driver running for many short-lived clients. It listens on a per-user socket: a Unix
socket at `$XDG_RUNTIME_DIR/pantomima-<user>/<name>.sock` (or under the temp directory) in
a directory only that user can open, or the named pipe `\\.\pipe\pantomima-<user>-<name>`
on Windows. Clients speak the same protocol as to the driver; the session forwards each
request to its driver and the reply back, so refs and launched apps outlive any one client.

The session answers these itself, and never passes them on:

| Method | Params | Result |
| --- | --- | --- |
| `shutdown` | none | `null`, then the session closes this client's connection; the driver and its apps keep running |
| `session.info` | none | `{ name, pid, backend, clients, startedAt }` |
| `session.stop` | none | `null`, then the session shuts down its driver (closing the apps it launched) and exits |

Every other `session.*` name is reserved for the session. A session also stops after 30
minutes with no client connected.

## Not in version 1 yet

Tree-change diffs after actions, and pointer input at an offset from the centre or at
screen coordinates.
