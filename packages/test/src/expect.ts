import type { ElementInfo, Locator } from 'pantomima';

export interface ExpectOptions {
  /** Milliseconds to keep retrying. Default 5000. */
  timeout?: number;
}

const DEFAULT_TIMEOUT = 5000;
const POLL_MS = 50;

/** Thrown when an assertion is still false at its timeout. */
export class AssertionError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'AssertionError';
  }
}

type Matcher = string | RegExp;

function matches(actual: string, expected: Matcher): boolean {
  return typeof expected === 'string' ? actual === expected : expected.test(actual);
}

async function tryInfo(locator: Locator): Promise<ElementInfo | undefined> {
  try {
    return (await locator.count()) === 1 ? await locator.info({ timeout: 0 }) : undefined;
  } catch {
    return undefined;
  }
}

class LocatorAssertions {
  constructor(
    private readonly locator: Locator,
    private readonly negate: boolean,
  ) {}

  /** The same assertions, inverted. */
  get not(): LocatorAssertions {
    return new LocatorAssertions(this.locator, !this.negate);
  }

  toBeVisible(options?: ExpectOptions): Promise<void> {
    return this.poll('to be visible', options, async () => (await tryInfo(this.locator))?.states.visible === true);
  }

  toBeHidden(options?: ExpectOptions): Promise<void> {
    return this.poll('to be hidden', options, async () => (await tryInfo(this.locator))?.states.visible !== true);
  }

  toBeEnabled(options?: ExpectOptions): Promise<void> {
    return this.poll('to be enabled', options, async () => (await tryInfo(this.locator))?.states.enabled === true);
  }

  toBeDisabled(options?: ExpectOptions): Promise<void> {
    return this.poll('to be disabled', options, async () => (await tryInfo(this.locator))?.states.enabled === false);
  }

  toBeChecked(options?: ExpectOptions): Promise<void> {
    return this.poll('to be checked', options, async () => (await tryInfo(this.locator))?.states.checked === true);
  }

  /** Matches the element's accessible name (its visible text for most controls). */
  toHaveText(expected: Matcher, options?: ExpectOptions): Promise<void> {
    return this.poll(`to have text ${String(expected)}`, options, async () => {
      const info = await tryInfo(this.locator);
      return info !== undefined && matches(info.name, expected);
    });
  }

  toHaveValue(expected: Matcher, options?: ExpectOptions): Promise<void> {
    return this.poll(`to have value ${String(expected)}`, options, async () => {
      const info = await tryInfo(this.locator);
      return info !== undefined && matches(info.value ?? '', expected);
    });
  }

  toHaveCount(expected: number, options?: ExpectOptions): Promise<void> {
    return this.poll(`to have count ${expected}`, options, async () => (await this.locator.count()) === expected);
  }

  private async poll(what: string, options: ExpectOptions | undefined, check: () => Promise<boolean>): Promise<void> {
    const timeout = options?.timeout ?? DEFAULT_TIMEOUT;
    const deadline = Date.now() + timeout;
    for (;;) {
      if ((await check()) !== this.negate) return;
      if (Date.now() >= deadline) {
        const last = await tryInfo(this.locator);
        const state = last ? `\nLast seen: ${JSON.stringify(last)}` : '\nNo single element matched.';
        throw new AssertionError(
          `expected ${this.locator.selector} ${this.negate ? 'not ' : ''}${what} within ${timeout}ms${state}`,
        );
      }
      await new Promise((r) => setTimeout(r, POLL_MS));
    }
  }
}

/** Web-first style assertions: each retries until it passes or times out. */
export function expect(locator: Locator): LocatorAssertions {
  return new LocatorAssertions(locator, false);
}

export type { LocatorAssertions };
