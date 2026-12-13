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

## Scoped locators (`within`)

A locator built from another one searches inside it: `within` on the wire, rule 15. The parent must be exactly
one element on screen. When there is none yet, the call waits for it within its timeout. Two or more on screen is
a strict error that names the parent and lists its candidates. Hidden copies of the parent (offscreen, empty
bounds) do not count. Chains nest. The shared examples are in `protocol/selectors.corpus.json`.

```csharp
var chart = app.Locator(new Selector(TestId: "ChartView_AId", Name: "GBPUSD"));
await chart.GetByTestId("TimeframeSelectorButton_AId").ClickAsync();
```

`Has(selector)` keeps only the matches that have a descendant matching `selector` (`has` on the wire), on screen or
not. With `within`, it picks one parent among look-alikes by what the parent holds. For example, cTrader's charts
are all `ChartContainerViewModel`, and only the symbol text inside each one tells them apart:

```csharp
var chart = app.GetByName("cTrader.ViewModels.Charts.Detached.Container.ChartContainerViewModel")
    .Has(new Selector(TestId: "SymbolSelectorControlTextBlock_AId", Name: "GBPUSD"));
await chart.GetByTestId("TimeframeSelectorButton_AId").ClickAsync();
```

`has` cannot have its own `within`. Rows left unread off screen (`contentUnread`) have no descendants to match.

There is no `nth`: an index into the matches breaks when the layout changes.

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

## NUnit fixtures and Allure reports (`Pantomima.Client.NUnit`)

Phase 3 of ADR 0006. The client itself knows neither NUnit nor Allure; `Desktop.Observer` (an `ICallObserver`) sees
every call with its params, its locator's selector and how it ended, and `Pantomima.Client.NUnit` builds on it:

- `AllureSteps`: every client call becomes an Allure step of the running test (`click {testId="save"}`,
  `fill {testId="editor"} with "hello"`), with its params as JSON and the route and effect of an action. A domain
  error (timeout, strict, not actionable) makes the step failed, a broken driver or connection makes it broken.
- `PantomimaTest`: a base fixture with `[AllureNUnit]`. `Step(name, body)` groups calls under a named step; when the
  body fails it attaches the app's tree (an indented outline and the snapshot JSON) and a screenshot at that moment,
  once per test, before the derived fixture's tear-down can change the screen. A failure outside a step is captured
  by the base `[TearDown]`.
- `Report.CaptureAsync(app)` and `Report.Attach(...)` for the same by hand. Every attachment also lands in NUnit
  (`TestContext.AddTestAttachment`, so in the TRX), and a capture never hides the test's own error: a driver that
  cannot answer leaves a note instead.

```csharp
public sealed class SaveTests : PantomimaTest
{
    private Desktop _desktop = null!;
    private App? _app;
    protected override App? AppUnderTest => _app;

    [SetUp]
    public async Task Open()
    {
        _desktop = await Desktop.LaunchAsync();
        _desktop.Observer = new AllureSteps();
        _app = await _desktop.LaunchAppAsync(@"C:\Apps\PantomimaSceneWpf.exe");
    }

    [TearDown]
    public async Task Close() => await _desktop.DisposeAsync();

    [Test]
    public Task Save_shows_the_text() => Step("save the text", async () =>
    {
        await _app!.GetByTestId("editor").FillAsync("hello");
        await _app.GetByRole(Role.Button, "Save").ClickAsync();
        await _app.GetByTestId("status").ExpectTextAsync("Saved: hello");
    });
}
```

Results go to `allure-results` next to the test assembly, or to the `directory` of the `allureConfig.json` that
`ALLURE_CONFIG` names; `allure serve <dir>` shows them. The cTrader gate scenarios (`tests/Pantomima.Client.CTrader`)
run on these fixtures. Tests: `dotnet test clients/dotnet-e/tests/Pantomima.Client.NUnit.Tests`.

Tests: `dotnet test clients/dotnet-e/tests/Pantomima.Client.Tests`. They start `tests/Pantomima.Testkit.Host`, a
driver process with every ring of E on the in-memory scene and the fake clock, so they run on any OS.
