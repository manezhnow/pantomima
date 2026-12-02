import { spawn } from 'node:child_process';
import { writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';

import {
  Connection,
  Desktop,
  PantomimaError,
  isSessionRunning,
  serveSession,
  sessionSocketPath,
  type DriverOptions,
  type SessionInfo,
} from 'pantomima';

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
  screenshot <selector>       Save a PNG of the element (--window: of the whole window)
  session start|stop|status   Keep one driver running between commands (see below)

Options:
  --backend <name>            auto (default), mock, windows-uia, macos-ax, linux-atspi
  --fixture <path>            Fixture for --backend mock
  --scope <selector>          snapshot: limit to this element's subtree
  --depth <n>                 snapshot: levels to include
  --timeout <ms>              Action timeout (default 5000)
  -o, --output <file>         screenshot: where to write the PNG (default screenshot.png)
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
      output: { type: 'string', short: 'o' },
      window: { type: 'boolean', default: false },
      session: { type: 'string' },
      'no-session': { type: 'boolean', default: false },
      'idle-timeout': { type: 'string' },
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
      case 'launch': {
        need(1, 'launch <path> [-- args...]');
        // Without a session the driver exits with this command, so the app must outlive it.
        const app = await desktop.launch(rest[0]!, { args: rest.slice(1), timeout, detach: !inSession });
        const title = app.launchWindow ? ` "${app.launchWindow.name}"` : '';
        print(`launched pid ${app.pid}${title}; scope with app=${app.pid}`, { pid: app.pid, window: app.launchWindow });
        break;
      }
      case 'click': {
        need(1, 'click <selector>');
        const r = await desktop.locator(target(rest[0]!)).click({ timeout });
        print(`clicked (${r.route}, ${r.effect})`, r);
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
