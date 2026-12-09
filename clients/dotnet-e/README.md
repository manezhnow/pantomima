# Pantomima.Client (E)

The C# client of Pantomima E (ADR 0006, phase 1). D's client in `clients/dotnet` is a separate, older line.

- Wire types come from `Pantomima.Protocol` and `Pantomima.Model`; the client declares none (rule 8). Method names,
  params and results are taken from the registry (`Wire.cs`), and a test fails when a registry method is missing.
- The driver is started as a process and spoken to over stdio (`Desktop.LaunchAsync`); any other pair of streams
  works through `Desktop.ConnectAsync`. The path comes from `DriverOptions.Path`, else `PANTOMIMA_DRIVER`, else
  `pantomima-driver` on PATH.
- A JSON-RPC error becomes `PantomimaException`: domain errors (-32000) carry `Kind`, `Hint`, `Candidates` and
  `Last`; protocol errors (-32602 and so on) have no kind. A driver that cannot start or exits mid-call gives
  `DriverConnectionException` with its exit code and the end of its stderr. Nothing hangs and nothing is swallowed.
- All waiting happens in the engine (`ClickAsync`, `ExpectTextAsync`, ...); the client never polls (rule 9).

```csharp
await using var desktop = await Desktop.LaunchAsync();
var app = await desktop.LaunchAppAsync(@"C:\Apps\PantomimaSceneWpf.exe");
await app.GetByTestId("editor").FillAsync("hello");
await app.GetByRole(Role.Button, "Save").ClickAsync();
await app.GetByTestId("status").ExpectTextAsync("Saved: hello");
```

## Clicks and their effect

`ClickAsync()` (via `Auto`) takes the element's semantic route and checks its effect where the route has a proof:
a select, an expand, a toggle (`ActionResult.Effect` is `Confirmed` or `Unverified`). When a select or expand said
yes and its proof did not hold within the effect window, the engine repeats it once with a pointer click at the
centre of the visible bounds and checks the same proof (`Route.Pointer`). It never repeats an invoke or a toggle:
they are not idempotent, and an invoke has no proof, so an invoke that succeeds without an effect (cTrader's Algo
tab) looks like any other invoke. For such elements ask for the pointer yourself:

```csharp
await app.GetByRole(Role.Tab, "Algo").ClickAsync(ClickVia.Pointer);
```

`ClickVia.Semantic` never touches the pointer. A pointer click on a covered element is `not_actionable`, naming
what covers it.

Tests: `dotnet test clients/dotnet-e/tests/Pantomima.Client.Tests`. They start `tests/Pantomima.Testkit.Host`, a
driver process with every ring of E on the in-memory scene and the fake clock, so they run on any OS.
