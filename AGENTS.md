# Working on Pantomima

- Build and test: `cargo build && cargo test`, then `pnpm install && pnpm build && pnpm test`.
  The TypeScript tests spawn `target/debug/pantomima-driver`, so build the driver first.
- .NET client: `cd clients/dotnet && dotnet format --verify-no-changes && dotnet test` (needs the driver too).
- Rust style: `cargo fmt` (see `rustfmt.toml`) and `cargo clippy --workspace --all-targets -- -D warnings`.
- Protocol changes touch `crates/pantomima-protocol` (types, and the method table in `src/schema.rs`),
  the generated `protocol/pantomima.schema.json` (`PANTOMIMA_UPDATE_SCHEMA=1 cargo test -p pantomima-protocol`),
  `packages/pantomima/src/protocol.ts`, `clients/dotnet/src/Pantomima/Protocol.cs` and `docs/protocol.md`.
  Client tests check their mirrors against the schema. Bump `PROTOCOL_VERSION` on breaking changes.
- Engine behaviour (selectors, waiting, strictness, snapshots) belongs in `pantomima-core`, never
  in a platform backend. Backends only read their tree (`Backend::subtree`, ADR 0005) and perform actions.
- Test engine behaviour through the mock backend and `fixtures/*.json`, so tests run on any CI runner.
- Architecture: read `ARCHITECTURE.md` before changing module boundaries or the protocol; decisions are in
  `docs/adr`. `python3 scripts/check-architecture.py` checks crate and package boundaries.
