import assert from 'node:assert/strict';
import { dirname, resolve } from 'node:path';
import { after, before, describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

import { Desktop } from 'pantomima';

import { AssertionError, expect } from '../src/index.js';

const fixture = resolve(dirname(fileURLToPath(import.meta.url)), '../../../../fixtures/notepad.json');

describe('expect', () => {
  let desktop: Desktop;

  before(async () => {
    desktop = await Desktop.connect({ backend: 'mock', fixture });
  });

  after(async () => {
    await desktop.close();
  });

  it('passes on current state', async () => {
    await expect(desktop.getByRole('statusbar')).toHaveText('Ready');
    await expect(desktop.getByRole('button', { name: 'Cancel' })).toBeDisabled();
    await expect(desktop.getByRole('button')).toHaveCount(5);
    await expect(desktop.getByText('Hidden helper')).toBeHidden();
  });

  it('retries until the app catches up', async () => {
    await expect(desktop.getByRole('button', { name: 'Publish' })).toBeEnabled({ timeout: 2000 });
    await expect(desktop.getByRole('dialog')).toBeVisible({ timeout: 2000 });
  });

  it('supports regexes and negation', async () => {
    await desktop.getByTestId('save').click();
    await expect(desktop.getByRole('statusbar')).toHaveText(/saved/i);
    await expect(desktop.getByRole('statusbar')).not.toHaveText('Ready');
  });

  it('fails with what it last saw', async () => {
    await assert.rejects(expect(desktop.getByRole('statusbar')).toHaveText('Nope', { timeout: 100 }), (e: unknown) => {
      assert.ok(e instanceof AssertionError);
      assert.match(e.message, /Last seen/);
      return true;
    });
  });
});
