import { spawn } from 'node:child_process';
import { writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';

import {
  Connection,
  Desktop,
  PantomimaError,
  actionLine,
  generateTest,
  simplifyActions,
  isSessionRunning,
  serveSession,
  sessionSocketPath,
  type DriverOptions,
  type MouseButton,
  type RecordedAction,
  type SessionInfo,
} from 'pantomima';

const USAGE = `Usage: pantomima <command> [options]

Commands:
  doctor                      Check that the driver starts and which backend it uses
  windows                     List top-level windows, with their process ids
  launch <path> [-- args...]  Start an app, wait for its window and print its pid
  snapshot                    Print a YAML outline of the visible tree, with refs
  inspect                     Show the focused window's tree, live, with refs and selectors
  codegen                     Record what you do in apps as a TypeScript test, until Ctrl+C
  click <selector>            Click the element the selector matches
                              (--button right|middle, --count 2 use the pointer)
  dblclick <selector>         Double-click the element with the pointer
  hover <selector>            Move the pointer onto the element
  scroll <selector> <dir> [n] Turn the mouse wheel over it: up, down, left or right, n notches (default 1)
  drag <selector> <target>    Drag the element onto the target with the pointer
  fill <selector> <text>      Replace the element's value
  press <selector> <key>      Press a key or chord such as Enter or Mod+S
  count <selector>            Count matching elements
  screenshot <selector>       Save a PNG of the element (--window: of the whole window)
  session start|stop|status   Keep one driver running between commands (see below)

Options:
  --backend <name>            auto (default), mock, windows-uia, macos-ax, linux-atspi
  --fixture <path>            Fixture for --backend mock
  --scope <selector>          snapshot, inspect: limit to this element's subtree
  --depth <n>                 snapshot, inspect: levels to include
  --once                      inspect: print once and exit (the default when not on a terminal)
  --interval <ms>             inspect, codegen: how often to refresh (default 1000, 200)
  --name <name>               codegen: the test's name (default \`recorded\`)
  --duration <ms>             codegen: stop on its own after this long
  --timeout <ms>              Action timeout (default 5000)
  --button <name>             click: left (default), right or middle
  --count <n>                 click: clicks in a row, 1 to 3
  -o, --output <file>         screenshot: where to write the PNG (default screenshot.png);
                              codegen: write the test here instead of to stdout
  --window                    screenshot: capture the top-level window or dialog the selector matches
  --session <name>            Use this session (default: \`default\`, if it is running)
  --no-session                Start a driver just for this command
  --json                      Machine-readable output
  -h, --help                  Show this help

Targets: a ref from the latest snapshot (s1e7) or a selector, such as
role=button[name="Save"], text~="welcome", testid=save, window~="Notepad" >> ...
Scope to one app with its pid: app=4242 >> role=button[name="Save"]
Sessions: after \`pantomima session start\`, every command shares one driver, so
refs from \`snapshot\` keep working in the next command and apps from \`launch\`
stay under the session's control until \`pantomima session stop\` closes them.
Inspect: on a terminal, \`inspect\` follows the focused window until Ctrl+C. Click
the app you want to see; your terminal, focused when it starts, is skipped. Each line
ends with a selector for that element that matches nothing else, to paste into tests.
Codegen: records clicks, toggles, selections and text edits in every app except
your terminal, and prints each action as it happens (to stderr). Inside a
session it also records what other commands do, such as an agent's.
Live inspection uses a driver of its own, so it never replaces a session's refs.
Without a session each command starts its own driver, and \`launch\` leaves the
app running on its own. Commands given --backend or --fixture never join a session.`;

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
      button: { type: 'string' },
      count: { type: 'string' },
      output: { type: 'string', short: 'o' },
      window: { type: 'boolean', default: false },
      session: { type: 'string' },
      'no-session': { type: 'boolean', default: false },
      'idle-timeout': { type: 'string' },
      once: { type: 'boolean', default: false },
      interval: { type: 'string' },
      name: { type: 'string' },
      duration: { type: 'string' },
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

  const driver: DriverOptions = { backend: values.backend as DriverOptions['backend'], fixture: values.fixture };
  if (command === 'session') return session(rest[0], values.session ?? 'default', driver, values['idle-timeout'], print);

  const live = command === 'inspect' && !values.once && !values.json && process.stdout.isTTY === true;
  if (live) return inspectLive(driver, values.scope, numberOption(values.depth), numberOption(values.interval) ?? 1000);

  // Join a session when asked to, or when the default one runs and nothing says otherwise.
  const explicitDriver = values.backend !== undefined || values.fixture !== undefined;
  let sessionName = values['no-session'] ? undefined : (values.session ?? process.env.PANTOMIMA_SESSION);
  if (sessionName === undefined && !values['no-session'] && !explicitDriver && (await isSessionRunning('default'))) {
    sessionName = 'default';
  }
  const inSession = sessionName !== undefined;
  const desktop = await Desktop.connect(inSession ? { session: sessionName } : driver);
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
          scope: values.scope ? desktop.locator(target(values.scope)) : undefined,
          depth: values.depth !== undefined ? Number(values.depth) : undefined,
        });
        print(snap.text.trimEnd(), snap);
        break;
      }
      case 'inspect': {
        const inspection = await desktop.inspect({
          scope: values.scope ? desktop.locator(target(values.scope)) : undefined,
          depth: numberOption(values.depth),
        });
        if (!inspection.window) {
          print('no window to inspect', inspection);
          return 1;
        }
        print(inspection.text.trimEnd(), inspection);
        break;
      }
      case 'codegen': {
        const actions = await record(desktop, numberOption(values.interval) ?? 200, numberOption(values.duration));
        const code = generateTest(actions, { name: values.name });
        if (values.output) {
          await writeFile(values.output, code);
          print(`wrote ${simplifyActions(actions).length} actions to ${values.output}`, { output: values.output, actions });
        } else {
          print(code.trimEnd(), { code, actions });
        }
        break;
      }
      case 'launch': {
        need(1, 'launch <path> [-- args...]');
        // Without a session the driver exits with this command, so the app must outlive it.
        const app = await desktop.launch(rest[0]!, { args: rest.slice(1), timeout, detach: !inSession });
        const title = app.launchWindow ? ` "${app.launchWindow.name}"` : '';
        print(`launched pid ${app.pid}${title}; scope with app=${app.pid}`, { pid: app.pid, window: app.launchWindow });
        break;
      }
      case 'click': {
        need(1, 'click <selector> [--button left|right|middle] [--count n]');
        const button = values.button;
        if (button !== undefined && !['left', 'right', 'middle'].includes(button)) {
          throw new UsageError(`unknown button \`${button}\`; use left, right or middle`);
        }
        const clickCount = values.count !== undefined ? Number(values.count) : undefined;
        const r = await desktop
          .locator(target(rest[0]!))
          .click({ button: button as MouseButton | undefined, clickCount, timeout });
        print(`clicked (${r.route}, ${r.effect})`, r);
        break;
      }
      case 'dblclick': {
        need(1, 'dblclick <selector>');
        const r = await desktop.locator(target(rest[0]!)).dblclick({ timeout });
        print(`double-clicked (${r.route}, ${r.effect})`, r);
        break;
      }
      case 'hover': {
        need(1, 'hover <selector>');
        const r = await desktop.locator(target(rest[0]!)).hover({ timeout });
        print(`hovered (${r.route}, ${r.effect})`, r);
        break;
      }
      case 'scroll': {
        const usage = 'scroll <selector> <up|down|left|right> [notches]';
        need(2, usage);
        const axis = SCROLL_DIRECTIONS[rest[1]!];
        const notches = rest[2] !== undefined ? Number(rest[2]) : 1;
        if (!axis || !Number.isInteger(notches) || notches < 1) throw new UsageError(`usage: pantomima ${usage}`);
        const [x, y] = axis;
        const r = await desktop
          .locator(target(rest[0]!))
          .scroll({ deltaX: x * notches || undefined, deltaY: y * notches || undefined, timeout });
        print(`scrolled ${rest[1]} ${notches} (${r.route}, ${r.effect})`, r);
        break;
      }
      case 'drag': {
        need(2, 'drag <selector> <target>');
        const r = await desktop.locator(target(rest[0]!)).dragTo(desktop.locator(target(rest[1]!)), { timeout });
        print(`dragged (${r.route}, ${r.effect})`, r);
        break;
      }
      case 'fill': {
        need(2, 'fill <selector> <text>');
        const r = await desktop.locator(target(rest[0]!)).fill(rest[1]!, { timeout });
        print(`filled (${r.route}, ${r.effect})`, r);
        break;
      }
      case 'press': {
        need(2, 'press <selector> <key>');
        const r = await desktop.locator(target(rest[0]!)).press(rest[1]!, { timeout });
        print(`pressed (${r.route}, ${r.effect})`, r);
        break;
      }
      case 'count': {
        need(1, 'count <selector>');
        const n = await desktop.locator(target(rest[0]!)).count();
        print(String(n), { count: n });
        break;
      }
      case 'screenshot': {
        need(1, 'screenshot <selector> [-o file.png] [--window]');
        const path = resolve(values.output ?? 'screenshot.png');
        const shot = await desktop.locator(target(rest[0]!)).capture({ timeout, window: values.window });
        await writeFile(path, Buffer.from(shot.data, 'base64'));
        const { data: _, ...meta } = shot;
        print(`saved ${path} (${shot.width}x${shot.height} px)`, { path, ...meta });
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

/** Wheel direction -> [deltaX, deltaY] for one notch. */
const SCROLL_DIRECTIONS: Record<string, [number, number]> = {
  up: [0, -1],
  down: [0, 1],
  left: [-1, 0],
  right: [1, 0],
};
function numberOption(v: string | undefined): number | undefined {
  if (v === undefined) return undefined;
  const n = Number(v);
  if (!Number.isFinite(n) || n < 0) throw new UsageError(`expected a number, got \`${v}\``);
  return n;
}

/** Record until Ctrl+C (or `durationMs`), echoing each action to stderr. */
async function record(desktop: Desktop, intervalMs: number, durationMs: number | undefined): Promise<RecordedAction[]> {
  let stopped = false;
  let wake = () => {};
  const onSigint = () => {
    stopped = true;
    wake();
  };
  process.on('SIGINT', onSigint);
  const deadline = durationMs !== undefined ? Date.now() + durationMs : Infinity;
  const actions: RecordedAction[] = [];
  try {
    // Run by a person in a terminal, whatever has focus now is most likely that terminal.
    const pid = process.stdin.isTTY ? (await desktop.inspect({ depth: 0 })).window?.pid : undefined;
    await desktop.startRecording({ ignorePids: pid !== undefined ? [pid] : [] });
    process.stderr.write('Recording. Use your apps, then press Ctrl+C.\n');
    for (;;) {
      for (const a of await desktop.recordedActions()) {
        actions.push(a);
        process.stderr.write(`  ${actionLine(a)}\n`);
      }
      if (stopped || Date.now() >= deadline) break;
      await new Promise<void>((resolve) => {
        const t = setTimeout(resolve, Math.min(intervalMs, Math.max(0, deadline - Date.now())));
        wake = () => {
          clearTimeout(t);
          resolve();
        };
      });
    }
    await desktop.stopRecording();
    return actions;
  } finally {
    process.off('SIGINT', onSigint);
  }
}

/** Redraw the focused window's tree whenever it changes, until Ctrl+C. */
async function inspectLive(
  driver: DriverOptions,
  scope: string | undefined,
  depth: number | undefined,
  intervalMs: number,
): Promise<number> {
  const desktop = await Desktop.connect(driver);
  let stopped = false;
  let wake = () => {};
  const onSigint = () => {
    stopped = true;
    wake();
  };
  process.on('SIGINT', onSigint);
  try {
    const options = { scope: scope ? desktop.locator(target(scope)) : undefined, depth };
    // Whatever has focus now is most likely the terminal we run in.
    const first = scope ? undefined : await desktop.inspect({ ...options, depth: 0 });
    const ignorePids = first?.window?.pid !== undefined ? [first.window.pid] : [];
    let shown = '';
    while (!stopped) {
      const inspection = await desktop.inspect({ ...options, ignorePids });
      const title = inspection.window ? `${inspection.window.role} "${inspection.window.name}"` : 'no window';
      const body = inspection.window
        ? inspection.text
        : 'Click the window you want to inspect (this terminal is skipped).\n';
      const screen = `pantomima inspect: ${title}. Ctrl+C to stop.\n\n${body}`;
      // Refs change with every inspection; redraw only when the tree does.
      const key = screen.replace(/ \[ref=s\d+e\d+\]/g, '');
      if (key !== shown) {
        process.stdout.write(`\x1b[2J\x1b[H${screen}`);
        shown = key;
      }
      await new Promise<void>((resolve) => {
        const t = setTimeout(resolve, intervalMs);
        wake = () => {
          clearTimeout(t);
          resolve();
        };
      });
    }
    return 0;
  } finally {
    process.off('SIGINT', onSigint);
    await desktop.close();
  }
}

/** A bare ref from a snapshot (`s1e7`) or a selector. */
function target(t: string): string {
  return /^s\d+e\d+$/.test(t.trim()) ? `ref=${t.trim()}` : t;
}

async function session(
  action: string | undefined,
  name: string,
  driver: DriverOptions,
  idleTimeout: string | undefined,
  print: (human: string, data: unknown) => void,
): Promise<number> {
  const idleTimeoutMs = idleTimeout !== undefined ? Number(idleTimeout) : undefined;
  switch (action) {
    case 'serve': // the session itself, in the foreground; `start` runs this in the background
      await serveSession({ ...driver, name, idleTimeoutMs });
      return 0;
    case 'start': {
      if (await isSessionRunning(name)) {
        print(`session ${name} is already running`, { name, running: true });
        return 0;
      }
      const args = [fileURLToPath(new URL('./main.js', import.meta.url)), 'session', 'serve', '--session', name];
      if (driver.backend) args.push('--backend', driver.backend);
      if (driver.fixture) args.push('--fixture', driver.fixture);
      if (idleTimeout !== undefined) args.push('--idle-timeout', idleTimeout);
      spawn(process.execPath, args, { detached: true, stdio: 'ignore', windowsHide: true }).unref();
      const deadline = Date.now() + 10_000;
      while (!(await isSessionRunning(name))) {
        if (Date.now() > deadline) throw new PantomimaError(`session ${name} did not start within 10 s`);
        await new Promise((r) => setTimeout(r, 50));
      }
      const info = await sessionInfo(name);
      print(`session ${name} started (backend ${info.backend}, pid ${info.pid})`, info);
      return 0;
    }
    case 'status': {
      if (!(await isSessionRunning(name))) {
        print(`session ${name} is not running`, { name, running: false });
        return 1;
      }
      const info = await sessionInfo(name);
      print(`session ${name}: backend ${info.backend}, pid ${info.pid}, since ${info.startedAt}`, { ...info, running: true });
      return 0;
    }
    case 'stop': {
      if (!(await isSessionRunning(name))) {
        print(`session ${name} is not running`, { name, running: false });
        return 0;
      }
      const conn = await Connection.connectSocket(sessionSocketPath(name));
      await conn.send('session.stop');
      while (await isSessionRunning(name)) await new Promise((r) => setTimeout(r, 50));
      print(`session ${name} stopped`, { name, running: false });
      return 0;
    }
    default:
      throw new UsageError('usage: pantomima session start|stop|status [--session <name>]');
  }
}

async function sessionInfo(name: string): Promise<SessionInfo> {
  const conn = await Connection.connectSocket(sessionSocketPath(name));
  try {
    return await conn.send<SessionInfo>('session.info');
  } finally {
    await conn.close();
  }
}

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
