# @pantomima/test

A Playwright Test-style runner for Pantomima, built on `node:test`. Test files are plain
`node --test` files; nothing else to install.

```ts
import { expect, test } from '@pantomima/test';

test.use({ app: { path: 'python3', args: ['fixtures/apps/gtk3_test_app.py'] } });

test.describe('editor', () => {
  test('saves what was typed', async ({ app }) => {
    await app.getByRole('textbox', { name: 'Text editor' }).fill('hello');
    await app.getByRole('button', { name: 'Save' }).click();
    await expect(app.getByRole('text', { name: 'Saved' })).toHaveText('Saved: hello');
  });
});
```

## Fixtures

| Fixture | What it is |
| --- | --- |
| `desktop` | The `Desktop`, one driver shared by the tests of a file. Apps launched through `desktop.launch` during a test are closed when it ends (unless `detach: true`). |
| `app` | The app from `test.use({ app })`, launched fresh for every test and closed after it. |
| `testInfo` | `title`, `titlePath`, `outputDir`, `attachments`, `attach(name, { body } \| { path })`, and a `signal` aborted on timeout. |

`test.beforeEach` and `test.afterEach` get the same fixtures. `afterEach` runs even when the
test failed.

## Options

`test.use(options)` applies to the current `test.describe` block (or the file) and the blocks
inside it.

| Option | Default |
| --- | --- |
| `connect` | `{ backend: PANTOMIMA_BACKEND, fixture: PANTOMIMA_FIXTURE }`, else the platform backend |
| `app` | none: `{ path, args?, env?, cwd?, timeout? }` launches an app per test |
| `timeout` | `30000` ms per test, hooks included |
| `outputDir` | `PANTOMIMA_TEST_OUTPUT_DIR`, else `test-results` |
| `snapshot` | `only-on-failure`: saves the app's accessibility tree as `snapshot.yaml` |
| `screenshot` | `only-on-failure`: saves `screenshot.png` |

Failure artifacts go to `<outputDir>/<describe-and-test-title>/` and are listed in the error
message and as test diagnostics.

## Screenshots

Failure screenshots call `screenshot({ path })` on the app or desktop when the client has one.
Until then, or to use another tool, plug one in:

```ts
import { setScreenshotter } from '@pantomima/test';

setScreenshotter(async ({ path }) => {
  execFileSync('import', ['-window', 'root', path]); // ImageMagick on X11
  return true;
});
```

## Assertions

`expect(locator)` retries until the assertion passes or its timeout (default 5000 ms) ends:
`toBeVisible`, `toBeHidden`, `toBeEnabled`, `toBeDisabled`, `toBeChecked`, `toHaveText`,
`toHaveValue`, `toHaveCount`, each also under `.not`.

## Example suite

`e2e/gtk.test.ts` drives the GTK test app over AT-SPI. CI runs it in `test-runner.yml`; locally:

```console
$ cargo build -p pantomima-driver && pnpm build
$ PANTOMIMA_PYTHON=python3 scripts/with-linux-desktop.sh pnpm --filter @pantomima/test test:e2e
```
