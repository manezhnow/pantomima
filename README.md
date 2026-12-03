# Pantomima

Playwright-style UI automation for native apps on every platform, built for people and
AI agents alike. Desktop first (Windows, macOS, Linux), then Android, iOS and iPadOS.

> Status: milestone M1 in progress. The engine, protocol, TypeScript client, assertions,
> CLI and MCP server work end to end, and real apps are driven on Windows (UI Automation),
> macOS (Accessibility) and Linux (AT-SPI), each tested in CI. Key presses work on Windows
> and Linux (X11), and on macOS. Elements without an accessibility action
> are clicked with the pointer on all three, and pointer gestures (hover, right and double
> click, the wheel, drag and drop) work on all three. Element and window screenshots work on
> all three (Linux on X11).

```ts
import { pantomima } from 'pantomima';
import { expect } from '@pantomima/test';

const desktop = await pantomima.connect();
const notepad = await desktop.launch('notepad.exe'); // waits for its window

await notepad.getByRole('textbox').fill('hello');
await notepad.getByRole('button', { name: 'Save', exact: true }).click();
await expect(notepad.getByRole('statusbar')).toHaveText(/saved/i);
// Pointer gestures: hover(), dblclick(), scroll({ deltaY: 3 }), dragTo(locator) and
await notepad.getByRole('textbox').click({ button: 'right' }); // opens the context menu
await desktop.close(); // also closes the apps it launched
```

For test suites, `@pantomima/test` is a Playwright Test-style runner on top of `node:test`.
Each test gets a fresh app, its apps are closed when it ends, and a failing test leaves the
accessibility tree (and a screenshot, once the client can take one) in `test-results/`:

```ts
import { expect, test } from '@pantomima/test';

test.use({ app: { path: 'notepad.exe' } });

test('saves', async ({ app }) => {
  await app.getByRole('textbox').fill('hello');
  await app.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(app.getByRole('statusbar')).toHaveText(/saved/i);
});
```

Run it with `node --test`. See [`packages/test`](packages/test/README.md).

From C# (.NET 10, with xUnit and NUnit fixtures; see [clients/dotnet](clients/dotnet/README.md)):

```csharp
await using var desktop = await Desktop.ConnectAsync();
await using var app = await desktop.LaunchAsync(@"C:\MyApp\MyApp.exe");
await app.GetByTestId("editor").FillAsync("hello");
await app.GetByRole(Role.Button, new() { Name = "Save", Exact = true }).ClickAsync();
await Expect(app.GetByTestId("status")).ToHaveTextAsync("Saved: hello");
```

Locators from an app only search that app's windows. To work with an app that is
already running, use `desktop.window({ title: 'Notepad' })` or `desktop.app(pid)`.

For agents, the same engine answers on the command line:

```console
$ pantomima session start          # one driver for the commands that follow
$ pantomima snapshot --scope 'window~="Notepad"'
- window "Untitled - Notepad" [ref=s1e1]:
  - textbox "Text editor" [ref=s1e2]
  - button "Save" [ref=s1e3]
$ pantomima fill s1e2 'hello'      # refs from the last snapshot keep working
$ pantomima click s1e3 --json
{"route":"semantic","effect":"confirmed"}
$ pantomima screenshot 'window~="Notepad"' --window -o notepad.png
$ pantomima session stop
```

To write tests, `pantomima inspect` follows the window you click and shows, for every
element, a selector that finds it and nothing else:

```console
$ pantomima inspect
pantomima inspect: window "Untitled - Notepad". Ctrl+C to stop.

- window "Untitled - Notepad" [pid=4242] [ref=s2e1]  → window="Untitled - Notepad"
  - textbox "Text editor" [ref=s2e2]  → testid=editor
  - button "Save" [ref=s2e3]  → role=button[name="Save"]
```

`pantomima codegen` records what you do in your apps, clicks and text edits, and prints a
test that replays it (`--output recorded.test.ts` writes it to a file):

```console
$ pantomima codegen
Recording. Use your apps, then press Ctrl+C.
  await desktop.locator('window="Untitled - Notepad" >> testid=editor').fill('hello');
  await desktop.locator('window="Untitled - Notepad" >> role=button[name="Save"]').click();
```

Or give an agent the MCP server, which exposes the same engine as tools
(`desktop_snapshot`, `desktop_click`, `desktop_fill`, `desktop_screenshot`, ...):

```console
$ claude mcp add pantomima -- node /path/to/pantomima/packages/mcp/dist/src/main.js
```

## How it fits together

```text
 TypeScript client · @pantomima/test · .NET client · pantomima CLI · MCP server · (Python: later)
                               │  JSON-RPC over stdio
                     pantomima-driver (Rust)
     pantomima-core: selectors, strict mode, auto-waiting, snapshots with refs
          │                  │                  │                 │
   windows-uia          macos-ax          linux-atspi           mock
  (UI Automation)    (Accessibility)       (AT-SPI2)       (JSON fixtures)
```

- **Locators are lazy** and re-resolved on every use.
- **Actions auto-wait** for exactly one visible, enabled match, and fail fast when a
  locator is ambiguous.
- **Every action reports its route and effect**: whether it used an accessibility action
  or input, and whether the change was confirmed by reading the tree back.
- **Errors are structured** with a kind, the matching candidates and a hint, so agents can
  recover without guessing.

See [docs/protocol.md](docs/protocol.md) for the wire protocol and selector syntax.

## Repository layout

| Path | What |
| --- | --- |
| `crates/pantomima-protocol` | Wire types shared by the driver and clients |
| `crates/pantomima-core` | Backend trait, selector parser, engine (waiting, strictness, snapshots) |
| `crates/pantomima-backend-linux` | Linux backend over AT-SPI2 (D-Bus) |
| `crates/pantomima-backend-{windows,macos}` | Windows and macOS backends (stubs, next in M1) |
| `crates/pantomima-backend-mock` | Fixture-driven backend for tests on any machine |
| `crates/pantomima-driver` | The `pantomima-driver` binary |
| `packages/pantomima` | TypeScript client: `Desktop`, `Locator` |
| `packages/test` | `@pantomima/test`: test runner with app fixtures, retrying `expect` and failure artifacts |
| `packages/cli` | `@pantomima/cli`: the `pantomima` command |
| `packages/mcp` | `@pantomima/mcp`: MCP server with desktop tools for agents |
| `clients/dotnet` | .NET client (`Pantomima`, `Pantomima.Xunit`, `Pantomima.NUnit`); see its [README](clients/dotnet/README.md) |
| `fixtures/` | Mock apps and real test apps (GTK, WPF as the main Windows app, WinForms for legacy, AppKit in Swift and C#) used by tests |

## Install

```sh
npm install pantomima
```

Once the first release is out, `pantomima` brings the prebuilt driver for your platform (Linux
and macOS on x64 and arm64, Windows on x64) as an optional dependency, so there is nothing to
build. See
[docs/releasing.md](docs/releasing.md) for how the packages are made.

## Development

Requires Rust 1.82+, Node 20+ and pnpm.

```sh
cargo build                 # builds target/debug/pantomima-driver
cargo test
pnpm install
pnpm build
pnpm test                   # end-to-end tests run the driver with the mock backend
```

Run the Linux backend against a real GTK app in a headless desktop (needs `xvfb`,
`dbus`, `at-spi2-core`, `python3-gi` and `gir1.2-gtk-3.0`):

```sh
PANTOMIMA_LINUX_E2E=1 scripts/with-linux-desktop.sh \
  cargo test -p pantomima-backend-linux --test gtk -- --test-threads=1
```

Try the CLI against the mock app:

```sh
node packages/cli/dist/src/main.js snapshot --backend mock --fixture fixtures/notepad.json
```

## Roadmap

1. **M0 Scaffold** (this): workspace, protocol draft, engine, clients, CI on all three OSes.
2. **M1 Vertical slice**: real Windows, macOS and Linux backends; launch and attach; a
   per-user daemon for CLI sessions; the MCP server.
3. **M2 Breadth**: full role map, menus, lists, trees, tables, scrolling, dialogs,
   screenshots (done), tree diffs after actions.
4. **M3 Tooling**: inspector, codegen, traces and viewer, agent session export to tests.
5. **M4 Ecosystem**: Python client, generated bindings, prebuilt binaries on npm and pip.
6. **M5 Mobile**: Android, then iOS and iPadOS.

## License

[Apache-2.0](LICENSE)
