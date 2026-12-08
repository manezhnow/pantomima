# Stack bake-off: driver spec

Two drivers are built to this one spec: `driver-rust/` (stack R) and `driver-dotnet/` (stack N).
Both are judged by the same C# client (`client/`), the same NUnit suite (`tests/`) and the same
benchmark harness (`bench/`). Nothing in `client/`, `tests/`, `bench/` or `fixtures/` may be changed by
a driver author: if the spec is unclear, implement the most literal reading and write it down in your
driver's `NOTES.md`.

The spike is a thin, honest slice of the ADR 0006 architecture, not a toy: a pure decision core, an
imperative shell that owns waiting, a platform port with a Windows (UIA) and a macOS (AX) adapter, and
two inbound adapters (JSON-RPC and MCP). It must work on real apps (WPF, AppKit, cTrader).

## 1. Process and transport

- One executable per stack and OS. Command lines:
  - `<driver> rpc` (default when no argument): JSON-RPC 2.0 over stdio.
  - `<driver> mcp`: an MCP server over stdio (section 6).
- Framing: one JSON message per line (newline-delimited JSON), UTF-8, both directions. No `Content-Length`
  headers. stderr is free for logs.
- Requests are handled one at a time, in order. Closing stdin ends the driver: it closes every app it
  launched (section 3) and exits with code 0. Invalid JSON or invalid UTF-8 gets a JSON-RPC error
  (`-32700`), never a crash or exit.
- Unknown method: `-32601`. Bad params: `-32602`. Domain errors: code `-32000` with `data` (section 5).

## 2. Architecture rules (checked by the bake-off)

Lay the code out in these rings; dependencies only point inward:

| Ring | Contains | May depend on |
| --- | --- | --- |
| model | wire types: Node, Role, Selector, errors, results | serialization library only |
| ports | the `Platform` trait/interface, `Clock`, NodeId, ReadSpec, Delivered/proof | model |
| engine | pure decisions (match, strict, actionable, effect check) + shell (wait loops with a deadline) | model, ports |
| platform-windows, platform-macos | adapters implementing ports | model, ports, OS interop |
| rpc, mcp | inbound adapters | model, engine |
| driver | composition root: picks the adapter for the OS, wires everything, ~150 lines max | all |

Rules, enforced by a check you write and run in CI (`check-arch` command or test):

1. The ring table above holds (crate / project references).
2. model, ports and engine do not read the clock or sleep (`Instant::now`, `thread::sleep`,
   `DateTime.Now`, `Stopwatch`, `Thread.Sleep`, `Task.Delay`...) and do no I/O and no OS interop. Time comes
   through the `Clock` port.
3. Adapters never wait for an effect: no sleeps/polling in platform-* except input pacing, marked with a
   `// pacing:` comment.
4. `unsafe` (Rust) / `unsafe` + `DllImport`/`LibraryImport`/COM imports (C#) appear only in platform-*.

Write the check so a pull request that breaks any rule fails. Keep it in `check-arch/` or as a test.

## 3. Methods

All `timeoutMs` default to 5000. A call never takes longer than its timeout plus 500 ms.

### `hello` → `{ name, version, stack, platform, capabilities }`
`stack` is `"rust"` or `"dotnet"`; `platform` is `"windows"` or `"macos"`; `capabilities` is a string list
of the methods below that work on this platform.

### `app.launch { path, args?: string[], timeoutMs? }` → `{ appId, pid }`
- Windows: `path` is an `.exe`. Start it, then wait until it has a visible top-level window.
- macOS: `path` is an `.app` bundle or an executable. For a bundle, run
  `Contents/MacOS/<CFBundleExecutable>` directly as a child process (so the pid is known), then wait
  until AX reports at least one window for that pid.
- `appId` is an opaque string. The driver remembers apps it launched.

### `app.attach { pid }` → `{ appId }`
Attach to a running process the driver did not launch. It is never closed by the driver.

### `app.close { appId, timeoutMs? }` → `{}`
Graceful first (Windows: `WM_CLOSE` to its top-level windows; macOS: `SIGTERM`, or `kAXCloseButton`
press), then kill after the timeout. Only apps this driver launched may be closed; others → error
`not_owned`.

### `snapshot { appId, depth?: int, props?: string[], maxNodes?: int }` → `{ tree, nodeCount, elapsedMs }`
- Reads every top-level window of the app. `tree` is a synthetic root
  `{ role: "application", name: <process name>, children: [windows...] }`.
- `props` limits what is read (default all): `name`, `testId`, `value`, `enabled`, `checked`, `bounds`,
  `focused`, `offscreen`. `role` and `ref` are always present. Properties not asked for are not read
  from the OS at all: this is the ReadSpec rule.
- Windows: one `FindAll`/`BuildUpdatedCache` with a `CacheRequest` (TreeScope Subtree, the asked
  properties, control view) per window, not an element-by-element walk.
- macOS: `AXUIElementCopyMultipleAttributeValues` per element (one call per element for all asked
  attributes plus children).
- `ref` is `"e1"`, `"e2"`... valid until the next snapshot of the same app.
- `elapsedMs` is the driver's own wall time for the call.

Node: `{ ref, role, name?, testId?, value?, enabled?, checked?, bounds?: {x,y,w,h}, focused?, offscreen?, children: [] }`.

Roles (normalized, lowercase): `application, window, button, checkbox, textbox, text, list, listitem,
table, row, cell, tab, tabitem, menu, menubar, menuitem, combobox, slider, group, image, scrollbar, other`.
Map UIA ControlType and AXRole to these; anything else is `other`. Keep the mapping in one table.

`testId` is UIA `AutomationId` / AX `AXIdentifier`. `name` is UIA `Name` / AX `AXTitle`, falling back to
`AXDescription`, then `AXLabel`-like attributes. `value` is UIA `ValuePattern.Value` (or `Name` for
`text`) / AX `AXValue` as string. `checked` from `TogglePattern` / `AXValue` of a checkbox.

### Selectors
`{ role?, name?, testId?, text? }`, all optional, combined with AND. `name` and `testId` are exact,
`text` is a case-sensitive substring of `name` or `value`. At least one field is required. The search
covers every top-level window of the app. Matching is a pure engine function over read nodes.

### `locator.count { appId, selector }` → `{ count }`
No waiting. Read with a ReadSpec that has only what the selector needs (for a `role`-only selector,
only roles are read).

### `locator.click { appId, selector, timeoutMs? }` → `{ route, effect }`
- Wait (engine, up to the deadline) until exactly one element matches and it is enabled and not
  offscreen. More than one match → fail at once with `strict` (no waiting). Zero or disabled →
  keep waiting, then `timeout` with the last observation.
- Semantic routes only, in this order: `InvokePattern`, `TogglePattern`, `SelectionItemPattern.Select`,
  `ExpandCollapsePattern` (Windows); `AXPress`, then `AXPick`/`AXRaise` where relevant (macOS). No route →
  `no_semantic_route`. Never move the cursor, never activate or focus the window.
- `route` is `"invoke" | "toggle" | "select" | "expand" | "press"`.
- `effect`: the adapter returns a proof (what should change: e.g. the toggle state flips, selection is
  set); the engine re-reads until the proof holds or a short effect window (min(1000 ms, remaining
  deadline)) ends: `"confirmed"` or `"unverified"`. For invoke/press there is no generic proof:
  `"unverified"` is fine.

### `locator.fill { appId, selector, value, timeoutMs? }` → `{ route, effect }`
Same waiting and strictness as click. Set the value through `ValuePattern.SetValue` / `AXValue`
(route `"value"`). Proof: the element's value equals `value`. On WPF a `TextBox` bound with
`UpdateSourceTrigger=PropertyChanged` updates its view model at once.

### `locator.expect { appId, selector, condition, expected?, timeoutMs? }` → `{ elapsedMs }`
Conditions: `visible` (exactly one match, not offscreen), `hidden` (zero matches, or all offscreen),
`enabled`, `text` (the single match's `name` or `value` equals `expected`), `count` (`expected` is the
number as a string; count equals). Retries in the engine until the deadline. Strict violation on
`visible`/`enabled`/`text` fails at once. Timeout error carries the last observation in `data`.

### `window.screenshot { appId }` → `{ pngBase64, width, height }`
The app's frontmost window, captured without bringing it forward (Windows: `PrintWindow` with
`PW_RENDERFULLCONTENT`; macOS: ScreenCaptureKit or `CGWindowListCreateImage`).

### `system.foreground {}` → `{ pid, title, cursorX, cursorY }`
The foreground window's process and title, and the cursor position. Used to prove that actions do not
steal focus or move the cursor.

### `driver.stats {}` → `{ rssBytes, handleCount? }`
The driver's own resident memory (and Windows handle count). Used for leak checks.

## 4. Engine behaviour

- One wait loop in the shell: read → decide → act or sleep through `Clock` → repeat until the deadline.
  Poll interval 50 ms. Every read in a loop is fresh (no stale cache across iterations).
- Decisions are pure functions of read data and are unit-tested without an OS and without real time
  (a fake clock and a fake platform). Minimum unit tests: strict with 0/1/2 matches, disabled then
  enabled within the deadline, deadline expiry, proof confirmed and not confirmed, selector matching.
- A busy app (UIA timeout / `kAXErrorCannotComplete`) is retried until the deadline, not reported as
  "not found". UIA connection timeout and AX messaging timeout are set from the remaining deadline.

## 5. Errors

JSON-RPC error `-32000`, `data: { kind, message, hint?, candidates?, last? }`.
`kind`: `strict`, `timeout`, `not_found`, `not_actionable`, `no_semantic_route`, `app_not_found`,
`not_owned`, `stale_ref`, `unsupported`, `platform`.
`candidates` (for `strict`): up to 5 `{ role, name, testId }` of the matches.

## 6. MCP (`<driver> mcp`)

Use the official MCP SDK of your language (Rust: `rmcp`; C#: `ModelContextProtocol`). stdio transport.
Tools (they call the same engine as JSON-RPC, never the RPC layer):

| Tool | Input | Output (text) |
| --- | --- | --- |
| `launch` | `{ path }` | `appId` and pid |
| `snapshot` | `{ appId }` | An indented text tree, one node per line: `- role "name" [testId=..] [value=..] [disabled] [checked] [ref=eN]` |
| `click` | `{ appId, ref }` | route and effect, or the error kind + message |
| `fill` | `{ appId, ref, value }` | same |
| `screenshot` | `{ appId }` | an image content block (PNG) |

Refs from the last `snapshot` resolve to the exact element (keep a ref → native element map); a ref from
an older snapshot → `stale_ref`.

## 7. Build and delivery

- Stack R: `cargo build --release`; one binary `pantomima-spike` per target. Targets: `x86_64-pc-windows-msvc`
  or `aarch64-pc-windows-msvc`, `aarch64-apple-darwin`.
- Stack N: `dotnet publish -c Release -r <rid> --self-contained -p:PublishSingleFile=true`; RIDs
  `win-arm64`/`win-x64`, `osx-arm64`. Also try `-p:PublishAot=true` and record what happens in `NOTES.md`.
- Both: the platform code must type-check from Linux (`cargo check --target ...` /
  `dotnet build` with `EnableWindowsTargeting`), and the core unit tests and the arch check run on Linux.
- A `NOTES.md` in your driver folder: what you built, what does not work, every place you read the spec
  your own way, and an effort log (wall time, notable dead ends).

## 8. Prior art you may read (both stacks get the same access)

- Platform facts: `docs/` and `crates/pantomima-backend-*/src` of this repo (Pantomima D, Rust) and
  `pantomima/history/` notes. Read them for facts about UIA/AX behaviour. Do not copy D's structure: the
  ring layout above is the target.
- FlaUI (stack N may depend on `FlaUI.UIA3`); the `uiautomation` / `windows` crates (stack R may depend on
  `windows`; do not depend on `uiautomation`).
