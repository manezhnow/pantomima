# Pantomima architecture

> **Version E is the current line.** Its architecture is [ADR 0006](docs/adr/0006-target-architecture-e.md)
> (target layout, ports, rings, and the rules CI checks), with [ADR 0007](docs/adr/0007-no-element-handles.md),
> [ADR 0008](docs/adr/0008-one-role-vocabulary.md), [0001-E](docs/adr/0001-E-protocol-is-the-contract.md),
> [0002-E](docs/adr/0002-E-protocol-schema-from-registry.md) and the domain terms in [CONTEXT.md](CONTEXT.md).
> E lives in `src/`, `tests/`, `tools/` and `Pantomima.E.slnx`. `tests/Pantomima.ArchTests` and the
> `E` workflow check its ring rules.
>
> Everything below describes **version D** (`crates/`, `packages/`, `clients/`). D is kept as a
> reference for platform behaviour and is not the target for new work.

This page is the map every change should fit. Decisions behind it are in
[docs/adr](docs/adr/README.md). If a change needs to break a rule here, write or amend an ADR
in the same PR instead of working around it.

## The shape

```text
 clients (thin)     TS `pantomima` · @pantomima/test · CLI · MCP · .NET · (Python)
                                   │
 contract           JSON-RPC 2.0 over stdio · crates/pantomima-protocol (source of truth)
                                   │
 driver             crates/pantomima-driver: method dispatch, app processes
                                   │
 engine             crates/pantomima-core: selectors, waiting, strict mode, snapshots, refs,
                    error kinds, shared action helpers (e.g. pointer click checks)
                                   │  trait Backend
 backends           windows-uia · macos-ax · linux-atspi · mock
```

Dependencies only point down. Nothing below the contract knows which client is talking, and
no client knows which backend is running.

## Modules and their jobs

| Module | Owns | Must not |
| --- | --- | --- |
| `pantomima-protocol` | Every type that crosses the wire, including each method's params and result, `PROTOCOL_VERSION`, the role vocabulary, the generated schema (`protocol/pantomima.schema.json`) | Depend on any workspace crate; contain behaviour |
| `pantomima-core` | `Backend` trait, `Action`, selectors, auto-waiting, strictness, snapshots and refs, mapping `BackendError` to `ErrorKind`, platform-neutral helpers backends share | Call platform APIs; depend on a backend or the driver |
| `pantomima-backend-*` | Walking one platform's tree, reading `ElementInfo`, performing one `Action` on one node, native role mapping (`roles.rs`) | Depend on another backend or the driver; parse selectors; wait or retry for a match; decide strictness |
| `pantomima-backend-mock` | A fixture-driven backend that behaves like a real one, so engine and client tests run anywhere | Grow test-only shortcuts that real backends can't honour |
| `pantomima-driver` | CLI flags, picking a backend, JSON-RPC dispatch, launching and closing app processes | Hold engine logic (it calls `Session`) |
| `packages/pantomima` (TS), `clients/dotnet`, later `clients/python` | Idiomatic API over the protocol: `Desktop`, `App`, `Locator`, assertions | Re-implement engine behaviour (matching, waiting for actions, strictness) client-side |
| `experiments/`, `crates/*/tests/experiments.rs`, the `Experiments` workflow | Measurements of ideas from earlier versions against the current code on real apps, with their results; they never gate | Hold product code or be depended on |
| `packages/cli`, `packages/mcp`, `packages/test` | User-facing surfaces built on the public TS client API | Spawn the driver or speak JSON-RPC directly (they go through `pantomima`) |

`scripts/check-architecture.py` checks the dependency rules above in CI
(`.github/workflows/architecture.yml`).

## Rules that keep the system from drifting

### Protocol ([ADR 0001](docs/adr/0001-protocol-is-the-contract.md), [ADR 0002](docs/adr/0002-protocol-schema-and-codegen.md))

1. `crates/pantomima-protocol` is the single source of truth for wire shapes, method params
   included. It generates `protocol/pantomima.schema.json`; client copies
   (`packages/pantomima/src/protocol.ts`, `clients/dotnet/src/Pantomima/Protocol.cs`) mirror it,
   never add shapes or fields of their own, and are checked against the schema in their tests.
2. A wire change lands in one PR across the Rust types, the regenerated schema
   (`PANTOMIMA_UPDATE_SCHEMA=1 cargo test -p pantomima-protocol`), every client mirror and
   `docs/protocol.md`. A new method that a client doesn't expose yet is fine; a mirror that
   disagrees with the schema is not, and fails that client's tests.
3. Additive changes (new method, new optional field, new enum value clients must tolerate)
   keep `PROTOCOL_VERSION`. Removing or renaming anything, or changing a meaning, bumps it.
4. Names on the wire: methods `noun.verb` in camelCase (`locator.selectOption`), fields
   camelCase, enum values snake_case.
5. New error conditions map to an existing `ErrorKind` where one fits. Add a kind only with a
   protocol doc entry, and prefer a precise kind over `backend`, which means "the platform
   failed", not "the caller asked for something that doesn't exist".

### Engine and backends ([ADR 0003](docs/adr/0003-engine-owns-behaviour.md))

6. Anything that would otherwise be written once per platform (finding, waiting, retrying,
   strictness, geometry checks, read-back policy, parsing key chords) goes in `pantomima-core`.
   A backend answers "what is this subtree", "what is this node" and "do this one thing to
   this node". The engine reads trees with `Backend::subtree`, never by walking `children` and
   `info` itself; a backend that can read a subtree in one platform call overrides it and tests
   the override against the default `read_subtree`
   ([ADR 0005](docs/adr/0005-batched-tree-reads-and-chords-in-core.md)).
7. Backends try semantic routes first (UIA patterns, AX actions, AT-SPI actions), then input.
   They report the route they actually used and only claim `confirmed` after reading the tree
   back.
8. A backend refuses rather than guesses: missing bounds, covered or off-screen targets and
   unknown options are errors with a hint, not a click somewhere.
9. Every new `Action` or state is implemented in the mock backend, with a fixture, so its
   engine and client tests run on any runner. Each real backend gets an e2e test against
   `fixtures/apps`, or the PR says which platform is not supported yet and returns
   `unsupported` there. On Windows the main e2e target is the WPF app (`tests/wpf.rs`, native
   UIA providers, as in the apps Pantomima is for); the WinForms app (`tests/winforms.rs`) stays
   as the check for legacy apps behind the MSAA proxy.
10. Native roles map onto the shared `Role` list in each backend's `roles.rs`. A new role is a
    protocol change (rule 2).

### Clients ([ADR 0004](docs/adr/0004-thin-clients-with-parity.md))

11. Clients are thin: they build params, call a method, and turn `error.data` into a typed
    error with `kind`, `candidates` and `hint`. Client-side retrying is only for assertions
    (`expect`), which poll the driver.
12. All clients find the driver the same way: an explicit path, then `PANTOMIMA_DRIVER`, then
    a binary shipped with the client package, then a local `target/{debug,release}` build,
    then `PATH`. They honour `PANTOMIMA_BACKEND` and `PANTOMIMA_FIXTURE` the same way.
13. API names follow the TS client, adapted to the language's conventions (`getByRole`,
    `GetByRole`, `get_by_role`). A feature added to one client is listed as missing in the
    others' READMEs until it lands there.
14. State that must outlive one client process (sessions for the CLI) is a transparent relay
    of the protocol. Methods a relay adds (`session.*`) are documented in `docs/protocol.md`.
    Long term the relay moves into the driver so every client can share it.

### Repository hygiene

15. Each workstream adds its own workflow file; `ci.yml` stays shared and small.
16. `docs/protocol.md` describes what `main` does today. "Planned" lists are kept current.
17. Tests are never skipped to get green; a platform that can't do something returns
    `unsupported` and the test asserts that.

## Where new things go

| You are adding | Put it in |
| --- | --- |
| A new action (`locator.foo`) | `Action` in core, its params type and an entry in `pantomima-protocol/src/schema.rs`, a method in the driver, wire docs, every backend (or `unsupported`), the mock, the TS client; other clients follow (rule 13) |
| A new element field or state | `pantomima-protocol` + all mirrors + docs (rule 2), then backends fill it |
| A selector feature | `pantomima-core/src/selector.rs` and the engine, tested through the mock |
| A platform-specific workaround | That backend only, with a comment saying why |
| A new platform (Android, iOS) | A new `pantomima-backend-*` crate behind the same trait; nothing above core changes |
| A new language client | `clients/<lang>`, a mirror of the protocol checked against `protocol/pantomima.schema.json` in its tests (or generated from it), its own workflow |

## Reviews

An architecture review runs on every PR. It blocks only when a rule above is clearly broken
in a way that would be expensive to undo later, most of all protocol divergence between Rust
and a client. Everything else is advice the PR author may take now, later, or not at all.
