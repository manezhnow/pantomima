// Sessions: one driver shared by short-lived clients, over the mock backend.
// Needs `cargo build` first so target/debug/pantomima-driver exists.

import assert from 'node:assert/strict';
import { dirname, resolve } from 'node:path';
import { describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

import { Connection } from '../src/connection.js';
import { Desktop, PantomimaError, isSessionRunning, serveSession, sessionSocketPath, type SessionInfo } from '../src/index.js';

const fixture = resolve(dirname(fileURLToPath(import.meta.url)), '../../../../fixtures/notepad.json');

describe('sessions', () => {
  it('keep refs and launched apps between clients, until stopped', async () => {
    const name = `test-${process.pid}`;
    const served = serveSession({ name, backend: 'mock', fixture });
    while (!(await isSessionRunning(name))) await new Promise((r) => setTimeout(r, 20));

    // First client: take a snapshot and start an app, then go away.
    const first = await Desktop.connect({ session: name });
    assert.equal(first.hello.backend, 'mock');
    const snap = await first.snapshot({ scope: first.getByRole('group'), depth: 1 });
    const ref = snap.text.match(/checkbox "Word wrap" \[ref=(\w+)\]/)?.[1];
    assert.ok(ref, snap.text);
    const [path, args] =
      process.platform === 'win32' ? ['powershell', ['-NoProfile', '-Command', 'Start-Sleep 30']] : ['sleep', ['30']];
    const app = await first.launch(path, { args, waitForWindow: false });
    await first.close();

    // Second client: the ref and the app are still the session's.
    const second = await Desktop.connect({ session: name });
    await second.getByRef(ref).click();
    assert.equal(await second.getByRole('checkbox').isChecked(), true);
    await second.app(app.pid).close();

    const conn = await Connection.connectSocket(sessionSocketPath(name));
    const info = await conn.send<SessionInfo>('session.info');
    assert.equal(info.name, name);
    assert.equal(info.backend, 'mock');
    assert.equal(info.clients, 2);
    await second.close();

    await conn.send('session.stop');
    await served;
    assert.equal(await isSessionRunning(name), false);
  });

  it('explains how to start a session that is not running', async () => {
    await assert.rejects(Desktop.connect({ session: 'no-such-session' }), (e: unknown) => {
      assert.ok(e instanceof PantomimaError);
      assert.match(e.message, /pantomima session start/);
      return true;
    });
  });

  it('rejects unsafe session names', () => {
    assert.throws(() => sessionSocketPath('../etc'), /invalid session name/);
  });
});
