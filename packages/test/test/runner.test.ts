import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

import type { App } from 'pantomima';

import { expect, test } from '../src/index.js';

const here = dirname(fileURLToPath(import.meta.url));
const fixture = resolve(here, '../../../../fixtures/notepad.json');
// A windowless process stands in for an app: the mock backend has no apps of its own.
const [sleeper, sleeperArgs] =
  process.platform === 'win32' ? ['powershell', ['-NoProfile', '-Command', 'Start-Sleep 30']] : ['sleep', ['30']];

test.use({ connect: { backend: 'mock', fixture } });

test('gives each test the desktop and retrying expect', async ({ desktop }) => {
  await expect(desktop.getByRole('statusbar')).toHaveText('Ready');
  await expect(desktop.getByRole('button', { name: 'Publish' })).toBeEnabled({ timeout: 2000 });
});

let firstHello: unknown;
test('shares one driver between the tests of a file (1)', ({ desktop }) => {
  firstHello = desktop.hello;
});
test('shares one driver between the tests of a file (2)', ({ desktop }) => {
  assert.equal(desktop.hello, firstHello);
});

test('has no app fixture unless one is configured', (fixtures) => {
  assert.throws(() => fixtures.app, /test\.use\(\{ app/);
});

test.describe('per-test apps', () => {
  test.use({ app: { path: sleeper, args: sleeperArgs, waitForWindow: false } });

  let previous: App[] = [];
  const order: string[] = [];

  test.beforeEach(({ app }) => {
    order.push(`before ${app.pid}`);
  });
  test.afterEach(() => {
    order.push('after');
  });

  test('launches the app fixture and tracks desktop.launch', async ({ app, desktop }) => {
    assert.ok(app.pid > 0);
    const extra = await desktop.launch(sleeper, { args: sleeperArgs, waitForWindow: false });
    previous = [app, extra];
  });

  test('closes the apps of the test before', async ({ app }) => {
    assert.equal(previous.length, 2);
    assert.ok(!previous.some((p) => p.pid === app.pid));
    for (const p of previous) await assert.rejects(p.close(), { kind: 'invalid_params' });
    assert.deepEqual(order.slice(0, 2), [`before ${previous[0]!.pid}`, 'after']);
  });
});

test('saves the tree and a screenshot when a test fails, and enforces timeouts', () => {
  const out = mkdtempSync(join(tmpdir(), 'pantomima-test-'));
  try {
    const r = spawnSync(process.execPath, ['--test', join(here, 'fixtures/failing.js')], {
      env: { ...process.env, PANTOMIMA_TEST_OUTPUT_DIR: out, NODE_TEST_CONTEXT: undefined },
      encoding: 'utf8',
      timeout: 60_000,
    });
    const report = r.stdout + r.stderr;
    assert.notEqual(r.status, 0, report);
    assert.match(report, /# pass 1/, report);
    assert.match(report, /# fail 2/, report);
    assert.match(report, /test timed out after 300ms/, report);
    assert.match(report, /Attachments:/, report);

    const failed = join(out, 'failures-expect-fails');
    assert.match(readFileSync(join(failed, 'snapshot.yaml'), 'utf8'), /statusbar/);
    assert.equal(readFileSync(join(failed, 'screenshot.png'), 'utf8'), 'fake png');
    assert.ok(existsSync(join(out, 'failures-times-out', 'snapshot.yaml')));
    assert.ok(!existsSync(join(out, 'failures-passes')));
  } finally {
    rmSync(out, { recursive: true, force: true });
  }
});
