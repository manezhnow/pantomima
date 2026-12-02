import { Connection, type DriverOptions } from './connection.js';
import { Locator, Scope, quote, type TextOptions } from './locator.js';
import type { ElementInfo, Hello, Snapshot } from './protocol.js';

export { Connection, PantomimaError, type DriverOptions } from './connection.js';
export { Locator, roleSelector, textSelector, type RoleOptions, type TextOptions, type TimeoutOptions, type WaitForOptions } from './locator.js';
export * from './protocol.js';

export interface WindowOptions extends TextOptions {
  title: string;
}

export interface SnapshotOptions {
  /** Limit the snapshot to the subtree of this locator. */
  scope?: Locator;
  /** Levels below the scope (or the windows) to include. */
  depth?: number;
}

/** The whole desktop of one machine, reached through one driver. */
export class Desktop extends Scope {
  private constructor(
    protected readonly connection: Connection,
    readonly hello: Hello,
  ) {
    super();
  }

  static async connect(options: DriverOptions = {}): Promise<Desktop> {
    const connection = Connection.start(options);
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

  /** A window or dialog whose title contains `title` (or equals it, with `exact`). */
  window(options: WindowOptions): Locator {
    const match = `[name${options.exact ? '=' : '~='}${quote(options.title)}]`;
    return this.child(`role=window${match}`);
  }

  /** A YAML outline of the visible tree. Its refs work with `getByRef` until the next snapshot. */
  snapshot(options: SnapshotOptions = {}): Promise<Snapshot> {
    return this.connection.send('snapshot', { scope: options.scope?.selector, depth: options.depth });
  }

  close(): Promise<void> {
    return this.connection.close();
  }
}

export const pantomima = {
  /** Start a driver and connect to this machine's desktop. */
  connect: (options?: DriverOptions) => Desktop.connect(options),
};

export default pantomima;
