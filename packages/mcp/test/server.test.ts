// End-to-end: MCP client -> pantomima MCP server -> pantomima-driver -> mock backend.
// Needs `cargo build` first so target/debug/pantomima-driver exists.

import assert from 'node:assert/strict';
import { dirname, resolve } from 'node:path';
import { after, before, describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

import { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { InMemoryTransport } from '@modelcontextprotocol/sdk/inMemory.js';
import type { CallToolResult } from '@modelcontextprotocol/sdk/types.js';
import type { McpServer } from '@modelcontextprotocol/sdk/server/mcp.js';

import { createServer, toSelector } from '../src/server.js';

const fixture = resolve(dirname(fileURLToPath(import.meta.url)), '../../../../fixtures/notepad.json');

describe('pantomima MCP server over the mock backend', () => {
  let server: McpServer;
  let client: Client;

  before(async () => {
    server = createServer({ driver: { backend: 'mock', fixture } });
    client = new Client({ name: 'test', version: '0.0.0' });
    const [a, b] = InMemoryTransport.createLinkedPair();
    await Promise.all([server.connect(a), client.connect(b)]);
  });

  after(async () => {
    await client.close();
    await server.close();
  });

  async function call(name: string, args: Record<string, unknown> = {}): Promise<{ text: string; isError: boolean }> {
    const r = (await client.callTool({ name, arguments: args })) as CallToolResult;
    const first = r.content[0];
    return { text: first?.type === 'text' ? first.text : '', isError: r.isError === true };
  }

  it('lists its tools, with read-only hints', async () => {
    const { tools } = await client.listTools();
    const names = tools.map((t) => t.name).sort();
    assert.deepEqual(names, [
      'desktop_click',
      'desktop_close_app',
      'desktop_drag',
      'desktop_fill',
      'desktop_hover',
      'desktop_inspect',
      'desktop_launch',
      'desktop_press',
      'desktop_screenshot',
      'desktop_scroll',
      'desktop_snapshot',
      'desktop_wait_for',
      'desktop_windows',
    ]);
    assert.equal(tools.find((t) => t.name === 'desktop_snapshot')?.annotations?.readOnlyHint, true);
    assert.ok(client.getInstructions()?.includes('desktop_snapshot'));
  });

  it('lists windows with pids', async () => {
    const { text } = await call('desktop_windows');
    assert.match(text, /- window "Untitled - Notepad" \(pid 101\)/);
    assert.match(text, /- dialog "Tip of the day" \(pid 202\) \[hidden\]/);
  });

  it('acts on refs from a snapshot', async () => {
    const snap = await call('desktop_snapshot', { scope: 'app=101' });
    const ref = snap.text.match(/textbox "Text editor" \[ref=(s\d+e\d+)\]/)?.[1];
    assert.ok(ref, snap.text);

    const filled = await call('desktop_fill', { target: ref, text: 'hello' });
    assert.equal(filled.text, 'Filled (route: semantic, effect: confirmed).');

    const info = JSON.parse((await call('desktop_inspect', { target: 'testid=editor' })).text);
    assert.equal(info.value, 'hello');
    assert.equal(info.pid, 101);
  });

  it('makes pointer gestures', async () => {
    for (const [tool, args] of [
      ['desktop_click', { target: 'testid=save', button: 'right' }],
      ['desktop_click', { target: 'testid=save', clickCount: 2 }],
      ['desktop_hover', { target: 'testid=save' }],
      ['desktop_scroll', { target: 'testid=save', deltaY: 3 }],
      ['desktop_drag', { target: 'testid=save', dropTarget: 'testid=editor' }],
    ] as const) {
      const r = await call(tool, args);
      assert.match(r.text, /\(route: foreground_input, effect: unverifiable\)/, `${tool}: ${r.text}`);
    }
  });

  it('reports ambiguous targets with candidates and a hint', async () => {
    const r = await call('desktop_click', { target: 'app=101 >> role=button[name~="save"]' });
    assert.equal(r.isError, true);
    assert.match(r.text, /^strict_mode_violation: /);
    assert.match(r.text, /Candidates:\n- button "Save" \(pid 101\)\n- button "Save As" \(pid 101\)/);
    assert.match(r.text, /Hint: /);
  });

  it('waits for elements that appear later', async () => {
    const r = await call('desktop_wait_for', { target: 'role=dialog[name="Tip of the day"]', timeoutMs: 2000 });
    assert.equal(r.isError, false, r.text);
  });

  it('returns screenshots as PNG images', async () => {
    const r = (await client.callTool({ name: 'desktop_screenshot', arguments: { target: 'testid=save' } })) as CallToolResult;
    assert.equal(r.isError, undefined);
    const [image, caption] = r.content;
    assert.equal(image?.type, 'image');
    if (image?.type !== 'image') return;
    assert.equal(image.mimeType, 'image/png');
    const png = Buffer.from(image.data, 'base64');
    assert.deepEqual([png.readUInt32BE(16), png.readUInt32BE(20)], [80, 24]);
    assert.deepEqual(caption, { type: 'text', text: 'Screenshot of testid=save: 80x24 px, screen area 80x24 at (120, 500).' });

    const win = (await client.callTool({ name: 'desktop_screenshot', arguments: { target: 'app=101', window: true } })) as CallToolResult;
    assert.equal(win.content[0]?.type, 'image');
    const bad = await call('desktop_screenshot', { target: 'testid=save', window: true });
    assert.equal(bad.isError, true);
    assert.match(bad.text, /^invalid_params: /);
  });

  it('turns bare refs into ref selectors only', () => {
    assert.equal(toSelector('s3e12'), 'ref=s3e12');
    assert.equal(toSelector('role=button'), 'role=button');
  });
});
