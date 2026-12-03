import { writeFile } from 'node:fs/promises';

import { PantomimaError, type Connection } from './connection.js';
import type { ActionResult, ElementInfo, MouseButton, Role, Screenshot } from './protocol.js';

export interface TextOptions {
  /** Match the whole string, case-sensitively. Default: case-insensitive substring. */
  exact?: boolean;
}

export interface RoleOptions extends TextOptions {
  name?: string;
}

export interface TimeoutOptions {
  /** Milliseconds. Default 5000. */
  timeout?: number;
}

export interface ClickOptions extends TimeoutOptions {
  /** Default `left`. Any other button is pointer input, never an accessibility action. */
  button?: MouseButton;
  /** Clicks in a row, 1 to 3. Default 1; more is pointer input. */
  clickCount?: number;
}

export interface ScrollOptions extends TimeoutOptions {
  /** Wheel notches to the right (negative: left). */
  deltaX?: number;
  /** Wheel notches down (negative: up). */
  deltaY?: number;
}

export interface WaitForOptions extends TimeoutOptions {
  state?: 'attached' | 'detached' | 'visible' | 'hidden';
}

export interface ScreenshotOptions extends TimeoutOptions {
  /** Also write the PNG to this file. */
  path?: string;
}

export interface CaptureOptions extends TimeoutOptions {
  /** Capture the whole top-level window or dialog the locator matches. */
  window?: boolean;
}

export function quote(s: string): string {
  return `"${s.replace(/\\/g, '\\\\').replace(/"/g, '\\"')}"`;
}

function textMatch(key: string, value: string, exact?: boolean): string {
  return `[${key}${exact ? '=' : '~='}${quote(value)}]`;
}

export function roleSelector(role: Role, options: RoleOptions = {}): string {
  return `role=${role}${options.name !== undefined ? textMatch('name', options.name, options.exact) : ''}`;
}

export function textSelector(text: string, options: TextOptions = {}): string {
  return `text${options.exact ? '=' : '~='}${quote(text)}`;
}

/** Shared query methods for anything that can scope a search. */
export abstract class Scope {
  protected abstract readonly connection: Connection;
  protected abstract child(selector: string): Locator;

  locator(selector: string): Locator {
    return this.child(selector);
  }

  getByRole(role: Role, options?: RoleOptions): Locator {
    return this.child(roleSelector(role, options));
  }

  getByText(text: string, options?: TextOptions): Locator {
    return this.child(textSelector(text, options));
  }

  /** AutomationId on Windows, AXIdentifier on macOS, accessible-id on Linux. */
  getByTestId(testId: string): Locator {
    return this.child(`testid=${quote(testId)}`);
  }

  /** A ref from the latest snapshot, such as `s3e12`. */
  getByRef(ref: string): Locator {
    return this.child(`ref=${ref}`);
  }
}

/**
 * A lazy query. Nothing is resolved until an action or a read, and every
 * action waits for exactly one visible, enabled match.
 */
export class Locator extends Scope {
  constructor(
    protected readonly connection: Connection,
    readonly selector: string,
  ) {
    super();
  }

  protected child(selector: string): Locator {
    return new Locator(this.connection, `${this.selector} >> ${selector}`);
  }

  nth(index: number): Locator {
    return this.child(`nth=${index}`);
  }

  first(): Locator {
    return this.nth(0);
  }

  last(): Locator {
    return this.nth(-1);
  }

  /**
   * A plain click uses the element's accessibility action when it has one, and the pointer
   * otherwise. A right or middle click, or more than one click, always uses the pointer.
   */
  click(options: ClickOptions = {}): Promise<ActionResult> {
    return this.connection.send('locator.click', {
      selector: this.selector,
      button: options.button,
      clickCount: options.clickCount,
      timeoutMs: options.timeout,
    });
  }

  /** Two left clicks in a row with the pointer. */
  dblclick(options: TimeoutOptions = {}): Promise<ActionResult> {
    return this.click({ ...options, clickCount: 2 });
  }

  /** Move the pointer to the centre of the element and leave it there. */
  hover(options: TimeoutOptions = {}): Promise<ActionResult> {
    return this.connection.send('locator.hover', { selector: this.selector, timeoutMs: options.timeout });
  }

  /** Turn the mouse wheel over the element, in notches: `{ deltaY: 3 }` scrolls down three. */
  scroll(options: ScrollOptions): Promise<ActionResult> {
    return this.connection.send('locator.scroll', {
      selector: this.selector,
      deltaX: options.deltaX,
      deltaY: options.deltaY,
      timeoutMs: options.timeout,
    });
  }

  /** Press the left button on this element, move onto `target` and release it there. */
  dragTo(target: Locator, options: TimeoutOptions = {}): Promise<ActionResult> {
    return this.connection.send('locator.dragTo', {
      selector: this.selector,
      target: target.selector,
      timeoutMs: options.timeout,
    });
  }

  /** Replace the element's text. On a slider, `text` is the number to set, such as `'75'`. */
  fill(text: string, options: TimeoutOptions = {}): Promise<ActionResult> {
    return this.connection.send('locator.fill', { selector: this.selector, text, timeoutMs: options.timeout });
  }

  /** A key or chord such as `Enter` or `Mod+S` (`Mod` is Ctrl, or Cmd on macOS). */
  press(key: string, options: TimeoutOptions = {}): Promise<ActionResult> {
    return this.connection.send('locator.press', { selector: this.selector, key, timeoutMs: options.timeout });
  }

  /** Select this item: a list item, tab, tree item or option. */
  select(options: TimeoutOptions = {}): Promise<ActionResult> {
    return this.connection.send('locator.select', { selector: this.selector, timeoutMs: options.timeout });
  }

  /**
   * Select the option with exactly this name in a combobox, list or tab list. A closed
   * combobox or pop-up button is opened for the choice and closed again.
   */
  selectOption(option: string, options: TimeoutOptions = {}): Promise<ActionResult> {
    return this.connection.send('locator.selectOption', {
      selector: this.selector,
      option,
      timeoutMs: options.timeout,
    });
  }

  /** Open a combobox, menu or tree item. */
  expand(options: TimeoutOptions = {}): Promise<ActionResult> {
    return this.connection.send('locator.expand', { selector: this.selector, timeoutMs: options.timeout });
  }

  /** Close a combobox, menu or tree item. */
  collapse(options: TimeoutOptions = {}): Promise<ActionResult> {
    return this.connection.send('locator.collapse', { selector: this.selector, timeoutMs: options.timeout });
  }

  waitFor(options: WaitForOptions = {}): Promise<void> {
    return this.connection.send('locator.waitFor', {
      selector: this.selector,
      state: options.state ?? 'visible',
      timeoutMs: options.timeout,
    });
  }

  /**
   * A PNG of the element's bounds. Waits like actions do for one visible match; disabled
   * elements are fine. With `path`, the PNG is also written to that file.
   */
  screenshot(options: ScreenshotOptions = {}): Promise<Buffer> {
    return this.savePng({ timeout: options.timeout }, options.path);
  }

  /**
   * A PNG of the whole top-level window or dialog this locator matches (start the selector
   * with `window=` or `app=`). On Windows and macOS, other windows covering it do not show.
   */
  windowScreenshot(options: ScreenshotOptions = {}): Promise<Buffer> {
    return this.savePng({ timeout: options.timeout, window: true }, options.path);
  }

  /** The screenshot as the driver sends it: base64 PNG data plus its size, scale and bounds. */
  capture(options: CaptureOptions = {}): Promise<Screenshot> {
    return this.connection.send(options.window ? 'window.screenshot' : 'element.screenshot', {
      selector: this.selector,
      timeoutMs: options.timeout,
    });
  }

  private async savePng(options: CaptureOptions, path?: string): Promise<Buffer> {
    const png = Buffer.from((await this.capture(options)).data, 'base64');
    if (path !== undefined) await writeFile(path, png);
    return png;
  }

  count(): Promise<number> {
    return this.connection.send('locator.count', { selector: this.selector });
  }

  /**
   * Everything the driver knows about the single matching element. Waits up to
   * `timeout` ms (default 5000) for a match to appear; `timeout: 0` reads once.
   */
  info(options: { timeout?: number } = {}): Promise<ElementInfo> {
    return this.connection.send('locator.info', { selector: this.selector, timeoutMs: options.timeout });
  }

  async name(): Promise<string> {
    return (await this.info()).name;
  }

  async inputValue(): Promise<string> {
    return (await this.info()).value ?? '';
  }

  async isVisible(): Promise<boolean> {
    // Like Playwright, isVisible() never waits: a missing element is just not visible.
    try {
      return (await this.info({ timeout: 0 })).states.visible;
    } catch (e) {
      if (e instanceof PantomimaError && e.kind === 'timeout') return false;
      throw e;
    }
  }

  async isEnabled(): Promise<boolean> {
    return (await this.info()).states.enabled;
  }

  async isChecked(): Promise<boolean> {
    return (await this.info()).states.checked === true;
  }

  async isSelected(): Promise<boolean> {
    return (await this.info()).states.selected;
  }

  /** `undefined` for elements that cannot expand. */
  async isExpanded(): Promise<boolean | undefined> {
    return (await this.info()).states.expanded;
  }

  toString(): string {
    return `Locator(${this.selector})`;
  }
}
