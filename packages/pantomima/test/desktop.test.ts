// End-to-end: TypeScript client -> pantomima-driver -> mock backend.
// Needs `cargo build` first so target/debug/pantomima-driver exists.

import assert from 'node:assert/strict';
import { mkdtemp, readFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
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

  it('sends pointer gestures, which always report pointer input', async () => {
    const save = desktop.getByTestId('save');
    const pointer = { route: 'foreground_input', effect: 'unverifiable' };
    assert.deepEqual(await save.hover(), pointer);
    assert.deepEqual(await save.click({ button: 'right' }), pointer);
    assert.deepEqual(await save.dblclick(), pointer);
    assert.deepEqual(await save.scroll({ deltaY: 2 }), pointer);
    assert.deepEqual(await save.dragTo(desktop.getByTestId('editor')), pointer);
    await assert.rejects(save.scroll({}), { kind: 'invalid_params' });
    await assert.rejects(save.dragTo(desktop.getByRole('button', { name: 'Cancel' }), { timeout: 100 }), {
      kind: 'not_actionable',
    });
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

  it('inspects the focused window with selectors that find each element', async () => {
    const inspection = await desktop.inspect();
    assert.equal(inspection.window?.name, 'Untitled - Notepad');
    const save = inspection.elements.find((e) => e.info.name === 'Save');
    assert.equal(save?.selector, 'window="Untitled - Notepad" >> testid=save');
    for (const e of inspection.elements) assert.equal(await desktop.locator(e.selector).count(), 1, e.selector);
    assert.match(inspection.text, /- button "Save" \[ref=s\d+e\d+\]  → testid=save/);
    const scoped = await desktop.inspect({ scope: desktop.getByRole('group'), depth: 1 });
    assert.equal(scoped.elements[0]?.selector, 'role=group');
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

  it('scopes locators to one app by process id', async () => {
    const notepad = desktop.app(101);
    assert.equal(await notepad.getByRole('button').count(), 4);
    assert.equal((await notepad.window().info()).name, 'Untitled - Notepad');
    assert.deepEqual((await desktop.app(202).windows()).map((w) => w.role), ['dialog']);
  });

  it('takes element and window screenshots as PNGs of their bounds', async () => {
    const path = join(await mkdtemp(join(tmpdir(), 'pantomima-')), 'save.png');
    const png = await desktop.getByTestId('save').screenshot({ path });
    assert.equal(png.subarray(1, 4).toString(), 'PNG');
    // IHDR: width and height, big-endian, right after the signature and chunk header.
    assert.deepEqual([png.readUInt32BE(16), png.readUInt32BE(20)], [80, 24]);
    assert.deepEqual(await readFile(path), png);

    const shot = await desktop.window({ title: 'Notepad' }).capture({ window: true });
    assert.deepEqual([shot.mimeType, shot.width, shot.height, shot.scale], ['image/png', 640, 480, 1]);
    assert.deepEqual(shot.bounds, { x: 100, y: 80, width: 640, height: 480 });
    assert.equal((await desktop.app(101).screenshot()).readUInt32BE(16), 640);
    await assert.rejects(desktop.getByTestId('save').windowScreenshot(), { kind: 'invalid_params' });
  });

  it('launches and closes apps', async () => {
    const [path, args] =
      process.platform === 'win32' ? ['powershell', ['-NoProfile', '-Command', 'Start-Sleep 30']] : ['sleep', ['30']];
    const app = await desktop.launch(path, { args, waitForWindow: false });
    assert.ok(app.pid > 0);
    await app.close();
    await assert.rejects(app.close(), { kind: 'invalid_params' });
    await assert.rejects(desktop.launch('/no/such/program'), { kind: 'backend' });
  });
});
