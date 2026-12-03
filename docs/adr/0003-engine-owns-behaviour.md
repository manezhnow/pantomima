# 0003. The engine owns behaviour; backends do one thing to one node

Status: accepted; how backends read trees and who parses key chords superseded by [0005](0005-batched-tree-reads-and-chords-in-core.md)
Date: 2026-12-02

## Context

There are four backends today (UI Automation, Accessibility, AT-SPI, mock) and two more are
planned (Android, iOS). Logic written inside a backend is written four to six times, drifts
between platforms, and can't be tested on a normal CI runner. The mock backend is what makes
the engine testable anywhere, so it must behave like a real backend.

## Decision

- `pantomima-core` owns selectors, matching, auto-waiting, strict mode, snapshots and refs,
  mapping `BackendError` to `ErrorKind`, and platform-neutral helpers that backends share
  (for example `pointer::click_point` and `classify_hit`).
- A backend implements `Backend`: list roots and children, read `ElementInfo`, perform one
  `Action` on one node. It may look at a node's neighbours when the platform API needs that
  (a combobox's popup), but it doesn't search the tree by selector or wait for matches.
- Actions try the semantic route first and fall back to input only when there is none. The
  result reports the route used and claims `confirmed` only after reading the tree back.
- A backend refuses with a clear error instead of guessing (no bounds, covered, off-screen,
  no such option).
- Backends don't depend on each other or on the driver. Shared code moves to core.
- Every new action or state is implemented in the mock backend with a fixture, and every real
  backend either supports it with an e2e test or returns `unsupported`.

## Consequences

- Engine features ship once for every platform and are tested on any runner.
- When two backends grow the same helper, that's a signal to move it into core.
- Core grows a little platform-neutral code (geometry, hit classification) that only some
  backends use. That's fine.
- Waiting for an action's effect is engine behaviour: `Session::act` re-reads the element for
  up to 1.5 s, within the call's timeout, before it reports `suspected_noop`, and compares a
  fill's read-back with the same `same_text` and mask rules on every platform. Backends may
  still wait on their own; that wait should shrink as the engine's takes over.
