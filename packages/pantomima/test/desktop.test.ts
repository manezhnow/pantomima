// End-to-end: TypeScript client -> pantomima-driver -> mock backend.
// Needs `cargo build` first so target/debug/pantomima-driver exists.

import assert from 'node:assert/strict';
import { dirname, resolve } from 'node:path';
import { after, before, describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

import { Desktop, PantomimaError } from '../src/index.js';

const fixture = resolve(dirname(fileURLToPath(import.meta.url)), '../../../../fixtures/notepad.json');

describe('Desktop over the mock backend', () => {
  let desktop: Desktop;

  before(async () => {
    desktop = await Desktop.connect({ backend: 'mock', fixture });
  });

  after(async () => {
    await desktop.close();
  });

  it('says hello', () => {
    assert.equal(desktop.hello.backend, 'mock');
    assert.equal(desktop.hello.protocolVersion, 1);
  });

  it('lists windows', async () => {
    const names = (await desktop.windows()).map((w) => w.name);
    assert.deepEqual(names, ['Untitled - Notepad', 'Tip of the day']);
  });

  it('fills, clicks and reads back through locators', async () => {
    const win = desktop.window({ title: 'Notepad' });
    await win.getByRole('textbox').fill('hello');
    assert.equal(await win.getByTestId('editor').inputValue(), 'hello');

    const result = await win.getByRole('button', { name: 'Save', exact: true }).click();
    assert.deepEqual(result, { route: 'semantic', effect: 'confirmed' });
    assert.equal(await win.getByRole('statusbar').name(), 'Saved');
  });

  it('fails fast on ambiguous locators, with candidates', async () => {
    await assert.rejects(desktop.getByRole('button', { name: 'save' }).click(), (e: unknown) => {
      assert.ok(e instanceof PantomimaError);
      assert.equal(e.kind, 'strict_mode_violation');
      assert.equal(e.candidates.length, 2);
      return true;
    });
  });

  it('reports disabled elements as not actionable', async () => {
    await assert.rejects(desktop.getByRole('button', { name: 'Cancel' }).click({ timeout: 100 }), {
      kind: 'not_actionable',
    });
  });

  it('acts on refs from the latest snapshot', async () => {
    const snap = await desktop.snapshot({ scope: desktop.getByRole('group'), depth: 1 });
    const line = snap.text.split('\n').find((l) => l.includes('checkbox "Word wrap"'));
    const ref = line?.match(/\[ref=(\w+)\]/)?.[1];
    assert.ok(ref, snap.text);
    await desktop.getByRef(ref).click();
    assert.equal(await desktop.getByRole('checkbox').isChecked(), true);
  });

  it('waits for elements that appear later', async () => {
    await desktop.getByRole('dialog', { name: 'Tip of the day' }).waitFor({ timeout: 2000 });
  });
});
