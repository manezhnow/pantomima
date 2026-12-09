# Stack N (.NET) driver: notes

`pantomima-spike` in C#/.NET 10: one project per ring, the arch check as a test project, a fake
platform that runs the whole driver end to end on Linux. Everything here was built and tested on a
Linux container. **The Windows and macOS adapters compile but have never run.** The real-OS runs come
later.

## Layout

| Ring (SPEC §2) | Project | References |
| --- | --- | --- |
| model | `src/Pantomima.Model` | (System.Text.Json, in the BCL) |
| ports | `src/Pantomima.Ports` | model |
| engine | `src/Pantomima.Engine` | model, ports |
| platform-windows | `src/Pantomima.Platform.Windows` (net10.0-windows) | model, ports, `Interop.UIAutomationClient` |
| platform-macos | `src/Pantomima.Platform.MacOS` (net10.0, LibraryImport) | model, ports |
| platform (fake) | `src/Pantomima.Platform.Fake` | model, ports |
| rpc | `src/Pantomima.Rpc` | model, engine |
| mcp | `src/Pantomima.Mcp` | model, engine, `ModelContextProtocol.Core` 2.4.1 |
| driver | `src/Pantomima.Driver` (exe `pantomima-spike`, 65 lines of code) | all |
| check-arch | `tests/Pantomima.ArchTests` | reads the other projects' csproj, sources and IL (Mono.Cecil) |

Other tests: `tests/Pantomima.Engine.Tests` (fake platform + fake clock), `tests/Pantomima.Driver.Tests`
(starts the built exe over stdio, JSON-RPC and MCP), `tests/Pantomima.Platform.Tests` (role tables, PNG
encoder). Solution: `Pantomima.Spike.slnx`. `Directory.Build.props`: nullable, warnings as errors,
`latest-recommended` analyzers, `DisableTransitiveProjectReferences` (a ring only sees what it
references itself, so the compiler enforces the ring table too), BannedApiAnalyzers on the pure rings.

Design in one paragraph: the engine's `Automation` is the shell (all waiting: one loop of read, decide,
act or `IClock.Sleep(50 ms)`, until the deadline). `Decisions` is the pure core (selector match, strict,
actionable, expect conditions, proof check). The `IPlatform` port does one bounded thing per call and
never waits: `ReadTree(pid, ReadSpec, budget)`, `ReadNode`, `Click`/`Fill` (which return
`Delivered(route, proof)`), `HasWindow`, `RequestClose`, `Kill` and so on. `budget` is the time left
until the deadline, and adapters set their IPC timeouts from it. Failures are
`PlatformException(Busy | Gone | NoRoute | NotActionable | ...)`, and the engine retries Busy and Gone
until the deadline. `NodeId` is an abstract class that adapters subclass around the native handle (a
UIA element RCW, a retained `AXUIElementRef` in a SafeHandle), so the GC releases old snapshots. Rpc
and mcp see only `IAutomation`, which uses model types only, so they never reference ports.

## Results (Linux)

| Check | Result |
| --- | --- |
| `dotnet build` (warnings as errors, all analyzers) | clean, Debug and Release |
| Engine unit tests | 45/45 |
| Platform unit tests (role tables, PNG) | 29/29 |
| Driver smoke tests (real exe, fake platform: JSON-RPC + MCP via the official MCP client) | 10/10. Also 10/10 against the published trim+R2R single file and against a **NativeAOT** linux-x64 build (`PANTOMIMA_SPIKE_EXE=<binary> dotnet test tests/Pantomima.Driver.Tests`) |
| check-arch (`dotnet test tests/Pantomima.ArchTests`) | 41/41 green; every rule broken on purpose fails it (below) |
| Harness conformance suite against the fake platform (`BAKEOFF_DRIVER` = a wrapper that sets `PANTOMIMA_SPIKE_PLATFORM=fake`) | 14/15. The 15th is a harness bug, described below |
| Harness bench against the fake platform | runs to the end: 100/100 reliability, 10/10 relaunch, 0 focus steals. Latencies there are protocol + engine overhead only (≈0.12 ms per locator call, 18 ms for a 1500-node snapshot). Cold start 61 ms p50 |

The fake platform's numbers say nothing about UIA or AX speed. They show that the wiring is correct
and the driver's own overhead is small.

### Harness bug found (not fixed: `tests/` is the harness owner's)
`Closing_stdin_closes_launched_apps`: after the test disposes `_driver` and starts a new one, `_app`
still points at the old, disposed driver. TearDown's `_app.CloseAsync()` then throws
`ObjectDisposedException`, not `DriverException`, so TearDown fails. The test body passes. This will
fail for both stacks on every OS until TearDown also catches `ObjectDisposedException` (or the test
nulls `_app`).

## What works, what is untested until a real OS

Proven on Linux: the engine (waiting, strictness, deadlines, proofs, busy retries, refs and stale
refs, launch/close/shutdown), JSON-RPC framing and errors (-32700 for bad JSON and bad UTF-8 without
exiting, -32600, -32601, -32602, -32000 with `data`), MCP (5 tools, text tree, image block, stale refs,
tool errors as `kind: message`), closing stdin closes launched apps and exits 0 in both modes,
attached apps are never closed, publishing for every RID.

Untested until real OS (written from the documented API and the facts in `crates/pantomima-backend-*`):
- **Windows UIA adapter**: `ElementFromHandleBuildCache` with a Subtree/control-view CacheRequest of
  only the asked properties, one per top-level window (visible, unowned windows of the pid from
  `EnumWindows`). Click goes Invoke → Toggle → SelectionItem → ExpandCollapse; one `BuildUpdatedCache`
  first reads which patterns exist and the toggle/expand state. Fill uses `ValuePattern.SetValue`.
  Busy is `UIA_E_TIMEOUT` (COMException 0x80131505 or `TimeoutException`). Connection and transaction
  timeouts are set from the budget through `IUIAutomation2`. Screenshot is `PrintWindow(PW_RENDERFULLCONTENT)`
  plus our own PNG encoder. Foreground is `GetForegroundWindow`/`GetCursorPos`. Close is `WM_CLOSE`
  to the app's windows. Per-monitor-v2 DPI awareness is set so the bounds are in physical pixels.
- **macOS AX adapter**: one `AXUIElementCopyMultipleAttributeValues` per element (the asked
  attributes plus `AXChildren`, options 0, so missing attributes come back as AXError values), from
  `AXWindows` of `AXUIElementCreateApplication(pid)`. The global messaging timeout is set on the
  system-wide element from the budget. `kAXErrorCannotComplete` → Busy, `kAXErrorAPIDisabled` →
  `unsupported` with a hint about the Accessibility permission. Click goes AXPress (with a checked-flip
  proof for checkboxes) → AXPick → a settable `AXSelected` (proof: selected) → AXRaise (windows only).
  Fill sets `AXValue` after `AXUIElementIsAttributeSettable`. A bundle's executable comes from
  `CFBundleCopyExecutableURL`, so binary Info.plist files work, with a fallback to the bundle's name.
  Close sends `SIGTERM` through libc `kill`. Screenshot: `_AXUIElementGetWindow` →
  `CGWindowListCreateImage(kCGWindowListOptionIncludingWindow)` → ImageIO PNG, falling back to
  `/usr/sbin/screencapture -l<windowid>` when CG returns nothing (deprecated since macOS 14; it needs
  the Screen Recording permission either way).
- Highest-risk spots on real OSes: whether WPF's `TextBox` accepts `ValuePattern.SetValue` without
  focus (the Rust prior says yes); whether a view-based `NSTableView` exposes all 1500 rows in
  `AXChildren`, and whether the row → cell → text chain names each row "Part NNNN"; whether
  `CGWindowListCreateImage` still returns an image on macOS 15+ (the screencapture fallback is there
  in case it does not).
- Launched apps get redirected stdin/stdout, drained and discarded. Otherwise they would inherit the
  driver's protocol pipes, and anything they printed would corrupt the JSON-RPC stream. stderr is
  shared.

## How I read the spec

1. **Refs** are `"e<N>"` and keep counting across snapshots of the same app (first snapshot e1..e40,
   next e41..e80). The format is the SPEC's, and a ref from an older snapshot is then recognizably
   stale. A ref is `stale_ref` if it was issued before and is not in the latest snapshot (or its
   element went away), and `not_found` if it was never issued. The synthetic application root also
   gets a ref, since `ref` is always present, but it is not actionable.
2. **`depth`** counts levels under the synthetic root: `depth: 1` = windows only, `depth: 0` = the
   root alone. **`maxNodes`** includes the root. When either cuts the tree, the result carries an extra
   `"truncated": true`.
3. **`hidden`** passes on zero matches or when all matches are offscreen. **`text`** compares `name`
   or `value` for equality, not substring. **`count`**: `expected` must be a non-negative integer
   string, otherwise -32602.
4. **Unknown enabled/offscreen** (not reported by the OS) count as enabled and on screen.
5. **Offscreen**: Windows uses UIA `IsOffscreen` as is. WPF's default there is `!IsVisible`, so
   catalog items scrolled out of view are *not* offscreen, and the bench relies on that:
   `ToBeVisible("Part 1500")` must pass. macOS matches it: offscreen = no frame or an empty frame. A
   table row scrolled out of view is not offscreen. (I first clipped by scroll areas, then saw that the
   bench would abort on macOS.)
6. **Names on macOS**: `AXTitle` → `AXDescription` (where `accessibilityLabel` lands) → for static
   text, its `AXValue` → for a row with no title, the name of its first named descendant. So when
   `name` is asked, `AXValue` is fetched in the same multi-attribute call. That is part of reading the
   name on macOS, not an extra IPC.
7. **Values**: Windows `ValuePattern.Value`, or `Name` for Text. macOS `AXValue` as text (numbers as
   `"0"`/`"1"`/`"20"`, booleans as `"0"`/`"1"`).
8. **Roles**: one table per adapter (`UiaRoles`, `AxRoles`). UIA Tab → `tab`, TabItem → `tabitem`
   (the conformance test clicks `tabitem "Catalog"`); AXTabGroup → `tab`, AXRadioButton+AXTabButton →
   `tabitem`; plain radio buttons → `other` (the vocabulary has no radio); AXOutline → `table`;
   AXScrollArea/AXSplitGroup/AXToolbar/UIA Pane/Group/ToolBar/StatusBar → `group`.
9. **Routes**: macOS AXPick is reported as `select` (no proof), AXRaise as `press`, and a settable
   `AXSelected` as `select` with a proof. Invoke and AXPress on non-checkboxes are `unverified` and
   return at once, without waiting out the effect window.
10. **ReadSpec for actions**: `locator.count` reads exactly what the selector needs (a role-only
    selector reads only roles; this is asserted in the tests). Click, fill and expect also read
    name+testId so a strict error can list useful `candidates`, plus enabled/offscreen as needed.
11. **Launch timeout** kills the process it started, because the caller never got an appId for it.
    An app that exits before showing a window is `platform`.
12. **Close**: graceful, then poll until the timeout, then kill and wait up to 500 ms more. Shutdown
    (stdin closed) does the same for all launched apps together, with a 2 s grace period.
13. **Busy outside wait loops** (`snapshot`, `count`): retried until a default 5 s deadline, then
    `timeout`.
14. **JSON-RPC**: batches get -32600 ("batches are not supported": the SPEC says one message per
    line, handled one at a time). Notifications (no `id`) are executed and get no reply. A request
    with `"id": null` is answered. Lines longer than 64 MiB are cut and then fail to parse.
15. **`system.foreground` on macOS**: the pid comes from `AXFocusedApplication`, the title from its
    `AXFocusedWindow`, and the cursor from `CGEventGetLocation(CGEventCreate(NULL))`.
16. **The fake platform** reports `platform: "windows"` (it simulates the WPF fixture, and the suite
    only accepts windows/macos) and names itself `pantomima-spike (fake platform)` in `hello`. It is
    selected only by `PANTOMIMA_SPIKE_PLATFORM=fake`. Without that variable the real adapter of the OS
    is used, and on another OS the driver exits with code 3 and a message.
17. **Rule 2, "no I/O"**: Ports holds a pure PNG encoder (`MemoryStream` + `ZLibStream`, memory only)
    that two adapters share. I counted in-memory streams as not I/O.
18. **Rule 3**: the adapters contain no sleeps and no polling at all. The macOS screenshot fallback
    blocks on the `screencapture` process with `WaitForExit(budget)`. That is the capture itself,
    not a wait for an effect, and the check does not count it as a sleep.

## UIA through source-generated COM (since 2026-12-09)

The adapter first called UIA through `Interop.UIAutomationClient` (built-in COM interop), which rules
out trimming and NativeAOT. It now uses hand-declared `[GeneratedComInterface]` interfaces in
`src/Pantomima.Platform.Windows/Native/UiaCom.cs`: `IUIAutomation`/`IUIAutomation2`,
`IUIAutomationElement`, `IUIAutomationCacheRequest`, `IUIAutomationElementArray`, the condition, and
the five patterns. Only the slots the adapter calls have real signatures; the rest are `ReservedNN`
placeholders (NN = vtable slot), with the order read from the PIA's metadata. Cached properties come
back as `ComVariant` (BSTR, BOOL, I4; the not-supported value is a VT_UNKNOWN and reads as null), and
the bounding rectangle through `get_CachedBoundingRectangle`. The project is `IsAotCompatible` and
`DisableRuntimeMarshalling`. Same calls as before, so the cross-process cost is unchanged.

**Focus.** `IUIAutomation2.AutoSetFocus` is set to FALSE. UIA's default is TRUE: Invoke, SetValue,
Toggle and the other pattern methods set focus to the element first, and focusing an element of an
inactive window activates it. That was why every action in the bake-off (both stacks) brought the
fixture to the foreground. `tests/Pantomima.Platform.Windows.Tests` (Windows only, needs
`PANTOMIMA_WPF_FIXTURE`) checks both: with the adapter's setting nothing takes the foreground, and with
UIA's default a fill does.

## Publishing, sizes, AOT

Commands, run on the target machine or cross-built from Linux (all of these work from Linux):

```
# Windows ARM64 / x64 (VM: win-arm64)
dotnet publish src/Pantomima.Driver -c Release -r win-arm64 --self-contained -p:PublishSingleFile=true -o out/win-arm64
dotnet publish src/Pantomima.Driver -c Release -r win-x64   --self-contained -p:PublishSingleFile=true -o out/win-x64
# macOS Apple silicon
dotnet publish src/Pantomima.Driver -c Release -r osx-arm64 --self-contained -p:PublishSingleFile=true -o out/osx-arm64
# macOS, NativeAOT (must run on a Mac with Xcode command line tools; recommended there, see below)
dotnet publish src/Pantomima.Driver -c Release -r osx-arm64 -p:PublishAot=true -o out/osx-arm64-aot
```
The executable is `out/<rid>/pantomima-spike[.exe]`. On macOS, grant Accessibility (and Screen
Recording, for screenshots) to the app that runs it. The csproj adds publish defaults: ReadyToRun on
every RID, trimming off Windows only, and a build error if someone asks for a trimmed Windows build
(next paragraph). Pass `-p:PublishReadyToRun=false` for the smallest untrimmed build.

Windows, 2026-12-09 (real PC, `results/windows-real/aot-focus-2026-12-09.md`): NativeAOT win-x64 builds
with 0 warnings, 10.0 MB, cold start p50 14.6 ms (JIT single file: 71 ms); trimmed single file 25.4 MB.
Conformance 15/15 for both. The NativeAOT restore needs `-p:WarningsNotAsErrors=NU1903` with SDK
10.0.301 (advisory GHSA-p3jp-9v83-76w9 on Microsoft.DotNet.ILCompiler 10.0.9), and the link step
needs `vswhere.exe` on PATH (`C:\Program Files (x86)\Microsoft Visual Studio\Installer`; a Developer
shell has it).

The table below is from the first Linux-only round, before source-generated COM.

Sizes (single file, self-contained) and cold start (process start → `hello` answered, Linux x64,
fake platform, p50 of 10):

| Build | win-arm64 | win-x64 | osx-arm64 | linux-x64 | cold start (linux-x64) |
| --- | --- | --- | --- | --- | --- |
| plain (`-p:PublishReadyToRun=false`) | 85.2 MB | 76.2 MB | 82.5 MB | 76.1 MB | 86 ms |
| + ReadyToRun (**default on Windows**) | 111.2 MB | 96.1 MB | 108.8 MB | 96.3 MB | 55 ms |
| trimmed + ReadyToRun (**default on macOS**) | n/a (see below) | n/a | 29.9 MB | 28.6 MB | 45 ms |
| NativeAOT | cross-OS not supported | same | ILC compiles cleanly; only the final Apple link fails on Linux | **9.2 MB** | **7 ms** |

AOT and trim findings:
- All rings except platform-windows have `IsAotCompatible`/trim analyzers on with warnings as
  errors: **0 warnings**. Trimmed publishes for osx-arm64 and linux-x64 give 0 IL2xxx/IL3xxx warnings.
  The model uses source-generated System.Text.Json, and MCP tools are plain handlers with
  hand-written JSON schemas, without reflection-built `McpServerTool.Create`.
- NativeAOT linux-x64 (the same code minus the Windows adapter) builds with 0 warnings and passes all
  10 smoke tests, MCP included. For osx-arm64, ILC (IL → native) succeeded from Linux and only the
  final `clang`/ld64 link failed (no Apple SDK here). So the macOS build should AOT on a Mac, but that
  is unverified.
- *(Superseded 2026-12-09 by source-generated COM, see above.)* **Windows: no AOT and no trimming, because of COM.** `PublishAot` for win-* from Linux stops with
  "Cross-OS native compilation is not supported". Even on Windows, built-in COM (the UIA PIA) does not
  work under NativeAOT. Worse, a **trimmed** Windows publish succeeds with zero warnings but sets
  `System.Runtime.InteropServices.BuiltInComInterop.IsSupported=false` in the runtimeconfig. That would
  fail at run time on the first `new CUIAutomation8()`. The csproj now refuses that combination. The
  analyzers do not flag ComImport usage at all (`IsAotCompatible` on the Windows project: 0 warnings),
  so "0 analyzer warnings" does not mean the build is AOT-safe there.

## Arch check: proven by breaking each rule

`tests/Pantomima.ArchTests` (41 test cases) checks each rule on what the author wrote (csproj, sources)
and on what the compiler produced (IL via Mono.Cecil). The rules:
1. every `src/` project is in the ring table; ProjectReference/PackageReference ⊆ its row; compiled
   assembly references ⊆ its row (plus the BCL); the composition root ≤ 150 non-blank lines;
2. model/ports/engine IL touches nothing from a forbidden list (Stopwatch, DateTime.Now/UtcNow,
   Environment, TimeProvider, Thread.Sleep/SpinWait/Yield, Task.Delay, Timer, WaitHandle,
   File/Directory/streams, Console, Process, System.Net, Marshal/NativeLibrary/SafeHandle,
   Microsoft.Win32), and those rings have BannedApiAnalyzers on, which makes the same list a
   compile error;
3. platform-* sources have no sleep/wait call unless the line or the line above starts
   `// pacing:`, and an IL backstop: the number of sleep call sites the compiler emitted must not
   exceed the number of marked lines (this catches `using static` aliases that a regex misses);
4. outside platform-*: no PInvoke/LibraryImport methods, no ComImport/GeneratedComInterface types,
   no `[module: UnverifiableCode]`, no `AllowUnsafeBlocks`, no `unsafe`/`[DllImport]`/`[LibraryImport]`
   in the sources.

Each break below was applied, run, and reverted. The check is green again afterwards:

| Break | Result |
| --- | --- |
| rpc gets a ProjectReference to ports and uses `IClock` | 2 failures: rule 1 project refs (rpc), rule 1 compiled refs (rpc) |
| rpc uses a ports type *without* adding a reference | build fails: CS0234 (`DisableTransitiveProjectReferences`) |
| engine calls `Stopwatch.GetTimestamp()` | build fails: RS0030 "Stopwatch is banned … the clock comes through the Clock port" |
| engine reads `DateTime.UtcNow` with RS0030 suppressed by `#pragma` | 1 failure: rule 2 (engine), the IL check alone |
| engine calls `Thread.Sleep(1)` with RS0030 suppressed | 1 failure: rule 2 (engine) |
| ports calls `File.ReadAllText` with RS0030 suppressed | 1 failure: rule 2 (ports) |
| macOS adapter gets `Thread.Sleep(100)` in `Click` | 1 failure: rule 3 (platform-macos) |
| the same sleep with a `// pacing:` line above it | green (the exemption works) |
| Windows adapter gets `using static System.Threading.Thread; … Sleep(50)` | 1 failure: rule 3 (platform-windows), caught by the IL backstop |
| rpc declares `[DllImport("libc")] extern int getpid()` | 1 failure: rule 4 IL (rpc) |
| mcp sets `AllowUnsafeBlocks` and adds an `unsafe` method | 2 failures: rule 4 IL + rule 4 sources (mcp) |

## Lines of code (C#, without blank and comment-only lines; total lines in parentheses)

| Project | Code | (total) |
| --- | --- | --- |
| Model | 231 | (300) |
| Ports | 189 | (297) |
| Engine | 651 | (808) |
| Platform.Windows | 599 | (708) |
| Platform.MacOS | 709 | (880) |
| Platform.Fake | 250 | (292) |
| Rpc | 266 | (308) |
| Mcp | 139 | (164) |
| Driver | 65 | (80) |
| **src total** | **3099** | |
| Engine.Tests | 537 | (628) |
| Driver.Tests | 277 | (328) |
| ArchTests | 222 | (275) |
| Platform.Tests | 86 | (97) |
| **tests total** | **1122** | |

## Effort log

- Start: 2026-12-08 18:54:11 UTC. End: 2026-12-08 19:41:42 UTC (≈ 47.5 min wall clock, one agent).
- Roughly 40 build iterations and 25 test runs, plus 11 arch-break runs and about 14 publish runs.
  The engine tests (45) passed on their first run. Most build iterations were analyzer findings under
  warnings-as-errors (CA1710 naming, CA1806 ignored native results, CA1001, CA1822) and API mismatches.
- Notable dead ends and lessons:
  - GitHub is not reachable from this container, so I could not read FlaUI's sources. I inspected the
    NuGet XML docs and reflected over `Interop.UIAutomationClient` to get its exact signatures and
    property ids. That fed the decision to use the interop assembly directly.
  - A `net10.0-windows` test project builds on Linux, but the test host discovers no tests in it.
    The platform tests are net10.0 and compile the pure `UiaRoles.cs` in by link.
  - Trimmed Windows publishes are silently broken (COM switched off). Found by reading the generated
    runtimeconfig, now guarded in the csproj.
  - The first macOS offscreen rule (clip by scroll area) would have aborted the harness bench, which
    requires `ToBeVisible("Part 1500")` to pass. I changed it to match WPF's default `IsOffscreen`.
  - In my own smoke test, a C# `"\xC3"` u8 literal turned out to be valid UTF-8, so the bad bytes are
    now written out explicitly.
  - The harness TearDown bug above, found by running the conformance suite against the fake platform.
- Not done: running on Windows or macOS (impossible here), and `[GeneratedComInterface]` UIA bindings
  for Windows AOT (deliberately left out, see above).
