# Bake-off runbook (Roman's Mac, VMs only)

Who runs this: a session on Roman's Mac. Rules from Roman: work **only inside the VMs** (UTM Windows 11
ARM64, Tart macOS). Do not install, sign or grant anything on the host. cTrader runs with a **demo account**
and only read-only steps (no orders, no settings changes). The benchmark thread uses the same VMs and
they do not fit in memory together: run one VM at a time and agree slots with it.

Branch: `claude/project-thread-h9c53k`, folder `spikes/stack-bakeoff`. Results go to
`spikes/stack-bakeoff/results/` and are copied back to the host repo checkout (commit them on the branch).

## 0. Per VM: toolchains

- Rust (rustup, stable) and the .NET 10 SDK. Windows: `winget install Microsoft.DotNet.SDK.10`.
  macOS: `brew install --cask dotnet-sdk` and `dotnet workload install macos` (for the AppKit fixture; needs Xcode).
- Record versions: `rustc -V`, `dotnet --version`, OS build, CPU count, RAM, host load (`uptime` on the host).

## 1. Build (record wall time of each command: it is a metric)

```
cd spikes/stack-bakeoff
# stack R
cd driver-rust && cargo build --release && cd ..          # clean build time; then touch one engine file and rebuild: incremental time
# stack N
cd driver-dotnet && dotnet publish src/Pantomima.Driver -c Release -r <win-arm64|osx-arm64> --self-contained -p:PublishSingleFile=true -o out/<rid> && cd ..
# NativeAOT attempt for N on this OS: add -p:PublishAot=true (record success, size, errors)
# fixtures
dotnet build fixtures/wpf -c Release            # Windows
dotnet build fixtures/mac -c Release            # macOS -> .app bundle
```

Exact per-stack commands are in each driver's NOTES.md. Record binary sizes.

## 2. macOS permissions (Tart VM only)

Grant Accessibility (and Screen Recording) inside the VM to each driver binary. Then check which process
macOS asks about / attributes trust to when the driver is started from: (a) `dotnet test` in Terminal,
(b) the bench, (c) an MCP client (`claude mcp add` in the VM if available, otherwise a script that spawns
`<driver> mcp`). Ad-hoc sign (`codesign -s -`) inside the VM if needed and note whether a rebuild drops the
grant. Write findings to `results/macos-tcc.md`.

## 3. Conformance (both stacks, each OS)

```
BAKEOFF_DRIVER=<driver> BAKEOFF_APP=<fixture> dotnet test tests/Bakeoff.Conformance --logger "trx;LogFileName=<os>-<stack>.trx"
```

Do not fix a driver to make a test pass during this run. Record failures as they are. A second round
after fixes is allowed only if both stacks get the same fix window (max 30 min each), logged.

## 4. Fixture bench (alternate R, N, R, N, R, N: 3 runs each)

```
dotnet run --project bench/Bakeoff.Bench -c Release -- fixture --driver <driver> --app <fixture> --other <fixture> --out results/<os>-<stack>-fixture-<n>.json
```

## 5. cTrader bench (read-only, 20 reps, alternate stacks)

1. Start cTrader (demo account, logged in) yourself. Note its pid.
2. Using `snapshot` from either driver, write `results/ctrader-<os>.json` with read-only steps, the same for
   both stacks: focus/fill the symbol search with `EURUSD`, expect a matching result row visible, clear it;
   open the All symbols list and `count` its rows; switch between two app tabs (e.g. Trade, Algo) and
   expect a known element in each; one `snapshot` of the main window. Use testId where cTrader has
   AutomationIds/AXIdentifiers.
3. ```
   dotnet run --project bench/Bakeoff.Bench -c Release -- ctrader --driver <driver> --pid <pid> --scenario results/ctrader-<os>.json --reps 20 --out results/<os>-<stack>-ctrader-<n>.json
   ```

## 6. MCP check (each stack, each OS)

Start `<driver> mcp`, call `launch` on the fixture, `snapshot`, `click` a ref, `fill` a ref, `screenshot`.
Record pass/fail and the snapshot text size in characters (`results/<os>-<stack>-mcp.md`).

## 7. Hand back

Commit `results/` on the branch with a short `results/RUN-<os>.md`: machine, versions, host load, anything
unusual. Do not edit the harness or the drivers in the same commit.
