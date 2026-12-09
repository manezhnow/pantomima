# Cloud-side results (Linux container, 4 vCPU, 15 GB), 2026-12-08

Nothing here touches UIA or AX: these are effort, build and maintainability numbers. Real-OS numbers come
from the runbook runs.

## Building the spikes (one fresh agent per stack, same SPEC, started together at 18:54:11 UTC)

| | Stack R (Rust) | Stack N (.NET) |
| --- | --- | --- |
| Agent wall time | 34 min (18:54–19:28) | 47.5 min (18:54–19:41) |
| Agent tool calls / tokens (harness) | 130 / 72.9k | 104 / 61.8k |
| Build/test iterations (self-reported) | ~35 | ~40 builds + 25 test runs |
| Code (rs/cs + manifests) | 6,385 lines | 5,419 lines |
| Own tests | 68 | 125 (engine 45, smoke 10, arch 41, platform 29) |
| Arch rules checked / deliberate breaks caught | 5 rules / 16 of 16 | 11 rules / 11 of 11 |
| UIA interop chosen | `windows` crate, CacheRequest | own COM interop (not FlaUI: per-property cross-process cost) |
| AX interop | objc2 + AX bulk attribute reads, ScreenCaptureKit | LibraryImport P/Invoke, CGWindowListCreateImage + `screencapture` fallback |
| MCP SDK | rmcp (tokio only in mcp crate) | ModelContextProtocol.Core 2.4.1 |
| Harness conformance on its fake platform | 11/15 (fake lacks catalog, real PNG, attach) | 15/15 |

## Fresh-agent maintainability tasks (no prior context, run in parallel at 19:48:49 UTC)

| Task | Stack R | Stack N |
| --- | --- | --- |
| Add `locator.select` (engine, UIA, AX, fake, RPC, MCP, tests) | 7.0 min, 37 tool calls, ~5 builds, +526/−30 in 14 files, 73/73 tests | 7.1 min, 35 tool calls, 5 builds (2 analyzer failures), +477/−13 in 20 files, 136/136 tests |
| Fix injected bug (`text` expectation used prefix match, covering test removed) | 69 s, 8 tool calls, 3 runs, root cause found, regression test red→green | 54 s, 7 tool calls, 2 runs, root cause found, regression test red→green |

Diffs: `agent-tasks/*.diff`. Windows/macOS parts of the feature are type-checked only.

## Build loop on this container (same machine, warm package caches)

| Step | Stack R | Stack N |
| --- | --- | --- |
| Clean release build | 75.9 s | 9.0 s |
| Incremental release build after touching one engine file | 36.0 s | 3.8 s |
| Edit one engine file, then run all tests | 3.9 s (debug) | 12.0 s |
| Type-check Windows adapter from Linux | 22.7 s (`clippy --target x86_64-pc-windows-msvc`) | part of the normal build (`EnableWindowsTargeting`) |

## Delivery (from Linux)

| | Stack R | Stack N |
| --- | --- | --- |
| Linux release binary | 2.98 MB | self-contained single file: see NOTES; NativeAOT linux-x64 9.2 MB |
| win-arm64 artifact | built on the VM (needs MSVC linker) | 111.2 MB self-contained single file; NativeAOT blocked by COM interop |
| osx-arm64 artifact | built on the VM | 29.9 MB (trimmed); AOT compiles, final link only on macOS |
| Cold start (fake platform, Linux) | 3–7 ms | 86 ms plain, 45 ms trimmed, 7 ms AOT |

## Driver and fixture fixes found by the real-OS runs (each logged, same fix window for both stacks)

| # | Stack | Platform | Symptom | Cause | Fix |
|---|---|---|---|---|---|
| 1 | R | Windows | small calls ~14 ms slower than N | `FindAll(Children, ProcessId)` over every desktop child | `EnumWindows` + `ElementFromHandleBuildCache` (commit af4c8dc) |
| 2 | N | macOS | 0/15, `the bundle's executable is missing` | `CFBundleCopyExecutableURL` answers relative to Contents/MacOS | anchor the relative path to the bundle |
| 3 | harness | macOS | multi-second reads, timing tests fail (R 11/15) | Mac fixture kept the 1500-row Catalog window open, so every read crawled it (on Windows the catalog sits in an unselected tab) | Catalog window opens on demand (`catalog-toggle`), like the WPF tab |
