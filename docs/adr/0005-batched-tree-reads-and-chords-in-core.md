# 0005. Backends read whole subtrees; key chords are parsed in core

Status: accepted
Date: 2026-12-03
Supersedes: part of [0003](0003-engine-owns-behaviour.md) (how a backend reads its tree, and who parses keys)

## Context

ADR 0003 gave backends a node-by-node interface: `roots`, `children`, `info`. The engine
walked the tree with it, so a query over a window made two cross-process calls per element.
Every platform can do better: UI Automation fetches a subtree with its properties in one
`TreeScope_Subtree` cache request, macOS reads several attributes per element with
`AXUIElementCopyMultipleAttributeValues`, and AT-SPI's `GetTree`/cache interfaces send whole
trees. The Windows backend already batches behind `children` and `info` with its own cache and
staleness rules, which the engine can't see and the other backends would have to copy.

Separately, each real backend parses chords such as `Mod+Shift+S` and the `Mod++` edge case
itself, three times, with tests that drift.

## Decision

- `Backend::subtree(node, max_depth)` returns `node` and its descendants in tree order with
  their `ElementInfo` and depth. The engine reads trees only through it: queries, snapshots,
  inspection and recording. `children` and `info` stay for single reads (actionability checks,
  refs, candidates).
- The trait's default builds the subtree from `children` and `info`, so a backend works
  without overriding it. A backend whose platform reads subtrees in one call overrides it, and
  its tests check that the override returns what the default does on the same tree.
- `Gone` for the starting node is an error; descendants that vanish during the read are left
  out. Hidden elements are included: queries match them, and the engine decides what to show.
- Key chords are parsed in core into a platform-neutral chord (modifiers plus one key). A
  backend maps that chord to native key codes and sends it; it does not parse strings.

## Consequences

- A query costs one subtree read per root instead of two calls per element, once a backend
  overrides `subtree`. Backend-private caches for tree walks can go.
- Snapshots read hidden subtrees they then skip. That is cheap with a batched read; with the
  default it costs the same calls a query already makes.
- Where a platform builds the children of hidden list rows one call at a time, the backend may
  report a hidden row without children: the row stays matchable, its cells appear once it is
  scrolled into view. Windows does this for classic Win32 list rows, whose cells cost a
  cross-process message per property (a 7-Zip folder of 4665 files took about 80 s per query).
  `children` and `subtree` agree on it, so the conformance rule above still holds.
- A second read path: a part with an item role (`row`, `listitem`, `treeitem`) and an exact
  name also asks each `table`, `list` or `tree` the query reads for its items by that name
  (`Backend::find_items`), so a virtualizing grid's rows out of view are found. The engine
  decides when to ask; the backend only maps the lookup to the native one (UIA
  `ItemContainerPattern` on Windows) and returns `None` by default. It never changes the UI:
  an item that is not built is reported as it is and realized only when an action scrolls it
  into view.
- Follow-up work: override `subtree` in the Windows (cache request), macOS and Linux backends,
  each with an e2e check against `fixtures/apps`; move chord parsing into core with the
  backends' existing tests.
