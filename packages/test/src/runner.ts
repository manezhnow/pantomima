import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import * as node from 'node:test';

import { Desktop, PantomimaError, type App, type ConnectOptions, type LaunchOptions } from 'pantomima';

/** An app for the `app` fixture: launched before each test and closed after it. */
export interface AppOptions extends LaunchOptions {
  path: string;
}

export interface TestOptions {
  /** How to reach the desktop. Default: `PANTOMIMA_BACKEND` and `PANTOMIMA_FIXTURE`, else `auto`. */
  connect?: ConnectOptions;
  /** Launch this app for each test, as the `app` fixture. */
  app?: AppOptions;
  /** Milliseconds per test, hooks included. Default 30000. */
  timeout?: number;
  /** Where failure artifacts go. Default `PANTOMIMA_TEST_OUTPUT_DIR`, else `test-results`. */
  outputDir?: string;
  /** Save a screenshot when a test fails. Default `only-on-failure`. */
  screenshot?: 'off' | 'only-on-failure';
  /** Save the accessibility tree (a YAML snapshot) when a test fails. Default `only-on-failure`. */
  snapshot?: 'off' | 'only-on-failure';
}

export interface Attachment {
  name: string;
  path: string;
}

export interface TestInfo {
  readonly title: string;
  /** The describe titles and the test title, outermost first. */
  readonly titlePath: string[];
  /** This test's own folder for artifacts. Created on first use. */
  readonly outputDir: string;
  readonly attachments: Attachment[];
  /** Aborted when the test times out. */
  readonly signal: AbortSignal;
  /** Save `body` (or record an existing file at `path`) and list it in the test's report. */
  attach(name: string, content: { body: string | Uint8Array; path?: never } | { path: string; body?: never }): Promise<void>;
}

export interface Fixtures {
  /**
   * The desktop, shared by the tests of a file. Apps launched through it during
   * a test are closed when the test ends (unless launched with `detach: true`).
   */
  desktop: Desktop;
  /** The app from `test.use({ app })`, fresh for each test. */
  app: App;
  testInfo: TestInfo;
}

export type TestBody = (fixtures: Fixtures) => Promise<void> | void;

/** Takes the failure screenshot. Returns false when there was nothing to take it with. */
export type Screenshotter = (target: { desktop: Desktop; app?: App; path: string }) => Promise<boolean>;

const DEFAULT_TIMEOUT = 30_000;

interface Scope {
  parent?: Scope;
  title?: string;
  options: TestOptions;
  beforeEach: TestBody[];
  afterEach: TestBody[];
}

const root: Scope = { options: {}, beforeEach: [], afterEach: [] };
let current: Scope = root;

function chain(scope: Scope): Scope[] {
  const scopes: Scope[] = [];
  for (let s: Scope | undefined = scope; s; s = s.parent) scopes.unshift(s);
  return scopes;
}

function resolveOptions(scope: Scope): TestOptions {
  return Object.assign({}, ...chain(scope).map((s) => s.options)) as TestOptions;
}

function defaultConnect(): ConnectOptions {
  const backend = process.env.PANTOMIMA_BACKEND as ConnectOptions['backend'] | undefined;
  const fixture = process.env.PANTOMIMA_FIXTURE;
  return { ...(backend ? { backend } : {}), ...(fixture ? { fixture } : {}) };
}

// One desktop (one driver) per connect options, for the whole file.
const desktops = new Map<string, Promise<Desktop>>();

function sharedDesktop(options: ConnectOptions): Promise<Desktop> {
  const key = JSON.stringify(options);
  let desktop = desktops.get(key);
  if (!desktop) {
    desktop = Desktop.connect(options);
    desktops.set(key, desktop);
    desktop.catch(() => desktops.delete(key));
  }
  return desktop;
}

node.after(async () => {
  const all = [...desktops.values()];
  desktops.clear();
  await Promise.all(all.map((d) => d.then((x) => x.close()).catch(() => {})));
});

/**
 * The shared desktop as one test sees it: `launch` remembers apps for cleanup,
 * and `close` drops the shared driver so the next test starts a new one.
 */
function trackedDesktop(desktop: Desktop, key: string, launched: App[]): Desktop {
  return new Proxy(desktop, {
    get(target, prop) {
      if (prop === 'launch') {
        return async (path: string, options?: LaunchOptions) => {
          const app = await target.launch(path, options);
          if (!options?.detach) launched.push(app);
          return app;
        };
      }
      if (prop === 'close') {
        return async () => {
          desktops.delete(key);
          await target.close();
        };
      }
      const value: unknown = Reflect.get(target, prop, target);
      return typeof value === 'function' ? value.bind(target) : value;
    },
  });
}

async function closeApps(apps: App[]): Promise<void> {
  for (const app of apps.reverse()) {
    try {
      await app.close();
    } catch (e) {
      // Closed by the test itself, or the driver is gone: nothing left to clean up.
      if (!(e instanceof PantomimaError)) throw e;
    }
  }
}

let screenshotter: Screenshotter = async ({ desktop, app, path }) => {
  // Uses a `screenshot()` on the app or desktop once the client has one.
  for (const target of [app, desktop]) {
    const shoot = (target as { screenshot?: (o: { path: string }) => Promise<unknown> } | undefined)?.screenshot;
    if (typeof shoot !== 'function') continue;
    const result = await shoot.call(target, { path });
    if (result instanceof Uint8Array) await writeFile(path, result);
    return true;
  }
  return false;
};

/** Replace how failure screenshots are taken, for example with a platform tool. */
export function setScreenshotter(fn: Screenshotter): void {
  screenshotter = fn;
}

function slug(parts: string[]): string {
  return (
    parts
      .join('-')
      .toLowerCase()
      .replace(/[^a-z0-9]+/g, '-')
      .replace(/^-+|-+$/g, '')
      .slice(0, 120) || 'test'
  );
}

class Info implements TestInfo {
  readonly attachments: Attachment[] = [];
  readonly outputDir: string;
  private readonly controller = new AbortController();

  constructor(
    readonly titlePath: string[],
    outputRoot: string,
  ) {
    this.outputDir = resolve(outputRoot, slug(titlePath));
  }

  get title(): string {
    return this.titlePath[this.titlePath.length - 1] ?? '';
  }

  get signal(): AbortSignal {
    return this.controller.signal;
  }

  abort(reason: Error): void {
    this.controller.abort(reason);
  }

  async attach(name: string, content: { body?: string | Uint8Array; path?: string }): Promise<void> {
    let path = content.path;
    if (path === undefined) {
      await mkdir(this.outputDir, { recursive: true });
      path = join(this.outputDir, name);
      await writeFile(path, content.body ?? '');
    }
    this.attachments.push({ name, path });
  }
}

export class TestTimeoutError extends Error {
  constructor(timeout: number) {
    super(`test timed out after ${timeout}ms`);
    this.name = 'TestTimeoutError';
  }
}

function withTimeout<T>(work: Promise<T>, timeout: number, info: Info): Promise<T> {
  let timer: NodeJS.Timeout | undefined;
  const expired = new Promise<never>((_, reject) => {
    timer = setTimeout(() => {
      const error = new TestTimeoutError(timeout);
      info.abort(error);
      reject(error);
    }, timeout);
  });
  return Promise.race([work, expired]).finally(() => clearTimeout(timer));
}

async function collectFailureArtifacts(options: TestOptions, info: Info, desktop: Desktop, app: App | undefined) {
  if (options.snapshot !== 'off') {
    try {
      const scope = app && (await app.windows()).length === 1 ? app.window() : undefined;
      const snapshot = await desktop.snapshot({ scope });
      await info.attach('snapshot.yaml', { body: snapshot.text });
    } catch {
      // The driver may be the thing that failed; the test error says why.
    }
  }
  if (options.screenshot !== 'off') {
    try {
      await mkdir(info.outputDir, { recursive: true });
      const path = join(info.outputDir, 'screenshot.png');
      if (await screenshotter({ desktop, app, path })) info.attachments.push({ name: 'screenshot.png', path });
    } catch {
      // A missing screenshot should not hide the real failure.
    }
  }
}

async function run(scope: Scope, title: string, body: TestBody, t: node.TestContext): Promise<void> {
  const options = resolveOptions(scope);
  const scopes = chain(scope);
  const titlePath = [...scopes.map((s) => s.title).filter((x): x is string => x !== undefined), title];
  const info = new Info(titlePath, options.outputDir ?? process.env.PANTOMIMA_TEST_OUTPUT_DIR ?? 'test-results');
  const timeout = options.timeout ?? DEFAULT_TIMEOUT;
  const connect = options.connect ?? defaultConnect();
  const launched: App[] = [];
  let shared: Desktop | undefined;
  let app: App | undefined;

  const work = async () => {
    shared = await sharedDesktop(connect);
    const desktop = trackedDesktop(shared, JSON.stringify(connect), launched);
    if (options.app) {
      const { path, ...launch } = options.app;
      app = await desktop.launch(path, launch);
    }
    const fixtures: Fixtures = {
      desktop,
      get app(): App {
        if (!app) throw new Error('no app fixture: configure one with test.use({ app: { path, args } })');
        return app;
      },
      testInfo: info,
    };
    let failure: unknown;
    try {
      for (const s of scopes) for (const hook of s.beforeEach) await hook(fixtures);
      await body(fixtures);
    } catch (e) {
      failure = e;
    }
    for (const s of [...scopes].reverse()) {
      for (const hook of s.afterEach) {
        try {
          await hook(fixtures);
        } catch (e) {
          failure ??= e;
        }
      }
    }
    if (failure !== undefined) throw failure;
  };

  try {
    await withTimeout(work(), timeout, info);
  } catch (e) {
    if (shared) await collectFailureArtifacts(options, info, shared, app);
    for (const a of info.attachments) t.diagnostic(`attachment ${a.name}: ${a.path}`);
    if (e instanceof Error && info.attachments.length > 0) {
      e.message += `\n\nAttachments:\n${info.attachments.map((a) => `  ${a.name}: ${a.path}`).join('\n')}`;
    }
    throw e;
  } finally {
    await closeApps(launched);
  }
}

type Register = (title: string, fn: (t: node.TestContext) => Promise<void>) => unknown;

function define(register: Register) {
  return (title: string, body: TestBody) => {
    const scope = current;
    register(title, (t) => run(scope, title, body, t));
  };
}

function describe(register: (title: string, fn: () => void) => unknown) {
  return (title: string, fn: () => void) => {
    const parent = current;
    const scope: Scope = { parent, title, options: {}, beforeEach: [], afterEach: [] };
    register(title, () => {
      current = scope;
      try {
        fn();
      } finally {
        current = parent;
      }
    });
  };
}

const describeFn = Object.assign(describe(node.describe), {
  only: describe((title, fn) => node.describe(title, { only: true }, fn)),
  skip: describe((title, fn) => node.describe(title, { skip: true }, fn)),
});

/**
 * Declare a test, Playwright style: the body gets `desktop`, `app` and
 * `testInfo` fixtures. Runs on `node:test`, so `node --test` runs the file.
 */
export const test = Object.assign(define(node.test), {
  only: define((title, fn) => node.test(title, { only: true }, fn)),
  skip: define((title, fn) => node.test(title, { skip: true }, fn)),
  describe: describeFn,
  /** Options for the tests of the current describe block (or file) and the blocks inside it. */
  use(options: TestOptions): void {
    Object.assign(current.options, options);
  },
  beforeEach(fn: TestBody): void {
    current.beforeEach.push(fn);
  },
  afterEach(fn: TestBody): void {
    current.afterEach.push(fn);
  },
});
