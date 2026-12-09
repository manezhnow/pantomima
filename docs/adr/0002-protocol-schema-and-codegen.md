# 0002. A JSON Schema generated from the Rust types

Status: superseded by [0002-E](0002-E-protocol-schema-from-registry.md)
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

## How it is built

- Params live in `crates/pantomima-protocol/src/methods.rs`; `src/schema.rs` lists every method
  with its params and result type and builds the document with `schemars`. Params are described
  as the driver reads them, results as it writes them, so a field the driver always sends is
  required in the schema.
- `committed_schema_is_up_to_date` fails on a stale schema;
  `PANTOMIMA_UPDATE_SCHEMA=1 cargo test -p pantomima-protocol` rewrites it. Another test checks
  that the method table in `docs/protocol.md` lists the same methods, and the driver's tests call
  every method in the schema to check it is dispatched.
- TypeScript: `packages/pantomima/test/protocol-schema.test.ts` reads `protocol.ts` with the
  TypeScript compiler API and compares every interface and string union with the schema
  (fields, optionality, nullability, enum values), and checks every method the TS packages call.
- C#: `ProtocolTests` compares the enums and records in `Protocol.cs` with the schema by
  reflection, and checks every method the client calls.

## Consequences

- One drift check per client, all against the same file, instead of each parsing Rust.
- Python (and later Kotlin or Swift clients) start from the schema.
- The move in step 1 touches `pantomima-driver/src/main.rs`, which several open PRs edit, so
  it lands after they merge. The architecture thread does this work.
- `schemars` becomes a dependency of the protocol crate only.
