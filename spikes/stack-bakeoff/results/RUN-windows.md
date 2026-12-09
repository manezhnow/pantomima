# Run on a real Windows PC (Roman's machine, 2026-12-09)

Machine `XTR20220809`: Intel Core i5-12600K (10 cores, 16 threads), 32 GB, Windows 11 Pro 10.0.26200, no VM.
Roman's desktop session was open; the Claude desktop app, PowerToys, Settings and two other `Pantomima.Mcp`
processes (other sessions' MCP servers) were running. Nobody used the mouse or keyboard during the runs.
Raw files: `windows-real/` and `ctrader-windows-<stack>-<n>.json`.

## Toolchains

.NET SDK 10.0.301 was already installed. Installed for this run (Roman asked for local builds):
Visual Studio Build Tools 2022 17.14 (C++ workload, Windows SDK 10.0.26100) through winget, and rustup into
the user profile with the MSVC host, rustc 1.100.1 (PATH not changed). A CI-built R binary
(GitHub Actions run 48269021825; the binary is not kept in the repository) was used for one conformance run and a partial bench before the local
build existed; those files are in `windows-real/partial-prebuilt-r/` and are not part of the results.

## Build (times in `windows-real/build-times.jsonl`)

| Step | Seconds |
| --- | --- |
| R `cargo build --release`, clean (crates fetched beforehand) | 48.1 |
| R incremental (touch `decide.rs`) | 24.6 |
| N `dotnet publish` single file, self-contained, win-x64, clean | 17.6 |
| N incremental (touch `Decisions.cs`) | 16.6 |
| N NativeAOT | failed (see below) |

Binary sizes: R 3.35 MB (3 350 016 bytes), N single file 96.0 MB (ReadyToRun is on for RID publishes).

N NativeAOT: restore fails with NU1903 (warning as error: `Microsoft.DotNet.ILCompiler` 10.0.9 has a known high
severity vulnerability, GHSA-p3jp-9v83-76w9). The one allowed retry with `-p:WarningsNotAsErrors=NU1903` gets
past restore and stops on the driver's own guard: "A trimmed Windows build turns off built-in COM, which the
UIA adapter needs". So N has no NativeAOT build on Windows by design, not because of the toolchain.

## Conformance (WPF fixture, 15 tests)

- R: 15/15.
- N: 14/15 on the first run (before the toolchain installs), 15/15 on the re-run after them.
  The failure was `Actions_do_not_move_the_cursor`: foreground pid changed from explorer to the fixture; the
  cursor did not move. One R run with the CI binary failed the same test the same way, so it depends on which
  window is in front when the test starts, not on the stack.

## Fixture bench (R, N, R, N, R, N; 50 reps)

Same WPF fixture as `--app` and `--other`. Both stacks: 150/150 reps, relaunch 30/30, 0 errors. Every fill, click and toggle brought the driven window to the foreground (60/60 per run, both stacks); the cursor never moved and every effect landed.

### R (Rust)
| step | p50 per run (ms) | p95 per run (ms) | errors |
| --- | --- | --- | --- |
| snapshot_full | 28.1 / 25.75 / 26.16 | 33.12 / 32.64 / 30.96 | 0 / 0 / 0 |
| snapshot_roles_only | 15.22 / 13.41 / 14.41 | 17.57 / 14.72 / 18.52 | 0 / 0 / 0 |
| fill | 20.67 / 19.51 / 20.51 | 22.8 / 21.7 / 26.44 | 0 / 0 / 0 |
| click_save | 17.8 / 16.04 / 16.09 | 23.54 / 18.79 / 18.7 | 0 / 0 / 0 |
| toggle_wrap | 17.31 / 16.66 / 16.57 | 21.39 / 18.04 / 17.81 | 0 / 0 / 0 |
| expect_visible | 14.26 / 13.19 / 14.45 | 15.63 / 13.95 / 19.75 | 0 / 0 / 0 |
| count_buttons | 13.56 / 11.08 / 12.56 | 33.91 / 12.01 / 19.45 | 0 / 0 / 0 |
| screenshot | 16.71 / 31.86 / 16.71 | 30.42 / 35.53 / 31.18 | 0 / 0 / 0 |
| count_catalog_1500 | 1187.49 / 1074.44 / 1120.95 | 1493.75 / 1098.22 / 1166.66 | 0 / 0 / 0 |
| expect_count_1500 | 1190.4 / 1077.84 / 1175.28 | 1258.47 / 1093.31 / 1293.96 | 0 / 0 / 0 |
| snapshot_full_with_catalog | 1783.12 / 1619.08 / 1671.16 | 1795.99 / 1630.58 / 2029.16 | 0 / 0 / 0 |
| close_catalog_ms | 1193.0625 / 1126.7607 / 1204.9888 | | |
| cold start p50 | 11.89 / 11.93 / 11.54 | 33.93 / 26.19 / 25.02 | |
| launch | 521.1 / 515.2 / 467.1 | | |
| relaunch p50 | 593.37 / 591.19 / 584.4 | 601.5 / 603.95 / 591.71 | |

- reliability: 50/50, 50/50, 50/50; relaunch 10/10, 10/10, 10/10; failuresTotal 0, 0, 0
- background: focus changed after 60/60, 60/60, 60/60 actions; cursor moved 0, 0, 0; effects landed True, True, True
- RSS before -> after 1000 snapshots (MB): 23.1 -> 19.3, 22.9 -> 19.8, 22.8 -> 19.6

### N (.NET)
| step | p50 per run (ms) | p95 per run (ms) | errors |
| --- | --- | --- | --- |
| snapshot_full | 26.3 / 26.1 / 25.46 | 31.85 / 33.29 / 31.64 | 0 / 0 / 0 |
| snapshot_roles_only | 14.31 / 14.02 / 13.3 | 17.77 / 15.47 / 16.74 | 0 / 0 / 0 |
| fill | 19.78 / 19.65 / 20 | 25.58 / 22.76 / 22.89 | 0 / 0 / 0 |
| click_save | 17.03 / 17.13 / 16.93 | 23.86 / 19.89 / 20.07 | 0 / 0 / 0 |
| toggle_wrap | 17.5 / 17.76 / 17.73 | 20.8 / 19 / 19.18 | 0 / 0 / 0 |
| expect_visible | 13.51 / 13.4 / 13.76 | 16.41 / 14.48 / 15.08 | 0 / 0 / 0 |
| count_buttons | 11.44 / 11.33 / 11.72 | 12.58 / 12.08 / 13.39 | 0 / 0 / 0 |
| screenshot | 16.9 / 33.13 / 29.1 | 31 / 37.49 / 37.75 | 0 / 0 / 0 |
| count_catalog_1500 | 1197.49 / 1072.87 / 1081.9 | 1228.56 / 1105.31 / 1100.99 | 0 / 0 / 0 |
| expect_count_1500 | 1186.14 / 1084.89 / 1096.67 | 1307.28 / 1100.58 / 1114.2 | 0 / 0 / 0 |
| snapshot_full_with_catalog | 1671.63 / 1597.5 / 1610.4 | 1880.65 / 1640.64 / 1645.26 | 0 / 0 / 0 |
| close_catalog_ms | 1472.6645 / 1182.4981 / 1191.1119 | | |
| cold start p50 | 71.24 / 68.36 / 69.45 | 79.14 / 78.24 / 80.04 | |
| launch | 545.7 / 518.2 / 552.7 | | |
| relaunch p50 | 615.74 / 594.33 / 596.5 | 645.78 / 618.6 / 632.09 | |

- reliability: 50/50, 50/50, 50/50; relaunch 10/10, 10/10, 10/10; failuresTotal 0, 0, 0
- background: focus changed after 60/60, 60/60, 60/60 actions; cursor moved 0, 0, 0; effects landed True, True, True
- RSS before -> after 1000 snapshots (MB): 103.7 -> 105.8, 102.3 -> 103.5, 102.0 -> 105.1


## cTrader bench

consstable cTrader 5.12.60498 (window title `consstable cTrader 5.12.60498`), installed by Roman for this run, logged in to a demo account (account type `Demo`, $ 10 008, 1:10, two open positions), left running as is (pid 14976 for the whole run). Runs R, N, R, N, R, N, 20 reps each, attached to the running cTrader. Scenario `ctrader-windows.json` (13 read-only steps, same file for both stacks).

The macOS run's cTrader build flavour and server are unknown (see the correction in `RUN-macos.md`), so the two cTrader benches are not the same build or server.

Notes on the scenario, true for both stacks:
- This build exposes no Market Watch list content to UIA: no symbol rows and no group headers in either tab (checked on screen: All symbols shows collapsed groups), and the snapshots were not truncated. The draft's search-result, symbol-row and symbol-count steps could not pass on either stack (1-rep check: both timed out on the search result; while waiting, both reported UIA timeouts from cTrader's UI thread), so they were replaced before the bench by the steps in the file: the search value read back, the Market Watch tab switch proved by the Create watchlist button, the History and Positions tabs, and a count of open position rows.
- A step costs 390-580 ms on both stacks: one read of cTrader's tree (about 845 nodes; a full snapshot takes about 0.55 s on both), so the app sets the floor here, not the driver.

### N (.NET): reliability 60/60 over 3 runs

| step | p50 per run (ms) | p95 per run (ms) |
| --- | --- | --- |
| 00_fill_search_fill | 451.84 / 454.91 / 441.39 | 513.16 / 498.53 / 500.75 |
| 01_expect_search_value | 423.22 / 420.34 / 416.68 | 463.49 / 447.39 / 430.28 |
| 02_fill_search_clear | 466.43 / 473.54 / 468.25 | 501.3 / 491.31 / 492.19 |
| 03_click_all_symbols_tab | 446.15 / 435.53 / 435.18 | 463.71 / 462.6 / 463.69 |
| 04_expect_all_symbols_no_create | 411.56 / 413.5 / 407.17 | 421.97 / 430.46 / 426.67 |
| 05_click_watchlists_tab | 428.66 / 433.21 / 426.7 | 461.24 / 459.92 / 436.23 |
| 06_expect_watchlists_create | 416.91 / 414.09 / 408.69 | 438.96 / 441.06 / 415.74 |
| 07_click_history_tab | 545.85 / 540.54 / 521.52 | 587.17 / 564.9 / 543.04 |
| 08_expect_history_grid | 520.81 / 528.37 / 534.61 | 555.54 / 558.15 / 578.39 |
| 09_click_positions_tab | 579.28 / 562.76 / 551.32 | 696.72 / 644.87 / 627.91 |
| 10_expect_positions_grid | 458.44 / 452.4 / 451.14 | 537.62 / 522.64 / 495.69 |
| 11_count_positions_count | 388.24 / 393.35 / 396.47 | 456.63 / 415.94 / 429.47 |
| 12_snapshot_main_snapshot | 564.07 / 565.62 / 560.17 | 608.81 / 598.9 / 599.9 |
| snapshot x20 after reps | 564.21 / 556.24 / 572.96 | 601.37 / 615.68 / 601.47 |

RSS before/after 200 snapshots (MB): 80.7 -> 81.2, 79.1 -> 80.3, 82.1 -> 80.1

### R (Rust): reliability 60/60 over 3 runs

| step | p50 per run (ms) | p95 per run (ms) |
| --- | --- | --- |
| 00_fill_search_fill | 446.66 / 449.99 / 424.99 | 493.91 / 485.66 / 459.9 |
| 01_expect_search_value | 433.72 / 435.8 / 424.07 | 469.46 / 466.04 / 450.17 |
| 02_fill_search_clear | 459.59 / 451.62 / 461.45 | 488.42 / 468.25 / 472.03 |
| 03_click_all_symbols_tab | 426.21 / 411.44 / 427.25 | 471.24 / 445.03 / 451.27 |
| 04_expect_all_symbols_no_create | 414.02 / 394.34 / 399.75 | 598.57 / 417.01 / 427.26 |
| 05_click_watchlists_tab | 436.05 / 415.1 / 404.23 | 481.15 / 443.35 / 422.54 |
| 06_expect_watchlists_create | 406.62 / 391.15 / 387.29 | 462.18 / 411.45 / 417.7 |
| 07_click_history_tab | 532.72 / 516.73 / 524.12 | 563.62 / 537.98 / 556.02 |
| 08_expect_history_grid | 519.34 / 506.56 / 510.55 | 603.7 / 537.14 / 586.77 |
| 09_click_positions_tab | 549.9 / 552.77 / 549.04 | 579.67 / 634.55 / 600.68 |
| 10_expect_positions_grid | 451.81 / 433.06 / 435.89 | 507.55 / 460.71 / 463.19 |
| 11_count_positions_count | 395.5 / 403.52 / 385.1 | 449.76 / 441.35 / 427.05 |
| 12_snapshot_main_snapshot | 584.15 / 566.82 / 565.89 | 629.46 / 647.27 / 598.14 |
| snapshot x20 after reps | 594.3 / 554.61 / 582.07 | 639.14 / 591.9 / 622.82 |

RSS before/after 200 snapshots (MB): 18.1 -> 19.9, 20.6 -> 21.7, 18.6 -> 21.3

## CPU and memory (extra runs, sampled every 1 s)

Extra runs after the bench, same binaries and scenario: cTrader R, N, R, N (20 reps each), then the fixture R, N
(50 reps). A PowerShell sampler read every second: driver CPU time and working set/private bytes, cTrader CPU time
and the total system CPU (`\Processor(_Total)\% Processor Time`). Raw samples: `windows-real/cpu-*.csv`,
summaries `windows-real/cpu-*-summary.json`. All runs passed (20/20, 50/50). CPU is given in % of one core;
the machine has 16 logical CPUs, so 100% of one core is 6.25% of the machine. A cTrader run is 480 driver
operations (20 x 13 steps, then 20 + 200 snapshots) plus 5 cold starts; driver figures include those cold starts.

cTrader with no driver attached, measured for 60 s right after: 13.4% of one core, working set 718 MB, system 3.2%.

| | R run 1 | R run 2 | N run 1 | N run 2 |
| --- | --- | --- | --- | --- |
| wall time, s | 251.4 | 248.1 | 254.6 | 251.7 |
| driver CPU, s | 6.48 | 6.23 | 8.69 | 8.64 |
| driver CPU per operation, ms | 13.5 | 13.0 | 18.1 | 18.0 |
| driver CPU avg / peak, % of one core | 2.6 / 6.1 | 2.5 / 6.2 | 3.4 / 12.4 | 3.4 / 15.5 |
| driver working set avg / peak, MB | 18.3 / 20.8 | 18.7 / 21.5 | 85.7 / 109.8 | 85.6 / 112.6 |
| driver private bytes peak, MB | 8.4 | 9.1 | 79.5 | 82.7 |
| cTrader CPU, s (% of one core) | 262.5 (104.4) | 259.4 (104.6) | 265.6 (104.3) | 263.8 (104.8) |
| cTrader CPU above idle per operation, ms | 477 | 471 | 482 | 479 |
| system CPU avg, % | 11.5 | 12.7 | 12.4 | 11.9 |

So on cTrader the work is in cTrader, not in the driver: each operation costs cTrader about 0.47-0.48 s of CPU
(its UI thread answering UIA), the same for both stacks, which is the whole step time. The driver itself uses
13 ms (R) or 18 ms (N) of CPU per operation.

Fixture (50 reps, about 60 s): R driver CPU 4.78 s (avg 8.1%, peak 23.4% of one core), working set avg 18.9 MB,
peak 22.4 MB, private peak 9.6 MB; N driver CPU 5.91 s (avg 9.9%, peak 32.2%), working set avg 95.9 MB, peak
115.9 MB, private peak 83.9 MB. System CPU avg 14.1% (R), 14.0% (N).

Full per-step min / p50 / p95 / max / mean tables of every run: `windows-real/DETAIL.md`.
## Not run

- MCP check (RUNBOOK 6) and the macOS TCC step: out of scope for this run.

