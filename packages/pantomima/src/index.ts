import { Connection, PantomimaError, type DriverOptions } from './connection.js';
import { sessionSocketPath } from './session.js';
import { Locator, Scope, quote, type TextOptions } from './locator.js';
import { App, type LaunchOptions } from './app.js';
import type { ElementInfo, Hello, Inspection, Launched, RecordedAction, Snapshot } from './protocol.js';

export { App, type LaunchOptions } from './app.js';

export { Connection, PantomimaError, type DriverOptions } from './connection.js';
export {
  Locator,
  roleSelector,
  textSelector,
  type CaptureOptions,
  type ClickOptions,
  type RoleOptions,
  type ScreenshotOptions,
  type ScrollOptions,
  type TextOptions,
  type TimeoutOptions,
  type WaitForOptions,
} from './locator.js';
export * from './protocol.js';
export { actionLine, generateTest, simplifyActions, type GenerateOptions } from './codegen.js';

export {
  isSessionRunning,
  serveSession,
  sessionSocketPath,
  type SessionInfo,
  type SessionOptions,
} from './session.js';

export interface ConnectOptions extends DriverOptions {
  /** Join this running session instead of starting a driver. Driver options are then ignored. */
  session?: string;
}

export interface WindowOptions extends TextOptions {
  title: string;
}

export interface SnapshotOptions {
  /** Limit the snapshot to the subtree of this locator. */
  scope?: Locator;
  /** Levels below the scope (or the windows) to include. */
  depth?: number;
}

export interface InspectOptions {
  /** Inspect this element instead of the focused window. */
  scope?: Locator;
  /** Levels below the window to include. Selectors stay unique across the whole window. */
  depth?: number;
  /**
   * Never inspect windows of these processes (such as your terminal): while one of
   * them has focus, the window inspected last is shown again.
   */
  ignorePids?: number[];
}

/** The whole desktop of one machine, reached through one driver. */
export class Desktop extends Scope {
  private constructor(
    protected readonly connection: Connection,
    readonly hello: Hello,
  ) {
    super();
  }

  /**
   * Start a driver of our own, or with `session`, join a running session (see
   * `pantomima session start`) whose refs and launched apps outlive this desktop.
   */
  static async connect(options: ConnectOptions = {}): Promise<Desktop> {
    const connection =
      options.session === undefined
        ? Connection.start(options)
        : await Connection.connectSocket(sessionSocketPath(options.session)).catch((e: Error) => {
            throw new PantomimaError(
              `no pantomima session \`${options.session}\` is running (${e.message}); start one with \`pantomima session start\``,
            );
          });
    try {
      const hello = await connection.send<Hello>('hello');
      return new Desktop(connection, hello);
    } catch (e) {
      await connection.close().catch(() => {});
      throw e;
    }
  }

  protected child(selector: string): Locator {
    return new Locator(this.connection, selector);
  }

  /** Top-level windows, as the platform reports them. */
  windows(): Promise<ElementInfo[]> {
    return this.connection.send('windows.list');
  }

  /**
   * A top-level window or dialog whose title contains `title` (or equals it, with
   * `exact`). Only top-level elements are checked, so this is fast on busy desktops.
   */
  window(options: WindowOptions): Locator {
    return this.child(`window${options.exact ? '=' : '~='}${quote(options.title)}`);
  }

  /**
   * Start an app and wait for its first window. The app belongs to this
   * desktop: it is closed with `close()`, unless launched with `detach: true`.
   */
  async launch(path: string, options: LaunchOptions = {}): Promise<App> {
    const launched = await this.connection.send<Launched>('app.launch', {
      path,
      args: options.args ?? [],
      cwd: options.cwd,
      env: options.env,
      timeoutMs: options.timeout,
      waitForWindow: options.waitForWindow,
      detach: options.detach,
    });
    return new App(this.connection, launched.pid, launched.window);
  }

  /** An app that is already running, found by process id (see `ElementInfo.pid`). */
  app(pid: number): App {
    return new App(this.connection, pid);
  }

  /** A YAML outline of the visible tree. Its refs work with `getByRef` until the next snapshot. */
  snapshot(options: SnapshotOptions = {}): Promise<Snapshot> {
    return this.connection.send('snapshot', { scope: options.scope?.selector, depth: options.depth });
  }

  /**
   * The focused window's tree with refs (as in `snapshot`) and, for every element,
   * a selector that matches it and nothing else, to paste into tests.
   */
  inspect(options: InspectOptions = {}): Promise<Inspection> {
    return this.connection.send('inspect', {
      scope: options.scope?.selector,
      depth: options.depth,
      ignorePids: options.ignorePids ?? [],
    });
  }

  /**
   * Start recording what a person does in any app (clicks, toggles, selections,
   * text edits), except in the processes in `ignorePids`. Read it with `recordedActions`.
   */
  async startRecording(options: { ignorePids?: number[] } = {}): Promise<void> {
    await this.connection.send('recorder.start', { ignorePids: options.ignorePids ?? [] });
  }

  /** Actions recorded since the last call, oldest first, each with a unique selector. */
  recordedActions(): Promise<RecordedAction[]> {
    return this.connection.send('recorder.poll');
  }

  async stopRecording(): Promise<void> {
    await this.connection.send('recorder.stop');
  }

  close(): Promise<void> {
    return this.connection.close();
  }
}

export const pantomima = {
  /** Start a driver and connect to this machine's desktop. */
  connect: (options?: ConnectOptions) => Desktop.connect(options),
};

export default pantomima;
