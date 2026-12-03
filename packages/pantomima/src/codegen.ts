// Turns recorded actions into a test that replays them.

import type { RecordedAction } from './protocol.js';

export interface GenerateOptions {
  /** The test's name (default `recorded`). */
  name?: string;
}

/**
 * Drop what a replay does not need: a click that only focused a field that is
 * filled next, and every fill of a field but the last one in a row.
 */
export function simplifyActions(actions: RecordedAction[]): RecordedAction[] {
  const out: RecordedAction[] = [];
  for (const a of actions) {
    const last = out[out.length - 1];
    if (last && last.selector === a.selector && a.action === 'fill' && (last.action === 'fill' || isTextField(last))) {
      out[out.length - 1] = a;
      continue;
    }
    out.push(a);
  }
  return out;
}

function isTextField(a: RecordedAction): boolean {
  return a.action === 'click' && (a.info.role === 'textbox' || a.info.role === 'combobox');
}

/** One TypeScript statement for an action, such as `await desktop.locator('...').click();`. */
export function actionLine(a: RecordedAction): string {
  const locator = `desktop.locator(${literal(a.selector)})`;
  return a.action === 'fill' ? `await ${locator}.fill(${literal(a.value ?? '')});` : `await ${locator}.click();`;
}

/** A `node:test` file that connects to the desktop and replays the actions. */
export function generateTest(actions: RecordedAction[], options: GenerateOptions = {}): string {
  const body = simplifyActions(actions).map((a) => `    ${actionLine(a)}`);
  return [
    "import { test } from 'node:test';",
    '',
    "import { Desktop } from 'pantomima';",
    '',
    `test(${literal(options.name ?? 'recorded')}, async () => {`,
    '  const desktop = await Desktop.connect();',
    '  try {',
    ...(body.length ? body : ['    // Nothing was recorded.']),
    '  } finally {',
    '    await desktop.close();',
    '  }',
    '});',
    '',
  ].join('\n');
}

/** A single-quoted TypeScript string literal. */
function literal(s: string): string {
  return `'${s.replace(/\\/g, '\\\\').replace(/'/g, "\\'").replace(/\n/g, '\\n').replace(/\r/g, '\\r')}'`;
}
