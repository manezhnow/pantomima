# 0004. Thin clients that behave the same

Status: accepted
Date: 2026-12-02

## Context

People will use Pantomima from TypeScript, C#, Python and through agents (CLI, MCP). They will
move between them and expect the same locator to behave the same way. If clients start
matching elements, waiting or retrying on their own, the behaviour forks by language.

## Decision

- A client builds params, calls a method and turns `error.data` into a typed error with
  `kind`, `candidates` and `hint`. Matching, auto-waiting for actions and strictness happen in
  the engine. The only client-side polling is assertions (`expect`), which re-ask the driver.
- The CLI, MCP server and `@pantomima/test` use the public API of the TS client; they don't
  spawn the driver or speak JSON-RPC themselves.
- Driver discovery is the same in every client: explicit path, `PANTOMIMA_DRIVER`, a binary
  shipped with the client package, a local `target/{debug,release}` build, then `PATH`.
  `PANTOMIMA_BACKEND` and `PANTOMIMA_FIXTURE` work the same everywhere.
- API names follow the TS client in each language's style. When one client gains a feature,
  the others' READMEs list it as missing until they catch up.
- Anything that has to outlive one client process (CLI sessions today) is a transparent relay
  of the protocol, and any methods it adds are in `docs/protocol.md`. When a second client
  needs sessions, the relay moves into the driver (a `--serve` mode) instead of being written
  again per language.

## Consequences

- A new client is mostly a protocol mirror, a connection and a thin `Locator`.
- Some conveniences wait for the engine instead of being patched into one client.
- Parity gaps are visible in READMEs rather than discovered by users.
