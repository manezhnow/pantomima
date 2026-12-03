# Results, 2026-12-03

Raw lines are in the `.jsonl` files here and in the `EXP {json}` lines of the Experiments job logs.

| # | Verdict | What the numbers say | Change on the branch |
|---|---|---|---|
| E1 | **pass** | main: 10 of 20 presses that open an alert or menu report "element is gone", and a retry opens a second menu. Prototype: 20/20 succeed with one press each (two runs). The press itself still takes about 2.1 s, because AXPress blocks until the AX messaging timeout. | `ax.rs`: `kAXErrorCannotComplete` after a press means "outcome unknown" (`Unverifiable`), not `Gone` |
| E2 | **partial** | none: the prototype (commits b2c3a58 and earlier on this branch) was taken out of PR #68, because a hung app's cached windows never expire and the error message should come first |
| E3 | **pass** | main, Win11 VM: 10/10 fail. Notepad and Calculator report the ApplicationFrameHost pid, `close` fails, Calculator stays open. Prototype (0395274): 10/10 pass with Notepad open alongside. `launch` returns CalculatorApp.exe, `app=<pid>` sees only the Calculator window, `close` works and leaves nothing. `close` takes about 2.2 s: the polite taskkill does not end a Store app, so the 2 s wait runs out and /F follows; WM_CLOSE to the frame (as A did) would likely be faster. Lines in `e3-proto-win11.jsonl` (trimmed). | `uia.rs`: a frame window reports the hosted app's pid; `apps.rs`: handed-off apps are closed by pid |
| E4 | **pass** | Three dogfood samples. Windows: the false `suspected_noop` on charmap is gone. macOS: 0. Linux: the masked password reported `suspected_noop` until the settle loop accepted a read-back of one mask character per typed one; the third sample has 0 `suspected_noop` on all three OSes and all steps pass as before. Step time stays in runner noise: calculator click 477 and 594 ms on the branch vs 652 ms on main, Windows 7-Zip click 468–712 ms vs 819 ms. | `engine.rs`: one settle loop in `Session::act`, bounded by the call's timeout and 1.5 s |
| E5 | **fail** for the old ideas on 7-Zip; a real gap found on WPF | 7-Zip, System32, 4665 items: raw `FindAll` with 24 properties 7.4 s, with 3 properties 6.0 s, `FindFirst` with the filter in UIA 3.1 s; the engine's count, find and select take 2.2 s each. The current cached subtree read already beats the old tricks; 7-Zip has no ItemContainerPattern. WPF grid, 5000 rows: the engine sees 26 rows (only those on screen), and they are `listitem`, since there is no `row` role. `ItemContainer.FindItemByProperty(Name)` finds row 4000 in under 1 ms; walking item by item takes 1.8–2.5 s; `Realize` brings it into the tree. | none yet |

## What this means

- E1, E3 and E4 are worth a PR each: small, measured, no regressions in the AppKit suite or dogfood.
- E2 needs more before a PR: bound how long cached windows are served (no longer than the call's timeout), and report "the app is not responding" instead of "no element matches" when the target app is busy.
- E5: the "count under 1 s" goal is not reachable by the old UIA tricks on Win32 lists. The real gap is virtualized grids (WPF, and cTrader is WPF): rows off screen are invisible to selectors. ItemContainer + Realize works there, so the next experiment is a `row` role and a find that falls back to ItemContainer.
