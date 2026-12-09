# Stack bake-off: Rust driver vs full .NET driver

Decides the implementation stack for Pantomima E by measurement. Plan, metrics and weights:
the "Pantomima E: выбор стека" doc, section "Бейк-офф". Spec both drivers implement: [SPEC.md](SPEC.md).

| Folder | What | Who may change it |
| --- | --- | --- |
| `SPEC.md`, `client/`, `tests/`, `bench/`, `fixtures/` | Neutral harness, shared by both stacks | Harness owner only |
| `driver-rust/` | Stack R: Rust driver with MCP inside | Stack R author |
| `driver-dotnet/` | Stack N: C# driver with MCP inside | Stack N author |
| `results/` | Raw JSON from runs | Runs |

Run (per OS, alternate stacks run by run):

```
BAKEOFF_DRIVER=<driver exe> BAKEOFF_APP=<fixture exe/.app> dotnet test tests/Bakeoff.Conformance
dotnet run --project bench/Bakeoff.Bench -c Release -- fixture --driver <exe> --app <fixture> --other <fixture> --out results/<os>-<stack>-<n>.json
```

`--other` is a second copy of the fixture: it is launched last, so it holds the foreground while the
first copy is driven in the background.
