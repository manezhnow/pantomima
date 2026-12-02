import assert from 'node:assert/strict';
import { dirname, resolve } from 'node:path';
import { describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

import { run } from '../src/cli.js';

const fixture = resolve(dirname(fileURLToPath(import.meta.url)), '../../../../fixtures/notepad.json');
const mock = ['--backend', 'mock', '--fixture', fixture];

async function capture(args: string[]): Promise<{ code: number; text: string }> {
  const lines: string[] = [];
  const code = await run([...args, ...mock], (s) => lines.push(s));
  return { code, text: lines.join('\n') };
}

describe('pantomima CLI', () => {
  it('doctor reports the backend', async () => {
    const { code, text } = await capture(['doctor']);
    assert.equal(code, 0);
    assert.match(text, /backend mock/);
  });

  it('snapshot prints refs', async () => {
    const { text } = await capture(['snapshot', '--scope', 'role=group', '--depth', '1']);
    assert.match(text, /^- group "Actions" \[ref=s1e1\]:/);
    assert.match(text, /button "Save" \[ref=s1e2\]/);
  });

  it('inspect prints the focused window once, with a selector per element', async () => {
    const { code, text } = await capture(['inspect', '--once', '--depth', '2']);
    assert.equal(code, 0);
    assert.match(text, /^- window "Untitled - Notepad" \[pid=101\] \[ref=s1e1\]  → window="Untitled - Notepad"$/m);
    assert.match(text, /^    - button "Save" \[ref=s1e7\]  → testid=save$/m);
    const json = JSON.parse((await capture(['inspect', '--json', '--scope', 'testid=save'])).text);
    assert.deepEqual(json.elements.map((e: { selector: string }) => e.selector), ['testid=save']);
  });

  it('click returns route and effect as JSON', async () => {
    const { text } = await capture(['click', 'testid=save', '--json']);
    assert.deepEqual(JSON.parse(text), { route: 'semantic', effect: 'confirmed' });
  });

  it('count works on selectors', async () => {
    const { text } = await capture(['count', 'role=button']);
    assert.equal(text, '5');
  });

  it('windows shows process ids, and app= scopes to one', async () => {
    const { text } = await capture(['windows']);
    assert.equal(text, 'window "Untitled - Notepad" (pid 101)\ndialog "Tip of the day" (pid 202)');
    assert.equal((await capture(['count', 'app=202 >> role=button'])).text, '1');
  });

  it('codegen records what other commands do in the session', async () => {
    const session = ['--session', `cli-codegen-${process.pid}`];
    await capture(['session', 'start', ...session]);
    try {
      const recording = capture(['codegen', '--duration', '1500', '--interval', '50', '--json', ...session]);
      await new Promise((r) => setTimeout(r, 400));
      assert.equal((await capture(['fill', 'testid=editor', 'hi', ...session])).code, 0);
      assert.equal((await capture(['click', 'testid=save', ...session])).code, 0);
      const { code } = JSON.parse((await recording).text);
      assert.match(code, /await desktop\.locator\('window="Untitled - Notepad" >> testid=editor'\)\.fill\('hi'\);\n/);
      assert.match(code, /await desktop\.locator\('window="Untitled - Notepad" >> testid=save'\)\.click\(\);\n/);
    } finally {
      await capture(['session', 'stop', ...session]);
    }
  });

  it('keeps refs between commands in a session', async () => {
    const session = ['--session', `cli-test-${process.pid}`];
    const started = await capture(['session', 'start', ...session]);
    assert.match(started.text, /started \(backend mock, pid \d+\)/);
    try {
      const snap = await capture(['snapshot', '--scope', 'role=group', '--depth', '1', ...session]);
      const ref = snap.text.match(/checkbox "Word wrap" \[ref=(\w+)\]/)?.[1];
      assert.ok(ref, snap.text);
      // A new command, a new client: the ref still resolves in the session.
      assert.equal((await capture(['click', ref, ...session])).code, 0);
      const status = JSON.parse((await capture(['session', 'status', '--json', ...session])).text);
      assert.equal(status.running, true);
    } finally {
      assert.match((await capture(['session', 'stop', ...session])).text, /stopped/);
    }
    assert.equal((await capture(['session', 'status', ...session])).code, 1);
  });
});
