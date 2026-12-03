# Experiments: ideas from earlier Pantomima versions

Each experiment pits an approach an earlier version (A: DesktopAutomation, B: Pantomima Mac+Win,
C: Pantomima .NET macOS) used against what the current code does, on a real app, with a pass
criterion. A step first measures the current code; a prototype follows only if it fails.
Results go to `experiments/results/`. The `Experiments` workflow runs them; it never gates.

| # | Question | Earlier versions | Where | Pass when |
|---|---|---|---|---|
| E0 | What passes today in strict dogfood? | – | dogfood on 3 OSes | baseline, no criterion |
| E1 | A press that opens an alert, sheet, menu or window | A: -25204/-25205 mean "outcome unknown", then check what changed | macOS, `appkit_experiments_app.swift` | 20/20 presses report success, one press each |
| E2 | Reads and waits while the app does not answer for 3 s | A, B: a "did not answer" kind that is retried | macOS (then Windows) | waits outlast the hang; no read reports the window gone |
| E3 | Store app windows on Windows 11 belong to ApplicationFrameHost | B: map the frame to the real app's process | Win11 VM | 10/10: `app=<pid>` finds only that app, `close` works, with another Store app open |
| E4 | The wait for an action's effect lives in each backend | A, B, C: one wait in the core, inside the call's timeout | dogfood on 3 OSes | 0 false `suspected_noop`; median step time +50 ms at most |
| E5 | Long lists | A, B: UIA filter in the cache request, ItemContainer + Realize; C: off-view rows without cells | Windows: 7-Zip System32, WPF 10,000 rows | same answers, ≥3× faster, count under 1 s |
