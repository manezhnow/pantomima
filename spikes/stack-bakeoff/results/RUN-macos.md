# Run on macOS VMs (Roman's Mac, 2026-12-09)

Host: Apple M2 Pro, 10 cores, 32 GB. Only Tart VMs were used; nothing was installed, signed or granted on the
host. Windows was not run: Roman moved it to a real Windows machine (the UTM VM adds an emulation layer).
Another Tart VM (`ctrader-perf`, idle) was running on the host the whole time. Host load average at the start
of the cTrader bench 3.9 (1 min), at the end 6.8: other work on the host, not the VM.

## Build (VM 1: clone of `pantomima-ctrader-mac`, macOS 26.6.2, 4 vCPU, 8 GB)

rustc 1.100.1, .NET SDK 10.0.405. Times in `vm-macos/build-times.jsonl`, sizes in `vm-macos/sizes.txt`.

| Step | Seconds |
| --- | --- |
| R `cargo build --release`, clean | 52 |
| R incremental (touch `decide.rs`) | 21 |
| N `dotnet publish` single file, self-contained | 23 |
| N incremental (touch `Decisions.cs`) | 11 |
| N NativeAOT publish | 19 (succeeded) |

Binary sizes: R 2.75 MB, N single file 29.9 MB, N NativeAOT 8.9 MB.

## TCC

See `macos-tcc.md` (same VM).

## cTrader bench (VM 2: clone of `macos-golden-gate`, macOS 27.2, 6 vCPU, 10 GB)

cTrader for Mac 0.1.227 preinstalled in the `macos-golden-gate` image, logged in to a demo account, left
(Correction: an earlier version said "`winautotests` on the consstable server". Roman says that combination does not
exist, and nothing recorded in the run proves either name: no window title or server field was saved, and the VM clone
was deleted. Treat build flavour and server as unknown. Both stacks ran against the same cTrader process, so the R/N
comparison holds.) It was
running as is (pid 374 for the whole run). Scenario `ctrader-macos.json` (11 read-only steps, same file for
both stacks), 20 reps per run, runs in the order R, N, R, N, R, N, attached to the running cTrader. The same
binaries as VM 1 were copied over. Raw files: `vm-macos/macos-<stack>-ctrader-<n>.json|log`.

Notes on the scenario, true for both stacks:
- `fill` on the Market Watch search sets AXValue and reads it back (`confirmed`), but cTrader does not filter
  the watchlist: the row count stays 7. So the search step proves the value, not the search result.
- Trade/Algo app sections and the TradeWatch and symbol panel tab headers have no AX action on Mac
  (`no_semantic_route` on both stacks), so the tab switch uses the Market Watch segments.
- Every step costs about 1.1 s on both stacks: that is one read of cTrader's tree (about 800 nodes, 1.1 s for a
  full snapshot on both stacks), so the app's AX side sets the floor here, not the driver.


### N (.NET): reliability 60/60 over 3 runs

| step | p50 per run (ms) | p95 per run (ms) |
| --- | --- | --- |
| 00_fill_search_fill | 1094 / 1317 / 1248 | 1683 / 1564 / 1540 |
| 01_expect_search_value | 1083 / 1279 / 1182 | 1729 / 1492 / 1535 |
| 02_expect_search_row | 1177 / 1351 / 1277 | 1538 / 1604 / 1400 |
| 03_count_search_rows_count | 1021 / 1217 / 1094 | 1516 / 1493 / 1262 |
| 04_fill_search_clear | 1191 / 1314 / 1245 | 1681 / 1539 / 1659 |
| 05_click_all_symbols_tab | 1261 / 1434 / 1360 | 1889 / 1600 / 1635 |
| 06_expect_all_symbols_list | 1149 / 1276 / 1241 | 1537 / 1533 / 1453 |
| 07_count_all_symbols_count | 1034 / 1235 / 1174 | 1544 / 1416 / 1364 |
| 08_click_watchlists_tab | 1170 / 1454 / 1361 | 1297 / 1645 / 1518 |
| 09_expect_watchlists_list | 1132 / 1380 / 1265 | 1683 / 1528 / 1540 |
| 10_snapshot_main_snapshot | 1146 / 1366 / 1295 | 1498 / 1706 / 1404 |
| snapshot x20 after reps | 1136 / 1411 / 1366 | 1197 / 1518 / 1495 |

RSS before/after 200 snapshots (MB): 58.0 -> 58.3, 58.0 -> 58.4, 58.2 -> 58.5

### R (Rust): reliability 60/60 over 3 runs

| step | p50 per run (ms) | p95 per run (ms) |
| --- | --- | --- |
| 00_fill_search_fill | 1144 / 1156 / 1209 | 1270 / 1368 / 1404 |
| 01_expect_search_value | 1065 / 1144 / 1119 | 1168 / 1338 / 1353 |
| 02_expect_search_row | 1130 / 1200 / 1255 | 1324 / 1422 / 1430 |
| 03_count_search_rows_count | 1029 / 1112 / 1122 | 1194 / 1443 / 1416 |
| 04_fill_search_clear | 1089 / 1171 / 1168 | 1237 / 1332 / 1323 |
| 05_click_all_symbols_tab | 1190 / 1308 / 1386 | 1331 / 1407 / 1539 |
| 06_expect_all_symbols_list | 1050 / 1134 / 1195 | 1271 / 1381 / 1338 |
| 07_count_all_symbols_count | 1007 / 1066 / 1120 | 1179 / 1248 / 1260 |
| 08_click_watchlists_tab | 1172 / 1221 / 1316 | 1224 / 1471 / 1404 |
| 09_expect_watchlists_list | 1160 / 1200 / 1192 | 1391 / 1311 / 1297 |
| 10_snapshot_main_snapshot | 1149 / 1179 / 1256 | 1325 / 1494 / 1462 |
| snapshot x20 after reps | 1158 / 1192 / 1273 | 1236 / 1299 / 1393 |

RSS before/after 200 snapshots (MB): 14.6 -> 14.6, 14.6 -> 14.6, 14.6 -> 14.6

## Not run

- Fixture conformance and fixture bench in the VMs (RUNBOOK 3-4): neither VM has Xcode, which the AppKit fixture
  needs (`dotnet workload install macos`). Installing Xcode in a VM was out of scope for this slot; these ran
  on the GitHub macOS runners (`ci-macos-run*`).
- MCP check (RUNBOOK 6) as a separate step: the TCC run covered it from Terminal on both stacks (launch,
  snapshot of Calculator: R 1666 chars, N 1671 chars); click, fill and screenshot over MCP were not run.
