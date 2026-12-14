# Working on Pantomima

## Version E (current)

- E is a .NET 10 rewrite in `src/`, `tests/` and `tools/` (`Pantomima.E.slnx`). Its architecture,
  rings and CI rules are in `docs/adr/0006-target-architecture-e.md`, with ADRs 0007, 0008, 0001-E and 0002-E.
  Domain terms are in `CONTEXT.md`, and platform facts in `docs/platform-facts/`.
- Build and test: `dotnet build Pantomima.E.slnx -c Release && dotnet test Pantomima.E.slnx -c Release`.
  `tests/Pantomima.ArchTests` checks the rings, and `eng/BannedSymbols.PureRings.txt` lists the APIs the pure rings must not use.

## Version D (reference)

Everything below is about version D (Rust `crates/`, TS `packages/`, `clients/dotnet`). It is kept
for reference and its CI still runs, but new work goes into E.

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

## Check locally before pushing

CI needs a full round trip, so run what you can here first. On Linux (cloud agent containers too),
`scripts/setup-linux-dev.sh` installs the .NET SDK from apt (dot.net downloads are often blocked),
the headless desktop for the GTK suites and the Windows/macOS Rust targets. Then, per CI job:

- Rust, TypeScript, architecture: the commands above, plus `python3 scripts/check-architecture.py`.
- Windows and macOS backends: `cargo clippy -p pantomima-backend-windows --target x86_64-pc-windows-msvc --all-targets -- -D warnings`,
  and the same for `pantomima-backend-macos` with `--target aarch64-apple-darwin`. Their e2e tests run only in CI.
- .NET client: `cd clients/dotnet && dotnet format --verify-no-changes && dotnet test`.
- GTK e2e (Rust, C# and `@pantomima/test`) need a Python that can `import gi`; the setup script prints it
  (`/usr/bin/python3.12` on Ubuntu 24.04 when `python3` is newer). For example:
  `PANTOMIMA_E2E_APP=/usr/bin/python3.12 PANTOMIMA_E2E_ARGS=$PWD/fixtures/apps/gtk3_test_app.py scripts/with-linux-desktop.sh dotnet test clients/dotnet/tests/Pantomima.E2E.Tests`
  and `PANTOMIMA_LINUX_E2E=1 PANTOMIMA_PYTHON=/usr/bin/python3.12 scripts/with-linux-desktop.sh cargo test -p pantomima-backend-linux --test gtk -- --test-threads=1`.
- WPF test app compiles on Linux: `dotnet build fixtures/apps/wpf -p:EnableWindowsTargeting=true`.
  The AppKit (.NET for macOS) app builds only on macOS.
- macOS dogfood on a real Mac: `scripts/dogfood/tart-macos.sh [ref]` runs `scripts/dogfood/macos.mjs` in a
  throwaway clone of the `pantomima-dogfood-base` Tart VM (set-up steps in the script) and copies the results back.
- Windows dogfood on a real desktop: `scripts/dogfood/utm-windows/run.sh [out] [ref]` runs it in a throwaway
  clone of the `pantomima-win-base` UTM VM (Windows 11 ARM64; set-up in `scripts/dogfood/utm-windows/README.md`).
- VM and signing environment for E (stable macOS signing identity, TCC in Tart, autologon and interactive
  session in UTM): `docs/environment.md`, scripts in `scripts/env/`.
