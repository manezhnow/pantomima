# Results, 2026-12-03

Raw lines are in the `.jsonl` files here and in the `EXP {json}` lines of the Experiments job logs.

| # | Verdict | What the numbers say | Change on the branch |
|---|---|---|---|
| E1 | **pass** | main: 10 of 20 presses that open an alert or menu report "element is gone", and a retry opens a second menu. Prototype: 20/20 succeed with one press each (two runs). The press itself still takes about 2.1 s, because AXPress blocks until the AX messaging timeout. | `ax.rs`: `kAXErrorCannotComplete` after a press means "outcome unknown" (`Unverifiable`), not `Gone` |
| E2 | **partial** | main: while the app hangs, `count(window)` says 0. Prototype: the window stays (count 1) and a wait outlasts the hang. The first call costs 2 s (one AX timeout), the next ones 3 ms thanks to a 1 s back-off. A read inside the busy window still times out with "no element matches", which hides the real cause. | `ax.rs`: last known windows and their info are kept while the app does not answer; busy back-off per pid |
| E3 | **pass** | main, Win11 VM: 10/10 fail. Notepad and Calculator report the ApplicationFrameHost pid, `close` fails, Calculator stays open. Prototype (0395274): 10/10 pass with Notepad open alongside. `launch` returns CalculatorApp.exe, `app=<pid>` sees only the Calculator window, `close` works and leaves nothing. `close` takes about 2.2 s: the polite taskkill does not end a Store app, so the 2 s wait runs out and /F follows; WM_CLOSE to the frame (as A did) would likely be faster. Lines in `e3-proto-win11.jsonl` (trimmed). | `uia.rs`: a frame window reports the hosted app's pid; `apps.rs`: handed-off apps are closed by pid |
| E4 | **pass** on Windows and macOS | Two dogfood samples each. Windows: the false `suspected_noop` on charmap is gone. macOS: 0 in both. Step time: calculator click 477 ms on the branch vs 652 ms on main in the second sample (the first sample's +62 ms was runner noise). Linux: the masked password still reported `suspected_noop`, and the settle wait added 1.5 s; a fix that accepts a masked read-back is in the next run. | `engine.rs`: one settle loop in `Session::act`, bounded by the call's timeout and 1.5 s |
| E5 | **fail** for the old ideas on 7-Zip; a new bug found on WPF | 7-Zip, System32, 4665 items: raw `FindAll` with 24 properties 7.4 s, with 3 properties 6.0 s, `FindFirst` with the filter in UIA 3.1 s; the engine's count, find and select take 2.2 s each. The current cached subtree read already beats the old tricks; 7-Zip has no ItemContainerPattern. WPF grid, 5000 rows: ItemContainer reaches row 4000 and realizes it (2.5 s by walking; a one-call lookup is in the next run). The engine finds 0 rows: there is no `row` role, grid rows map to `listitem`, and only the rows on screen exist. | none yet |

## What this means

- E1, E3 and E4 are worth a PR each: small, measured, no regressions in the AppKit suite or dogfood.
- E2 needs one more step before a PR: report "the app is not responding" instead of "no element matches" when the target app is busy.
- E5: the count under 1 s goal is not reachable by the old UIA tricks on Win32 lists. The real gap is virtualized grids (WPF, and cTrader is WPF): rows off screen are invisible to selectors. ItemContainer + Realize works there, so the next experiment is a `row` role and a find that falls back to ItemContainer.
