# 0002. A JSON Schema generated from the Rust types

Status: accepted, not built yet
Date: 2026-12-02

## Context

Each client mirrors the protocol by hand: TypeScript in `protocol.ts`, C# in `Protocol.cs`,
Python next. The .NET client already guards its copy with a test that parses the Rust enums.
That works for one client, but every new client would need its own parser of Rust source,
and nothing checks method params and results at all, because they live in the driver.

## Decision

1. Move every method's params and result types into `crates/pantomima-protocol`, next to the
   shapes they use, with a table of method names to their param and result types.
2. Derive `schemars::JsonSchema` on all protocol types and generate
   `protocol/pantomima.schema.json` (JSON Schema 2020-12) with a small binary or test. The
   file is committed.
3. A Rust test fails when the committed schema differs from the generated one, so a change to
   the Rust types can't land without updating the schema.
4. Each client checks its mirror against the schema in its own tests: field names,
   optionality and enum values, for every type the client uses. Clients may generate their
   types from the schema instead; that's their choice, not a requirement.
5. `docs/protocol.md` keeps the prose and examples; the schema is the reference for shapes.

## Consequences

- One drift check per client, all against the same file, instead of each parsing Rust.
- Python (and later Kotlin or Swift clients) start from the schema.
- The move in step 1 touches `pantomima-driver/src/main.rs`, which several open PRs edit, so
  it lands after they merge. The architecture thread does this work.
- `schemars` becomes a dependency of the protocol crate only.
