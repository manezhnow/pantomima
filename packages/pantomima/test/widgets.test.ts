// End-to-end: lists, comboboxes, tabs and sliders through the mock backend.
// Needs `cargo build` first so target/debug/pantomima-driver exists.

import assert from 'node:assert/strict';
import { dirname, resolve } from 'node:path';
import { after, before, describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

import { Desktop, PantomimaError } from '../src/index.js';

const fixture = resolve(dirname(fileURLToPath(import.meta.url)), '../../../../fixtures/widgets.json');

describe('Widgets over the mock backend', () => {
  let desktop: Desktop;

  before(async () => {
    desktop = await Desktop.connect({ backend: 'mock', fixture });
  });

  after(async () => {
    await desktop.close();
  });

  it('selects list items and tabs', async () => {
    const banana = desktop.getByRole('listitem', { name: 'Banana', exact: true });
    assert.equal(await banana.isSelected(), false);
    assert.equal((await banana.select()).effect, 'confirmed');
    assert.equal(await banana.isSelected(), true);

    await desktop.getByRole('tablist').selectOption('Advanced');
    assert.equal(await desktop.getByRole('tab', { name: 'Advanced' }).isSelected(), true);
    assert.equal(await desktop.getByRole('tab', { name: 'General' }).isSelected(), false);
  });

  it('picks combobox options and opens the combobox', async () => {
    const size = desktop.getByRole('combobox', { name: 'Size' });
    await size.selectOption('Large');
    assert.equal(await size.inputValue(), 'Large');
    await assert.rejects(size.selectOption('Huge'), (e: unknown) => {
      assert.ok(e instanceof PantomimaError);
      assert.match(e.message, /Medium/);
      return true;
    });

    assert.equal(await size.isExpanded(), false);
    await size.expand();
    assert.equal(await size.isExpanded(), true);
    await size.collapse();
    assert.equal(await size.isExpanded(), false);
  });

  it('sets a slider with fill', async () => {
    const volume = desktop.getByRole('slider', { name: 'Volume' });
    await volume.fill('75');
    assert.equal(await volume.inputValue(), '75');
  });
});
