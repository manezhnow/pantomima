import { McpServer } from '@modelcontextprotocol/sdk/server/mcp.js';
import type { CallToolResult } from '@modelcontextprotocol/sdk/types.js';
import { Desktop, PantomimaError, type ActionResult, type DriverOptions, type ElementInfo, type Locator } from 'pantomima';
import { z } from 'zod';

export interface ServerOptions {
  /** How to start the driver; defaults to this machine's backend. */
  driver?: DriverOptions;
}

const INSTRUCTIONS = `Pantomima drives native desktop apps through the platform accessibility tree.
Start with desktop_snapshot: it lists visible elements with refs such as s1e7. Act on an element
by passing its ref (or a selector) as \`target\`. Refs belong to the latest snapshot only, so take a
new snapshot after the UI changes. Selectors look like role=button[name="Save"], text~="welcome",
testid=save, window~="Notepad" >> role=textbox, app=4242 >> role=button, joined with " >> ".
Start selectors with window= or app= when you can: they skip searching whole trees. Actions wait for exactly one visible,
enabled match; an ambiguous target fails at once and lists the candidates.`;

const target = z
  .string()
  .describe('A ref from the latest desktop_snapshot (like "s1e7") or a selector (like role=button[name="Save"])');
const timeoutMs = z.number().int().nonnegative().optional().describe('How long to wait, in ms (default 5000)');

/** Bare refs are the common case for agents; everything else is a selector. */
export function toSelector(t: string): string {
  return /^s\d+e\d+$/.test(t.trim()) ? `ref=${t.trim()}` : t;
}

function text(s: string): CallToolResult {
  return { content: [{ type: 'text', text: s }] };
}

function describe(e: ElementInfo): string {
  const pid = e.pid ? ` (pid ${e.pid})` : '';
  return `${e.role} "${e.name}"${pid}`;
}

function failure(e: unknown): CallToolResult {
  if (!(e instanceof PantomimaError)) {
    return { isError: true, content: [{ type: 'text', text: `error: ${e instanceof Error ? e.message : String(e)}` }] };
  }
  const lines = [`${e.kind}: ${e.message.split('\nHint:')[0]}`];
  if (e.candidates.length > 0) {
    lines.push('Candidates:', ...e.candidates.map((c) => `- ${describe(c)}`));
  }
  if (e.hint) lines.push(`Hint: ${e.hint}`);
  return { isError: true, content: [{ type: 'text', text: lines.join('\n') }] };
}

function acted(verb: string, r: ActionResult): CallToolResult {
  const note =
    r.effect === 'confirmed'
      ? ''
      : r.effect === 'suspected_noop'
        ? ' The UI did not seem to change; check with desktop_snapshot.'
        : ' Take a desktop_snapshot to check the result.';
  return text(`${verb} (route: ${r.route}, effect: ${r.effect}).${note}`);
}

/**
 * Build the MCP server. The driver starts on the first tool call and stops,
 * closing the apps it launched, when the server closes.
 */
export function createServer(options: ServerOptions = {}): McpServer {
  const server = new McpServer({ name: 'pantomima', version: '0.0.1' }, { instructions: INSTRUCTIONS });

  let desktop: Promise<Desktop> | undefined;
  const connect = () => (desktop ??= Desktop.connect(options.driver ?? {}));
  const locate = async (t: string): Promise<Locator> => (await connect()).locator(toSelector(t));
  const run =
    <A>(fn: (args: A) => Promise<CallToolResult>) =>
    async (args: A): Promise<CallToolResult> => {
      try {
        return await fn(args);
      } catch (e) {
        return failure(e);
      }
    };

  const close = server.close.bind(server);
  server.close = async () => {
    const d = desktop;
    desktop = undefined;
    if (d) await (await d.catch(() => undefined))?.close();
    await close();
  };

  server.registerTool(
    'desktop_snapshot',
    {
      title: 'Snapshot the desktop',
      description:
        'A YAML outline of the visible accessibility tree with refs for every element. Scope it to one app or window to keep it short.',
      inputSchema: {
        scope: target.optional().describe('Only this element and its descendants, e.g. app=4242 or a ref'),
        depth: z.number().int().nonnegative().optional().describe('Levels below the scope to include'),
      },
      annotations: { readOnlyHint: true },
    },
    run(async ({ scope, depth }) => {
      const d = await connect();
      const snap = await d.snapshot({ scope: scope ? d.locator(toSelector(scope)) : undefined, depth });
      return text(snap.text.trimEnd() || '(nothing visible)');
    }),
  );

  server.registerTool(
    'desktop_windows',
    {
      title: 'List windows',
      description: 'Top-level windows and dialogs with their process ids. Scope later calls with app=<pid>.',
      annotations: { readOnlyHint: true },
    },
    run(async () => {
      const windows = await (await connect()).windows();
      return text(windows.map((w) => `- ${describe(w)}${w.states.visible ? '' : ' [hidden]'}`).join('\n') || '(none)');
    }),
  );

  server.registerTool(
    'desktop_launch',
    {
      title: 'Launch an app',
      description:
        'Start a program and wait for its first window. Returns its pid; use app=<pid> in targets to stay inside it. The app is closed when this server stops.',
      inputSchema: {
        path: z.string().describe('Executable path or a program name on PATH'),
        args: z.array(z.string()).optional(),
        cwd: z.string().optional(),
        timeoutMs: z.number().int().nonnegative().optional().describe('How long to wait for the window (default 30000)'),
      },
    },
    run(async ({ path, args, cwd, timeoutMs }) => {
      const app = await (await connect()).launch(path, { args, cwd, timeout: timeoutMs });
      const win = app.launchWindow ? `, window ${describe(app.launchWindow)}` : '';
      return text(`Launched pid ${app.pid}${win}. Scope with app=${app.pid}, e.g. desktop_snapshot { scope: "app=${app.pid}" }.`);
    }),
  );

  server.registerTool(
    'desktop_close_app',
    {
      title: 'Close an app',
      description: 'Stop an app started with desktop_launch. Unsaved work in it is lost.',
      inputSchema: { pid: z.number().int().positive() },
      annotations: { destructiveHint: true },
    },
    run(async ({ pid }) => {
      const r = await (await connect()).app(pid).close();
      return text(`Closed pid ${pid} (exit code ${r.exitCode ?? 'none'}).`);
    }),
  );

  server.registerTool(
    'desktop_click',
    {
      title: 'Click',
      description:
        'Click (invoke, toggle or select) the element. Waits for one visible, enabled match. ' +
        'A right or middle click, or a double click (clickCount 2), always uses the pointer.',
      inputSchema: {
        target,
        button: z.enum(['left', 'right', 'middle']).optional().describe('Default left'),
        clickCount: z.number().int().min(1).max(3).optional().describe('Clicks in a row; 2 is a double click'),
        timeoutMs,
      },
    },
    run(async ({ target: t, button, clickCount, timeoutMs: timeout }) =>
      acted('Clicked', await (await locate(t)).click({ button, clickCount, timeout })),
    ),
  );

  server.registerTool(
    'desktop_hover',
    {
      title: 'Hover',
      description: 'Move the pointer onto the element and leave it there, to show a tooltip or a hover state.',
      inputSchema: { target, timeoutMs },
    },
    run(async ({ target: t, timeoutMs: timeout }) => acted('Hovered', await (await locate(t)).hover({ timeout }))),
  );

  server.registerTool(
    'desktop_scroll',
    {
      title: 'Scroll with the wheel',
      description: 'Turn the mouse wheel over the element, in notches. Positive deltaY scrolls down, positive deltaX right.',
      inputSchema: {
        target,
        deltaX: z.number().int().min(-100).max(100).optional(),
        deltaY: z.number().int().min(-100).max(100).optional(),
        timeoutMs,
      },
    },
    run(async ({ target: t, deltaX, deltaY, timeoutMs: timeout }) =>
      acted('Scrolled', await (await locate(t)).scroll({ deltaX, deltaY, timeout })),
    ),
  );

  server.registerTool(
    'desktop_drag',
    {
      title: 'Drag and drop',
      description: 'Drag the element onto another with the pointer: press on target, move to dropTarget, release.',
      inputSchema: { target, dropTarget: target, timeoutMs },
    },
    run(async ({ target: t, dropTarget, timeoutMs: timeout }) =>
      acted('Dragged', await (await locate(t)).dragTo(await locate(dropTarget), { timeout })),
    ),
  );

  server.registerTool(
    'desktop_fill',
    {
      title: 'Fill',
      description: "Replace a text field's value.",
      inputSchema: { target, text: z.string(), timeoutMs },
    },
    run(async ({ target: t, text: value, timeoutMs: timeout }) =>
      acted('Filled', await (await locate(t)).fill(value, { timeout })),
    ),
  );

  server.registerTool(
    'desktop_press',
    {
      title: 'Press a key',
      description: 'Press a key or chord on the element, such as Enter, Escape or Mod+S (Mod is Ctrl, or Cmd on macOS).',
      inputSchema: { target, key: z.string(), timeoutMs },
    },
    run(async ({ target: t, key, timeoutMs: timeout }) => acted(`Pressed ${key}`, await (await locate(t)).press(key, { timeout }))),
  );

  server.registerTool(
    'desktop_wait_for',
    {
      title: 'Wait for an element',
      description: 'Wait until the target is visible (default), hidden, attached or detached.',
      inputSchema: { target, state: z.enum(['visible', 'hidden', 'attached', 'detached']).optional(), timeoutMs },
      annotations: { readOnlyHint: true },
    },
    run(async ({ target: t, state, timeoutMs: timeout }) => {
      await (await locate(t)).waitFor({ state, timeout });
      return text(`${t} is ${state ?? 'visible'}.`);
    }),
  );

  server.registerTool(
    'desktop_screenshot',
    {
      title: 'Screenshot',
      description:
        'A PNG of one element, or with window: true of the whole top-level window or dialog the target matches (e.g. app=4242). Use it to check what the accessibility tree cannot show: layout, images, colours, rendering.',
      inputSchema: {
        target,
        window: z.boolean().optional().describe('Capture the whole window or dialog the target matches (default false)'),
        timeoutMs,
      },
      annotations: { readOnlyHint: true },
    },
    run(async ({ target: t, window, timeoutMs: timeout }) => {
      const shot = await (await locate(t)).capture({ window, timeout });
      const { x, y, width, height } = shot.bounds;
      const scale = shot.scale === 1 ? '' : ` at scale ${shot.scale}`;
      return {
        content: [
          { type: 'image', data: shot.data, mimeType: shot.mimeType },
          {
            type: 'text',
            text: `Screenshot of ${t}: ${shot.width}x${shot.height} px${scale}, screen area ${width}x${height} at (${x}, ${y}).`,
          },
        ],
      };
    }),
  );

  server.registerTool(
    'desktop_inspect',
    {
      title: 'Inspect an element',
      description: 'Everything known about one element: role, name, value, states, bounds, pid, native role.',
      inputSchema: { target, timeoutMs },
      annotations: { readOnlyHint: true },
    },
    run(async ({ target: t, timeoutMs: timeout }) =>
      text(JSON.stringify(await (await locate(t)).info({ timeout }), null, 2)),
    ),
  );

  return server;
}
