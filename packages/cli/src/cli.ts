import { parseArgs } from 'node:util';

import { Desktop, PantomimaError, type DriverOptions } from 'pantomima';

const USAGE = `Usage: pantomima <command> [options]

Commands:
  doctor                      Check that the driver starts and which backend it uses
  windows                     List top-level windows, with their process ids
  launch <path> [-- args...]  Start an app, wait for its window and print its pid
  snapshot                    Print a YAML outline of the visible tree, with refs
  click <selector>            Click the element the selector matches
  fill <selector> <text>      Replace the element's value
  press <selector> <key>      Press a key or chord such as Enter or Mod+S
  count <selector>            Count matching elements

Options:
  --backend <name>            auto (default), mock, windows-uia, macos-ax, linux-atspi
  --fixture <path>            Fixture for --backend mock
  --scope <selector>          snapshot: limit to this element's subtree
  --depth <n>                 snapshot: levels to include
  --timeout <ms>              Action timeout (default 5000)
  --json                      Machine-readable output
  -h, --help                  Show this help

Selectors: role=button[name="Save"], text~="welcome", testid=save, ... >> nth=0
Scope to one app with its pid: app=4242 >> role=button[name="Save"]
Each call starts its own driver for now, so snapshot refs do not carry over
between calls, and launched apps keep running after the command exits.`;

export async function run(argv: string[], out: (s: string) => void = console.log): Promise<number> {
  const { values, positionals } = parseArgs({
    args: argv,
    allowPositionals: true,
    options: {
      backend: { type: 'string' },
      fixture: { type: 'string' },
      scope: { type: 'string' },
      depth: { type: 'string' },
      timeout: { type: 'string' },
      json: { type: 'boolean', default: false },
      help: { type: 'boolean', short: 'h', default: false },
    },
  });
  const [command, ...rest] = positionals;
  if (values.help || !command) {
    out(USAGE);
    return command || values.help ? 0 : 1;
  }

  const print = (human: string, data: unknown) => out(values.json ? JSON.stringify(data) : human);
  const timeout = values.timeout ? Number(values.timeout) : undefined;
  const need = (n: number, usage: string) => {
    if (rest.length < n) throw new UsageError(`usage: pantomima ${usage}`);
  };

  const desktop = await Desktop.connect({
    backend: values.backend as DriverOptions['backend'],
    fixture: values.fixture,
  });
  try {
    switch (command) {
      case 'doctor': {
        const h = desktop.hello;
        print(`driver ${h.driverVersion}, protocol ${h.protocolVersion}, backend ${h.backend} on ${h.platform}: ok`, h);
        break;
      }
      case 'windows': {
        const windows = await desktop.windows();
        print(windows.map((w) => `${w.role} "${w.name}"${w.pid ? ` (pid ${w.pid})` : ''}`).join('\n'), windows);
        break;
      }
      case 'snapshot': {
        const snap = await desktop.snapshot({
          scope: values.scope ? desktop.locator(values.scope) : undefined,
          depth: values.depth !== undefined ? Number(values.depth) : undefined,
        });
        print(snap.text.trimEnd(), snap);
        break;
      }
      case 'launch': {
        need(1, 'launch <path> [-- args...]');
        // Without a daemon the driver exits with this command, so the app must outlive it.
        const app = await desktop.launch(rest[0]!, { args: rest.slice(1), timeout, detach: true });
        const title = app.launchWindow ? ` "${app.launchWindow.name}"` : '';
        print(`launched pid ${app.pid}${title}; scope with app=${app.pid}`, { pid: app.pid, window: app.launchWindow });
        break;
      }
      case 'click': {
        need(1, 'click <selector>');
        const r = await desktop.locator(rest[0]!).click({ timeout });
        print(`clicked (${r.route}, ${r.effect})`, r);
        break;
      }
      case 'fill': {
        need(2, 'fill <selector> <text>');
        const r = await desktop.locator(rest[0]!).fill(rest[1]!, { timeout });
        print(`filled (${r.route}, ${r.effect})`, r);
        break;
      }
      case 'press': {
        need(2, 'press <selector> <key>');
        const r = await desktop.locator(rest[0]!).press(rest[1]!, { timeout });
        print(`pressed (${r.route}, ${r.effect})`, r);
        break;
      }
      case 'count': {
        need(1, 'count <selector>');
        const n = await desktop.locator(rest[0]!).count();
        print(String(n), { count: n });
        break;
      }
      default:
        throw new UsageError(`unknown command \`${command}\`\n\n${USAGE}`);
    }
    return 0;
  } finally {
    await desktop.close();
  }
}

class UsageError extends Error {}

export async function main(): Promise<void> {
  try {
    process.exitCode = await run(process.argv.slice(2));
  } catch (e) {
    const json = process.argv.includes('--json');
    if (e instanceof PantomimaError) {
      console.error(json ? JSON.stringify({ isError: true, kind: e.kind, error: e.message, candidates: e.candidates }) : `error: ${e.message}`);
    } else {
      console.error(json ? JSON.stringify({ isError: true, error: String(e) }) : `error: ${e instanceof Error ? e.message : e}`);
    }
    process.exitCode = e instanceof UsageError ? 2 : 1;
  }
}
