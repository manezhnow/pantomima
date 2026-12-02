import type { Connection } from './connection.js';
import { Locator, Scope, type ScreenshotOptions } from './locator.js';
import type { Closed, ElementInfo } from './protocol.js';

export interface LaunchOptions {
  args?: string[];
  cwd?: string;
  /** Extra environment variables for the app. */
  env?: Record<string, string>;
  /** How long to wait for the first window, in ms (default 30000). */
  timeout?: number;
  /** Return as soon as the process starts (default false). */
  waitForWindow?: boolean;
  /** Keep the app running after the desktop is closed (default false). */
  detach?: boolean;
}

/**
 * One running app. Locators from an app search only its own windows and
 * dialogs, so two apps with the same button names never clash.
 */
export class App extends Scope {
  constructor(
    protected readonly connection: Connection,
    readonly pid: number,
    /** The first window, as it was when the app was launched. */
    readonly launchWindow?: ElementInfo,
  ) {
    super();
  }

  protected child(selector: string): Locator {
    return new Locator(this.connection, `app=${this.pid} >> ${selector}`);
  }

  /** The app's top-level window or dialog; strict, so it fails if the app has several. */
  window(): Locator {
    return new Locator(this.connection, `app=${this.pid}`);
  }

  /** A PNG of the app's top-level window or dialog; strict, like `window()`. */
  screenshot(options: ScreenshotOptions = {}): Promise<Buffer> {
    return this.window().windowScreenshot(options);
  }

  /** The app's top-level windows and dialogs, right now. */
  async windows(): Promise<ElementInfo[]> {
    const all = await this.connection.send<ElementInfo[]>('windows.list');
    return all.filter((w) => w.pid === this.pid);
  }

  /** Stop the app. Only apps launched (and not detached) by this desktop can be closed. */
  close(): Promise<Closed> {
    return this.connection.send('app.close', { pid: this.pid });
  }
}
