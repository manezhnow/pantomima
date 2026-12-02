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
});
