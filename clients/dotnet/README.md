# Pantomima for .NET

Playwright-style automation and tests for desktop apps, from C#. It drives WPF, WinForms,
AppKit (including .NET for macOS) and GTK apps through the platform accessibility APIs
(UI Automation, macOS Accessibility, AT-SPI), by talking to `pantomima-driver` over stdio.

```csharp
using Pantomima;
using static Pantomima.Assertions;

await using var desktop = await Desktop.ConnectAsync();
await using var app = await desktop.LaunchAsync(@"C:\MyApp\MyApp.exe"); // waits for its window

await app.GetByTestId("editor").FillAsync("hello");
await app.GetByRole(Role.Button, new() { Name = "Save", Exact = true }).ClickAsync();
await Expect(app.GetByTestId("status")).ToHaveTextAsync("Saved: hello");
```

Targets .NET 10. Packages:

| Package | What |
| --- | --- |
| `Pantomima` | `Desktop`, `App`, `Locator`, `Assertions.Expect`, `PantomimaException` |
| `Pantomima.Xunit` | xUnit v3 class fixtures: `DesktopFixture`, `AppFixture` |
| `Pantomima.NUnit` | NUnit base classes: `DesktopTest`, `AppTest` |

## Concepts

- **Locators are lazy.** `GetByRole`, `GetByText`, `GetByTestId`, `GetByRef` and `Locator(selector)`
  build a selector; nothing is looked up until an action or a read. Chain them to search inside
  an element, and use `Nth`, `First`, `Last` or `AllAsync()` to pick among matches.
- **Actions auto-wait** (default 5 s) for exactly one visible, enabled match. Two matches fail at
  once with `ErrorKind.StrictModeViolation`, and `PantomimaException.Candidates` lists them.
- **Assertions retry.** `Expect(locator).ToHaveTextAsync(...)`, `ToHaveValueAsync`, `ToBeVisibleAsync`,
  `ToBeHiddenAsync`, `ToBeEnabledAsync`, `ToBeDisabledAsync`, `ToBeCheckedAsync`, `ToBeFocusedAsync`,
  `ToHaveCountAsync`, and `.Not` for each. Change the default timeout with
  `Assertions.SetDefaultExpectTimeout(ms)`.
- **Apps are scoped.** Locators from an `App` search only that process's windows. For an app that
  is already running, use `desktop.Window("Title")` or `desktop.App(pid)`.
- **Screenshots**: `locator.ScreenshotAsync(new() { Path = "save.png" })` takes a PNG of one
  element, `locator.WindowScreenshotAsync()` or `app.ScreenshotAsync()` of a whole window, and
  `CaptureAsync()` returns the raw `Screenshot` with its size, scale and bounds.
- **Every action reports how it got there**: `ActionResult.Route` (`Semantic`, `BackgroundInput`,
  `ForegroundInput`) and `ActionResult.Effect` (`Confirmed`, `Unverifiable`, `SuspectedNoop`).
- **Not in .NET yet:** the driver's `locator.select`, `locator.selectOption`, `locator.expand` and
  `locator.collapse` (lists, comboboxes, tabs and menus; see `docs/protocol.md`). Setting a slider
  works already: `FillAsync("75")`.
- **Not here yet: pointer gestures.** The driver and the TypeScript client can hover, scroll the
  wheel, drag, and right- or double-click (`locator.hover`, `locator.scroll`, `locator.dragTo`,
  `locator.click` with `button` and `clickCount`; see `docs/protocol.md`). This client does not
  wrap them yet.

## Making your app easy to find

`GetByTestId` matches the platform's automation id:

- **WPF**: `x:Name="save"` or `AutomationProperties.AutomationId="save"`. Give controls with no
  visible text a name with `AutomationProperties.Name="Text editor"`.
- **WinForms**: the control's `Name`; `AccessibleName` for the accessible name.
- **AppKit (.NET for macOS)**: `view.Identifier = "save"` (AppKit reports it as `AXIdentifier`;
  the `AccessibilityIdentifier` property is read-only in the .NET bindings) and
  `view.AccessibilityLabel = "Text editor"`.

Take a snapshot to see what Pantomima sees:

```csharp
var snapshot = await desktop.SnapshotAsync(new() { Scope = app.Window() });
Console.WriteLine(snapshot.Text);
// - window "My App" [ref=s1e1]:
//   - textbox "Text editor" [ref=s1e2]
//   - button "Save" [ref=s1e3]
```

## xUnit

```csharp
using Pantomima;
using Pantomima.Xunit;
using static Pantomima.Assertions;

public sealed class MyAppFixture : AppFixture
{
    // Relative paths resolve against the test output folder.
    protected override string AppPath => @"..\..\..\..\MyApp\bin\Debug\net10.0-windows\MyApp.exe";
}

public sealed class SaveTests(MyAppFixture fx) : IClassFixture<MyAppFixture>
{
    [Fact]
    public async Task Saves()
    {
        await fx.App.GetByTestId("editor").FillAsync("hello");
        await fx.App.GetByTestId("save").ClickAsync();
        await Expect(fx.App.GetByTestId("status")).ToHaveTextAsync("Saved: hello");
    }
}
```

One app runs per test class. Use `DesktopFixture` for a driver without a launched app.

## NUnit

```csharp
using Pantomima;
using Pantomima.NUnit;

public sealed class SaveTests : AppTest
{
    protected override string AppPath => "/Applications/MyApp.app/Contents/MacOS/MyApp";

    [Test]
    public async Task Saves()
    {
        await App.GetByTestId("editor").FillAsync("hello");
        await App.GetByTestId("save").ClickAsync();
        await Expect(App.GetByTestId("status")).ToHaveTextAsync("Saved: hello");
    }
}
```

`AppTest` starts a fresh app before each test and stops it after; `DesktopTest` only connects.

On macOS, launch the executable inside the bundle (`MyApp.app/Contents/MacOS/MyApp`), and
trust the process that runs the tests (your terminal, IDE or CI agent) for Accessibility in
System Settings > Privacy & Security > Accessibility.

## Finding the driver

The client starts `pantomima-driver` and looks for it in this order: `DriverOptions.DriverPath`,
the `PANTOMIMA_DRIVER` environment variable, `runtimes/<rid>/native/` or the output folder of
your test project, a `target/debug` or `target/release` folder above it (a local
`cargo build -p pantomima-driver`), then `PATH`. Prebuilt drivers inside the NuGet package
are planned along with the npm ones.

The fixtures read `DriverOptions.FromEnvironment()`, so CI can switch without code changes:
`PANTOMIMA_DRIVER`, `PANTOMIMA_BACKEND` (`auto`, `mock`, `windows-uia`, `macos-ax`,
`linux-atspi`) and `PANTOMIMA_FIXTURE` (a mock fixture JSON).

## Developing

```sh
cargo build -p pantomima-driver          # from the repository root
cd clients/dotnet
dotnet test                              # mock-backend tests; e2e tests skip
```

End-to-end tests drive a real app with the same UI on every OS:

```sh
# Windows: the WPF test app
dotnet build ../../fixtures/apps/wpf -c Release
$env:PANTOMIMA_E2E_APP = "$PWD\..\..\fixtures\apps\wpf\bin\Release\net10.0-windows\PantomimaWpfTestApp.exe"
dotnet test tests/Pantomima.E2E.Tests

# macOS: the AppKit test app in C# (dotnet workload install macos)
dotnet build ../../fixtures/apps/macos-dotnet -c Release
export PANTOMIMA_E2E_APP=$(find $PWD/../../fixtures/apps/macos-dotnet/bin/Release -path "*.app/Contents/MacOS/PantomimaMacTestApp" | head -1)
dotnet test tests/Pantomima.E2E.Tests

# Linux: the GTK test app in a headless desktop
PANTOMIMA_E2E_APP=/usr/bin/python3 PANTOMIMA_E2E_ARGS=$PWD/../../fixtures/apps/gtk3_test_app.py \
  ../../scripts/with-linux-desktop.sh dotnet test tests/Pantomima.E2E.Tests
```

The protocol types in `src/Pantomima/Protocol.cs` mirror `crates/pantomima-protocol`;
`ProtocolTests` fails when the two drift apart.
