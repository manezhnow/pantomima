// Run by runner.test.ts in a child `node --test`: one test passes, two fail.
import { writeFile } from 'node:fs/promises';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

import { expect, setScreenshotter, test } from '../../src/index.js';

const fixture = resolve(dirname(fileURLToPath(import.meta.url)), '../../../../../fixtures/notepad.json');

setScreenshotter(async ({ path }) => {
  await writeFile(path, 'fake png');
  return true;
});

test.use({ connect: { backend: 'mock', fixture } });

test.describe('failures', () => {
  test('passes', async ({ desktop }) => {
    await expect(desktop.getByRole('statusbar')).toHaveText('Ready');
  });

  test('expect fails', async ({ desktop }) => {
    await expect(desktop.getByRole('statusbar')).toHaveText('Nope', { timeout: 100 });
  });

  test.describe('', () => {
    test.use({ timeout: 300 });
    test('times out', async ({ testInfo }) => {
      await new Promise((r) => testInfo.signal.addEventListener('abort', r));
    });
  });
});
