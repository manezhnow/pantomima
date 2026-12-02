// A session keeps one driver alive between short-lived clients, such as one
// `pantomima` CLI call each. Clients connect to a per-user socket; the session
// forwards their JSON-RPC requests to its driver and the replies back, so
// snapshot refs and launched apps survive from one call to the next.

import { spawn } from 'node:child_process';
import { mkdirSync, rmSync } from 'node:fs';
import { createConnection, createServer, type Socket } from 'node:net';
import { tmpdir, userInfo } from 'node:os';
import { join } from 'node:path';
import { createInterface } from 'node:readline';

import { resolveDriverPath, type DriverOptions } from './connection.js';

export interface SessionOptions extends DriverOptions {
  /** Sessions are named so several can run side by side (default `default`). */
  name?: string;
  /** Stop after this long without any client connected (default 30 minutes). */
  idleTimeoutMs?: number;
}

export interface SessionInfo {
  name: string;
  /** Process id of the session itself. */
  pid: number;
  backend: string;
  clients: number;
  startedAt: string;
}

const NAME = /^[A-Za-z0-9_.-]{1,64}$/;

function checkName(name: string): string {
  if (!NAME.test(name)) throw new Error(`invalid session name \`${name}\`: use letters, digits, '.', '_' or '-'`);
  return name;
}

/**
 * Where a session listens: a named pipe on Windows, otherwise a Unix socket in a
 * directory only this user can open.
 */
export function sessionSocketPath(name = 'default'): string {
  checkName(name);
  const user = userInfo().username.replace(/[^A-Za-z0-9_.-]/g, '_');
  if (process.platform === 'win32') return `\\\\.\\pipe\\pantomima-${user}-${name}`;
  const base = process.env.XDG_RUNTIME_DIR || tmpdir();
  return join(base, `pantomima-${user}`, `${name}.sock`);
}

/** True if a session with this name answers on its socket. */
export function isSessionRunning(name = 'default'): Promise<boolean> {
  return new Promise((resolve) => {
    const s = createConnection(sessionSocketPath(name));
    s.once('connect', () => {
      s.end();
      resolve(true);
    });
    s.once('error', () => resolve(false));
  });
}

/**
 * Run a session in this process until it is stopped (`session.stop`), its driver
 * exits, or it has been idle for `idleTimeoutMs`. Resolves when it has stopped.
 */
export async function serveSession(options: SessionOptions = {}): Promise<void> {
  const name = checkName(options.name ?? 'default');
  const path = sessionSocketPath(name);
  if (await isSessionRunning(name)) throw new Error(`session \`${name}\` is already running`);
  if (process.platform !== 'win32') {
    mkdirSync(join(path, '..'), { recursive: true, mode: 0o700 });
    rmSync(path, { force: true }); // left behind by a session that crashed
  }

  const args = ['--backend', options.backend ?? 'auto'];
  if (options.fixture) args.push('--fixture', options.fixture);
  const driver = spawn(resolveDriverPath(options.driverPath), args, { stdio: ['pipe', 'pipe', 'inherit'] });
  driver.stdin.on('error', () => {});

  const clients = new Set<Socket>();
  // Driver-side id -> the client and the id that client used (no client: our own request).
  const routes = new Map<number, { socket?: Socket; id: unknown }>();
  let nextId = 1;
  let lastActivity = Date.now();
  let backend: string = options.backend ?? 'auto';
  const startedAt = new Date().toISOString();

  const reply = (socket: Socket, id: unknown, result: unknown) =>
    socket.write(JSON.stringify({ jsonrpc: '2.0', id, result }) + '\n');

  const server = createServer((socket) => {
    clients.add(socket);
    lastActivity = Date.now();
    socket.on('error', () => {});
    socket.on('close', () => {
      clients.delete(socket);
      lastActivity = Date.now();
    });
    createInterface({ input: socket }).on('line', (line) => {
      lastActivity = Date.now();
      let msg: { id?: unknown; method?: string; params?: unknown };
      try {
        msg = JSON.parse(line);
      } catch {
        socket.write(JSON.stringify({ jsonrpc: '2.0', id: null, error: { code: -32700, message: 'parse error' } }) + '\n');
        return;
      }
      switch (msg.method) {
        case 'shutdown': // a client is done; the session and its apps stay
          reply(socket, msg.id, null);
          socket.end();
          return;
        case 'session.info':
          reply(socket, msg.id, { name, pid: process.pid, backend, clients: clients.size, startedAt } satisfies SessionInfo);
          return;
        case 'session.stop':
          reply(socket, msg.id, null);
          void stop();
          return;
      }
      if (msg.id === undefined || msg.id === null) {
        driver.stdin.write(line + '\n'); // a notification: nothing comes back
        return;
      }
      const id = nextId++;
      routes.set(id, { socket, id: msg.id });
      driver.stdin.write(JSON.stringify({ ...msg, id }) + '\n');
    });
  });

  createInterface({ input: driver.stdout }).on('line', (line) => {
    let msg: { id?: unknown; result?: { backend?: string } };
    try {
      msg = JSON.parse(line);
    } catch {
      return;
    }
    if (typeof msg.id !== 'number') return;
    const route = routes.get(msg.id);
    if (!route) return;
    routes.delete(msg.id);
    if (msg.result && typeof msg.result.backend === 'string') backend = msg.result.backend; // from hello
    if (route.socket && !route.socket.destroyed) route.socket.write(JSON.stringify({ ...msg, id: route.id }) + '\n');
  });

  let stopping: Promise<void> | undefined;
  const driverExited = new Promise<void>((r) => driver.once('exit', () => r()));
  const stop = () =>
    (stopping ??= (async () => {
      clearInterval(idleTimer);
      server.close();
      for (const c of clients) c.end();
      // The driver closes the apps it launched on shutdown.
      driver.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: 0, method: 'shutdown' }) + '\n');
      driver.stdin.end();
      await driverExited;
      if (process.platform !== 'win32') rmSync(path, { force: true });
    })());

  const idleTimeoutMs = options.idleTimeoutMs ?? 30 * 60 * 1000;
  const idleTimer = setInterval(
    () => {
      if (clients.size === 0 && Date.now() - lastActivity > idleTimeoutMs) void stop();
    },
    Math.min(idleTimeoutMs, 60_000),
  );
  idleTimer.unref();
  driver.once('exit', () => void stop());

  await new Promise<void>((resolve, reject) => {
    server.once('error', reject);
    server.listen(path, () => resolve());
  });
  // Ask the driver who it is, so session.info can name the real backend.
  routes.set(nextId, { id: null });
  driver.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: nextId++, method: 'hello' }) + '\n');
  await driverExited.then(() => stopping);
}
