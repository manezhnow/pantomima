# driver-rust — stack R notes

Rust workspace for `pantomima-spike`. All crates live in this directory; nothing outside it was changed.

## What works (verified on Linux)

- `cargo test` — 68 tests pass: engine decisions (10), ref tree, base64 (RFC vectors), node table,
  engine shell with fake clock + scripted platform (25), rpc parser/dispatch (5), mcp (2), roles/label
  tables for both adapters (run on Linux, pure code), check-arch (3), smoke over the real binary (5).
- Smoke tests start the built binary with `PANTOMIMA_SPIKE_PLATFORM=fake` and drive it over stdin/stdout:
  invalid JSON (`{not json`) and invalid UTF-8 (`7B FF FE 7D`) give -32700 and the process keeps serving;
  -32600, -32601, -32602, notifications (no reply); full fixture scenario (launch, strict, enabled wait,
  timeout with last observation, toggle proof, no_semantic_route, catalog count 1500, hidden, offscreen,
  screenshot PNG, foreground, stats, attach/not_owned, app_not_found, close, exit 0); MCP flow over rmcp
  (launch, snapshot with refs, click/fill by ref, stale_ref, image content); usage error exit 2;
  no platform selected exit 1.
- `cargo clippy --workspace --all-targets --target T -- -D warnings` exits 0 for
  `x86_64-pc-windows-msvc`, `aarch64-pc-windows-msvc`, `aarch64-apple-darwin`, `x86_64-unknown-linux-gnu`.
- `cargo fmt --check` clean. `cargo run -p check-arch` → ok.
- Linux release binary ≈ 2.98 MB; fake `hello` + exit 3–7 ms cold.
- Dependency graph: ~115 crates for the Windows arm64 tree, 114 for macOS, 125 entries in Cargo.lock.

The real binary on Windows uses `platform-windows`, on macOS `platform-macos` (cfg in `crates/driver`);
the fake is only compiled for other targets and only selected by the env var.

## Untested until a real OS

Everything in `platform-windows` and `platform-macos` beyond the pure tables (roles, labels, offscreen
geometry) has only been type-checked and clippy-checked. In particular:

- UIA: CacheRequest/BuildUpdatedCache traversal, timeouts via IUIAutomation2, HRESULT→error mapping,
  pattern route order, ValuePattern fill, PrintWindow capture, WM_CLOSE, per-monitor-v2 DPI coordinates.
  Screenshot of a window likely includes the invisible resize border (PrintWindow on the frame).
- AX: AXUIElementCopyMultipleAttributeValues usage, messaging timeout, AXPress/AXPick/AXRaise routes,
  `_AXUIElementGetWindow` (private SPI), ScreenCaptureKit capture (macOS 14+, Screen Recording permission),
  Accessibility trust prompt. NSTableView may expose only realized rows, so the 1500-row count is uncertain
  on macOS.
- Process handling (spawn, kill, attach, stats) on both OSes. No Windows/mac binary was linked here
  (no MSVC libs / macOS SDK in the container).

## Spec ambiguities and how I read them

- `maxDepth` counts levels below the synthetic app root: 0 = root only, 1 = root + windows.
- `maxNodes` includes the root; truncation is in document order.
- Refs continue numbering across snapshots (e1… keeps increasing) so an old ref is detectably stale;
  the root has a ref but acting on it is `not_actionable`.
- Asking for `value` on UIA also fetches Name internally; asking for `name` on AX also fetches AXValue
  internally (row labels from cell texts). Text name on mac comes from AXTitle/AXDescription, not AXValue
  (literal reading of the spec).
- Offscreen on mac is computed (window ∩ scroll-area clip, minimized window); on Windows it is UIA IsOffscreen.
- Indeterminate checkbox state → `checked` omitted.
- Strict-mode candidates: the lean read only carries asked props, so on the failure path the engine does
  one extra read with Name+TestId to describe ≤5 candidates.
- `Busy` during an action is not retried (could double-deliver); during reads it is retried until the deadline.
- Launch: nonexistent path → `app_not_found`; no window by deadline → kill + `timeout`; process exits before
  a window appears → `platform` error.
- Attaching to a pid we launched returns the existing owned app id.
- `close`: graceful phase until deadline, then kill and wait ≤400 ms. `shutdown` on stdin EOF: 2 s grace,
  then kill owned apps.
- Routes on mac: AXPress → `press`, AXPick/AXRaise/settable AXSelected → `select`; AXPress returning
  CannotComplete is treated as delivered (common for apps that act then re-layout). Windows ExpandCollapse
  toggles the current state.
- `capabilities` lists the 11 methods excluding `hello`. Linux fake platform name is `fake`.
- Batch requests → -32600; params must be an object; unknown fields → -32602; handler panics → -32603.
- ScreenCaptureKit is callback based; waiting on its reply uses `recv_timeout`, marked `// api-reply:`
  (an exception added to arch rule 3 alongside `// pacing:`).
- MCP `launch` uses a 20 s timeout and takes no app args; MCP click by ref does not wait for enabled
  (the ref is a concrete element; the engine reports `not_actionable` instead).
- `windows` crate pinned to 0.62 (API known to work; newer majors exist).

## Architecture check (SPEC §2)

`cargo run -p check-arch` reads `cargo metadata --no-deps --offline` plus source text (comments stripped).
Rules: (1) ring dependency table incl. dev-deps and third-party allowlists, unclassified crates fail;
(2) no impure tokens (time, threads, fs/net/io/process/env, printing, FFI) in model/ports/engine;
(3) no unmarked waits in platform-*; (4) unsafe/extern/#[link]/#[no_mangle] only in platform-*, and
`#![forbid(unsafe_code)]` required at the roots of model, ports, engine, rpc, mcp, driver;
(5) driver src ≤150 lines.

Proof (each break applied alone, checked, reverted; Cargo.lock verified unchanged afterwards):

| Break | Result |
|---|---|
| engine depends on platform-fake | exit 1, rule 1 |
| rpc depends on ports | exit 1, rule 1 |
| platform-windows depends on engine | exit 1, rule 1 |
| model depends on regex (third party) | exit 1, rule 1 |
| engine dev-dependency backdoor | exit 1, rule 1 |
| new unclassified crate `spike-extra` | exit 1, rule 1 |
| `Instant` in engine | exit 1, rule 2 |
| `thread::sleep` in engine | exit 1, rule 2 |
| `std::fs` in ports | exit 1, rule 2 |
| `#[link]` in model | exit 1, rule 2/4 |
| `sleep(` in win32.rs | exit 1, rule 3 |
| `Instant::now` in macOS platform.rs | exit 1, rule 3 |
| `unsafe` in engine | exit 1, rule 4 |
| `extern "C"` in rpc | exit 1, rule 4 |
| `#![forbid(unsafe_code)]` removed from mcp | exit 1, rule 4 |
| driver main.rs padded to 203 lines | exit 1, rule 5 |
| `sleep(` with `// pacing:` marker | exit 0 (allowed) |
| clean tree after revert | exit 0 |

## Lines of code (`wc -l` over all .rs, incl. tests)

| crate | lines |
|---|---|
| model | 673 |
| ports | 381 |
| engine | 1608 (src 1078, tests 530) |
| platform-fake | 351 |
| platform-windows | 870 |
| platform-macos | 1070 |
| rpc | 260 |
| mcp | 271 |
| driver | 353 (main.rs 83, smoke tests 270) |
| check-arch | 331 |
| total | 6168 |

## Build release binaries

From `spikes/stack-bakeoff/driver-rust`:

Windows ARM64 (on Windows with VS Build Tools incl. ARM64 C++ tools):

    rustup target add aarch64-pc-windows-msvc
    cargo build --release --target aarch64-pc-windows-msvc -p pantomima-spike
    # -> target\aarch64-pc-windows-msvc\release\pantomima-spike.exe

Windows x64:

    rustup target add x86_64-pc-windows-msvc
    cargo build --release --target x86_64-pc-windows-msvc -p pantomima-spike
    # -> target\x86_64-pc-windows-msvc\release\pantomima-spike.exe

macOS arm64 (Xcode command line tools; grant Accessibility and Screen Recording to the launching terminal):

    rustup target add aarch64-apple-darwin
    cargo build --release --target aarch64-apple-darwin -p pantomima-spike
    # -> target/aarch64-apple-darwin/release/pantomima-spike

Linux checks: `cargo test`, `cargo run -p check-arch`, `cargo fmt --check`,
`cargo clippy --workspace --all-targets --target <triple> -- -D warnings`.

## Effort log

- Start: Tue Dec 8 18:54:11 UTC 2026. End: Tue Dec 8 19:28:29 UTC 2026 (wall clock ≈ 34 min of agent time,
  spanning one context reset).
- ≈35 build/test/clippy iterations.
- Dead ends / fixes: check-arch empty main broke `cargo build`; clippy `type_complexity`,
  `result_large_err` (boxed `last` observation), recursive closure replaced by a `Walk` struct; rmcp
  `tool_router` field reported dead until `#[tool_handler(router = ...)]`; non-upper-case `windows` constants
  unusable as match patterns; objc2 feature hunting (`libc` on application-services and SCK, NSEnumerator for
  NSArray iteration); check-arch false positives on `Clock`/`sleep(` (the Clock port itself) — tokens removed;
  strict candidates had no names on lean reads → extra describe read; rpc skipped shutdown on I/O error →
  split `serve`/`serve_lines`. Chose `windows` 0.62 over newest major to stay on a known API.
