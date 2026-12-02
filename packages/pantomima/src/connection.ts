import { spawn, type ChildProcessWithoutNullStreams } from 'node:child_process';
import { existsSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join, resolve } from 'node:path';
import { createInterface } from 'node:readline';
import { fileURLToPath } from 'node:url';

import type { ElementInfo, ErrorData, ErrorKind } from './protocol.js';

/** An error from the driver, with the data an agent or a person needs to recover. */
export class PantomimaError extends Error {
  readonly kind: ErrorKind | 'driver';
  readonly candidates: ElementInfo[];
  readonly hint?: string;

  constructor(message: string, data?: ErrorData) {
    super(data?.hint ? `${message}\nHint: ${data.hint}` : message);
    this.name = 'PantomimaError';
    this.kind = data?.kind ?? 'driver';
    this.candidates = data?.candidates ?? [];
    this.hint = data?.hint;
  }
}

export interface DriverOptions {
  /** `auto` (default) picks the platform backend. `mock` needs `fixture`. */
  backend?: 'auto' | 'mock' | 'windows-uia' | 'macos-ax' | 'linux-atspi';
  /** Path to a mock fixture (JSON), for `backend: 'mock'`. */
  fixture?: string;
  /**
   * Path to the `pantomima-driver` binary. Defaults to `PANTOMIMA_DRIVER`, then the prebuilt
   * `@pantomima/driver-<os>-<arch>` package, then a local build, then `pantomima-driver` on `PATH`.
   */
  driverPath?: string;
}

interface Pending {
  resolve: (v: unknown) => void;
  reject: (e: Error) => void;
}

/** One driver process, spoken to with JSON-RPC 2.0 over stdio. */
export class Connection {
  private nextId = 1;
  private readonly pending = new Map<number, Pending>();
  private stderr = '';
  private closed: Error | undefined;

  private constructor(private readonly child: ChildProcessWithoutNullStreams) {
    createInterface({ input: child.stdout }).on('line', (line) => this.onLine(line));
    child.stderr.on('data', (chunk: Buffer) => {
      this.stderr += chunk.toString();
    });
    child.on('exit', (code) => {
      const detail = this.stderr.trim() || `exit code ${code}`;
      this.failAll(new PantomimaError(`pantomima-driver exited: ${detail}`));
    });
    // A driver that exits early closes its stdin; the exit handler reports why.
    child.stdin.on('error', () => {});
    child.on('error', (err) => this.failAll(new PantomimaError(`cannot start pantomima-driver: ${err.message}`)));
  }

  static start(options: DriverOptions = {}): Connection {
    const args = ['--backend', options.backend ?? 'auto'];
    if (options.fixture) args.push('--fixture', options.fixture);
    const child = spawn(resolveDriverPath(options.driverPath), args, { stdio: ['pipe', 'pipe', 'pipe'] });
    return new Connection(child);
  }

  send<T>(method: string, params?: unknown): Promise<T> {
    if (this.closed) return Promise.reject(this.closed);
    const id = this.nextId++;
    const message = JSON.stringify({ jsonrpc: '2.0', id, method, params: params ?? null });
    return new Promise<T>((resolve, reject) => {
      this.pending.set(id, { resolve: resolve as (v: unknown) => void, reject });
      this.child.stdin.write(message + '\n');
    });
  }

  async close(): Promise<void> {
    if (this.closed) return;
    const exited = new Promise<void>((r) => this.child.once('exit', () => r()));
    try {
      await this.send('shutdown');
    } catch {
      // Already gone.
    }
    this.child.stdin.end();
    await exited;
  }

  private onLine(line: string): void {
    let msg: { id?: number; result?: unknown; error?: { message: string; data?: ErrorData } };
    try {
      msg = JSON.parse(line);
    } catch {
      return;
    }
    if (typeof msg.id !== 'number') return;
    const p = this.pending.get(msg.id);
    if (!p) return;
    this.pending.delete(msg.id);
    if (msg.error) p.reject(new PantomimaError(msg.error.message, msg.error.data));
    else p.resolve(msg.result);
  }

  private failAll(err: Error): void {
    this.closed = err;
    for (const p of this.pending.values()) p.reject(err);
    this.pending.clear();
  }
}

function resolveDriverPath(explicit?: string): string {
  if (explicit) return explicit;
  if (process.env.PANTOMIMA_DRIVER) return process.env.PANTOMIMA_DRIVER;
  // The prebuilt driver npm installed with this package. A dev checkout has none.
  const installed = findInstalledDriver(import.meta.url);
  if (installed) return installed;
  const exe = driverExecutable(process.platform);
  // Development layout: packages/pantomima/dist/src -> repo root target/.
  const here = dirname(fileURLToPath(import.meta.url));
  for (const profile of ['debug', 'release']) {
    const candidate = resolve(here, '..', '..', '..', '..', 'target', profile, exe);
    if (existsSync(candidate)) return candidate;
  }
  return exe;
}

function driverExecutable(platform: NodeJS.Platform): string {
  return platform === 'win32' ? 'pantomima-driver.exe' : 'pantomima-driver';
}

/** The npm package that carries the prebuilt driver for a platform, e.g. `@pantomima/driver-linux-x64`. */
export function driverPackageName(platform: NodeJS.Platform = process.platform, arch: string = process.arch): string {
  return `@pantomima/driver-${platform}-${arch}`;
}

/**
 * The driver binary from the `@pantomima/driver-<os>-<arch>` package that npm installed next to
 * `pantomima` (an optional dependency), resolved the way Node resolves imports from `from`.
 * `undefined` when there is no such package for this platform or its binary is missing.
 */
export function findInstalledDriver(
  from: string | URL,
  platform: NodeJS.Platform = process.platform,
  arch: string = process.arch,
): string | undefined {
  let manifest: string;
  try {
    manifest = createRequire(from).resolve(`${driverPackageName(platform, arch)}/package.json`);
  } catch {
    return undefined;
  }
  const binary = join(dirname(manifest), 'bin', driverExecutable(platform));
  return existsSync(binary) ? binary : undefined;
}
