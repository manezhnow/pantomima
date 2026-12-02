// The example suite: drives the GTK test app (fixtures/apps/gtk3_test_app.py) over AT-SPI.
// Needs an X11 desktop with the AT-SPI bus; from the repository root:
//   scripts/with-linux-desktop.sh pnpm --filter @pantomima/test test:e2e
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

import { expect, test } from '../src/index.js';

const script = resolve(dirname(fileURLToPath(import.meta.url)), '../../../../fixtures/apps/gtk3_test_app.py');

test.use({
  connect: { backend: 'linux-atspi' },
  app: { path: process.env.PANTOMIMA_PYTHON ?? 'python3', args: [script], timeout: 20_000 },
  timeout: 60_000,
});

test.describe('GTK test app', () => {
  test('starts ready', async ({ app }) => {
    await expect(app.getByRole('text', { name: 'Ready', exact: true })).toBeVisible();
    await expect(app.getByRole('button', { name: 'Save' })).toBeEnabled();
    await expect(app.getByRole('button', { name: 'Cancel' })).toBeDisabled();
  });

  test('enables Publish once the app is ready', async ({ app }) => {
    // The app enables it 800 ms after start; expect waits for it.
    await expect(app.getByRole('button', { name: 'Publish' })).toBeEnabled();
  });

  test('saves what was typed', async ({ app }) => {
    await app.getByRole('textbox', { name: 'Text editor' }).fill('hello');
    await app.getByRole('button', { name: 'Save' }).click();
    await expect(app.getByRole('text', { name: 'Saved' })).toHaveText('Saved: hello');
  });

  test('toggles word wrap', async ({ app }) => {
    const wrap = app.getByRole('checkbox', { name: 'Word wrap' });
    await expect(wrap).not.toBeChecked();
    await wrap.click();
    await expect(wrap).toBeChecked();
  });

  test('starts each test with a fresh app', async ({ app }) => {
    // The test before typed and saved; this app has never seen that.
    await expect(app.getByRole('text', { name: 'Saved' })).toHaveCount(0);
    await expect(app.getByRole('textbox', { name: 'Text editor' })).toHaveValue('');
  });
});
