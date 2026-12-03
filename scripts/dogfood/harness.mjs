// A small harness for dogfooding Pantomima on real third-party apps.
//
// Every step is timed and recorded, a failing step never stops the run, and the
// results go to dogfood-results/<platform>/ (report.json, report.md, snapshots and
// screenshots) and to the GitHub job summary. The point is to learn what breaks and
// how it feels, not to gate merges, so the process exits 0 unless the harness itself
// crashes (pass --strict to fail on any failed step).
import { spawn } from 'node:child_process';
import { appendFileSync, closeSync, existsSync, mkdirSync, openSync, readSync, statSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
export const repoRoot = resolve(here, '..', '..');
const client = join(repoRoot, 'packages', 'pantomima', 'dist', 'src', 'index.js');
export const { pantomima, PantomimaError } = await import(new URL(`file://${client.replace(/\\/g, '/')}`).href);
const cliMain = join(repoRoot, 'packages', 'cli', 'dist', 'src', 'main.js');

export const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

function describe(value) {
  if (value === undefined || value === null) return '';
  if (Buffer.isBuffer(value)) return `${value.length} bytes`;
  if (typeof value === 'object' && 'route' in value && 'effect' in value) return `${value.route}, ${value.effect}`;
  if (typeof value === 'string') return value.length > 160 ? `${value.slice(0, 157)}...` : value;
  if (typeof value === 'number' || typeof value === 'boolean') return String(value);
  const s = JSON.stringify(value);
  return s.length > 160 ? `${s.slice(0, 157)}...` : s;
}

export class Run {
  constructor(platform) {
    this.platform = platform;
    this.dir = resolve(repoRoot, 'dogfood-results', platform);
    mkdirSync(this.dir, { recursive: true });
    this.results = [];
    this.notes = [];
    this.app = '';
    /** Called after a failed step to save what the app looked like. */
    this.onFailure = undefined;
    this.started = Date.now();
    // Every driver this run starts writes a line per request: time in the driver and in each
    // backend method. Each step gets the lines written while it ran (see `traceSince`).
    this.trace = process.env.PANTOMIMA_TRACE || join(this.dir, 'trace.jsonl');
    if (!process.env.PANTOMIMA_TRACE) {
      writeFileSync(this.trace, '');
      process.env.PANTOMIMA_TRACE = this.trace;
    }
  }

  traceSize() {
    try {
      return statSync(this.trace).size;
    } catch {
      return 0;
    }
  }

  /** Sum of the driver's trace lines since byte `from`: requests, time in the driver, per backend method. */
  traceSince(from) {
    if (!existsSync(this.trace)) return undefined;
    const size = this.traceSize();
    if (size <= from) return undefined;
    const buf = Buffer.alloc(size - from);
    const fd = openSync(this.trace, 'r');
    try {
      readSync(fd, buf, 0, buf.length, from);
    } finally {
      closeSync(fd);
    }
    const sum = { requests: 0, driverMs: 0, otherMs: 0, backend: {} };
    for (const line of buf.toString('utf8').split('\n')) {
      let t;
      try {
        t = JSON.parse(line);
      } catch {
        continue;
      }
      sum.requests++;
      sum.driverMs += t.ms;
      sum.otherMs += t.otherMs;
      for (const [name, b] of Object.entries(t.backend ?? {})) {
        const s = (sum.backend[name] ??= { calls: 0, ms: 0, nodes: 0 });
        s.calls += b.calls;
        s.ms += b.ms;
        s.nodes += b.nodes;
      }
    }
    const r = (n) => Math.round(n);
    sum.driverMs = r(sum.driverMs);
    sum.otherMs = r(sum.otherMs);
    for (const b of Object.values(sum.backend)) b.ms = r(b.ms);
    return sum;
  }

  /** Run one step. Returns its value, or undefined when it failed. */
  async step(name, fn, { expect, warnIf } = {}) {
    const traced = this.traceSize();
    const t0 = performance.now();
    let entry;
    let value;
    try {
      value = await fn();
      const ms = Math.round(performance.now() - t0);
      entry = { app: this.app, name, ok: true, ms, detail: describe(value) };
      if (expect) {
        const problem = expect(value);
        if (problem) Object.assign(entry, { ok: false, error: `unexpected result: ${problem}` });
      }
      const warning = warnIf?.(value) ?? (value?.effect === 'suspected_noop' ? 'the driver suspects the action did nothing' : undefined);
      if (entry.ok && warning) entry.warning = warning;
    } catch (e) {
      const ms = Math.round(performance.now() - t0);
      entry = { app: this.app, name, ok: false, ms, error: e?.message ?? String(e) };
      if (e?.data) {
        entry.kind = e.data.kind;
        if (e.data.hint) entry.hint = e.data.hint;
        if (e.data.candidates) entry.candidates = e.data.candidates.slice(0, 5).map((c) => `${c.role} "${c.name}"`);
      }
      value = undefined;
    }
    const trace = this.traceSince(traced);
    if (trace) entry.trace = trace;
    this.results.push(entry);
    const mark = entry.ok ? (entry.warning ? 'WARN' : 'ok  ') : 'FAIL';
    console.log(`${mark} [${this.app}] ${name} (${entry.ms} ms)${entry.ok ? ` ${entry.detail}` : `\n     ${entry.error}`}`);
    if (!entry.ok && this.onFailure) {
      const tag = `${this.app}-${this.results.length}`.replace(/[^\w.-]+/g, '_');
      await this.onFailure(tag).catch((e) => console.log(`     (could not save failure artifacts: ${e.message})`));
    }
    return value;
  }

  /** Record an observation that is not a pass or a fail. */
  note(text) {
    this.notes.push({ app: this.app, text });
    console.log(`note [${this.app}] ${text}`);
  }

  save(name, data) {
    const path = join(this.dir, name.replace(/[^\w.-]+/g, '_'));
    writeFileSync(path, data);
    return path;
  }

  /** One app's scenario. A crash inside it is recorded and the next app still runs. */
  async scenario(app, fn) {
    this.app = app;
    this.onFailure = undefined;
    this.printed = 0;
    console.log(`\n=== ${app} ===`);
    try {
      await fn();
    } catch (e) {
      this.results.push({ app, name: 'scenario crashed', ok: false, ms: 0, error: e?.stack ?? String(e) });
      console.log(`FAIL [${app}] scenario crashed: ${e?.stack ?? e}`);
    }
  }

  /** Save the tree and a screenshot of `scope` (a Locator) when a step fails. */
  watch(desktop, scope) {
    this.onFailure = async (tag) => {
      const snap = await desktop.snapshot({ scope }).catch((e) => ({ text: `snapshot failed: ${e.message}` }));
      this.save(`${tag}.tree.yaml`, snap.text);
      const png = await scope.windowScreenshot({ timeout: 2000 }).catch(() => undefined);
      if (png) this.save(`${tag}.png`, png);
      // Popups, menus and dialogs are often top-level windows of their own.
      const all = await desktop.snapshot({ depth: 12 }).catch((e) => ({ text: `snapshot failed: ${e.message}` }));
      this.save(`${tag}.desktop.yaml`, all.text);
      // Artifacts are not always reachable, so CI logs carry the trees too.
      this.printed = (this.printed ?? 0) + 1;
      if (process.env.CI && this.printed <= 3) {
        console.log(`::group::${tag}: tree of the scope`);
        console.log(snap.text.split('\n').slice(0, 120).join('\n'));
        console.log('::endgroup::');
        console.log(`::group::${tag}: desktop`);
        console.log(all.text.split('\n').slice(0, 200).join('\n'));
        console.log('::endgroup::');
      }
    };
  }

  /** Run the pantomima CLI and return its stdout. Throws on a non-zero exit. */
  cli(args, { timeout = 60000, env } = {}) {
    return new Promise((resolvePromise, reject) => {
      const child = spawn(process.execPath, [cliMain, ...args], { env: { ...process.env, ...env } });
      let out = '';
      let err = '';
      child.stdout.on('data', (d) => (out += d));
      child.stderr.on('data', (d) => (err += d));
      const timer = setTimeout(() => child.kill(), timeout);
      child.on('close', (code) => {
        clearTimeout(timer);
        if (code === 0) resolvePromise(out.trimEnd());
        else reject(new Error(`pantomima ${args.join(' ')} exited ${code}: ${(err || out).trim().slice(0, 600)}`));
      });
    });
  }

  finish({ strict = process.argv.includes('--strict') } = {}) {
    const failed = this.results.filter((r) => !r.ok);
    const warned = this.results.filter((r) => r.ok && r.warning);
    const total = this.results.length;
    const seconds = Math.round((Date.now() - this.started) / 1000);
    const esc = (s) => String(s ?? '').replace(/\|/g, '\\|').replace(/\n/g, ' ');
    const lines = [
      `## Dogfood on ${this.platform}`,
      '',
      `${total - failed.length} of ${total} steps passed, ${warned.length} with warnings, in ${seconds} s.`,
      '',
      '| App | Step | Result | ms | Detail |',
      '| --- | --- | --- | ---: | --- |',
      ...this.results.map(
        (r) =>
          `| ${esc(r.app)} | ${esc(r.name)} | ${r.ok ? (r.warning ? 'warn' : 'ok') : '**FAIL**'} | ${r.ms} | ${esc(
            r.ok ? [r.detail, r.warning].filter(Boolean).join(' · ') : [r.kind, r.error, r.hint].filter(Boolean).join(' · '),
          ).slice(0, 300)} |`,
      ),
    ];
    const slow = this.results.filter((r) => r.trace && r.ms >= 300);
    if (slow.length) {
      lines.push('', '### Where the time went (steps of 300 ms or more)', '',
        'Client is the step time outside the driver (the test, Node, the pipe); other is driver time outside the backend (engine polling and waits).', '',
        '| App | Step | ms | requests | client | other | backend (calls, ms, nodes) |', '| --- | --- | ---: | ---: | ---: | ---: | --- |');
      for (const r of slow) {
        const t = r.trace;
        const backend = Object.entries(t.backend).sort((a, b) => b[1].ms - a[1].ms)
          .map(([n, b]) => `${n} ${b.calls}× ${b.ms} ms${b.nodes ? ` ${b.nodes} nodes` : ''}`).join(', ');
        lines.push(`| ${esc(r.app)} | ${esc(r.name)} | ${r.ms} | ${t.requests} | ${Math.max(0, r.ms - t.driverMs)} | ${t.otherMs} | ${esc(backend)} |`);
      }
    }
    // CI artifacts are not always reachable, so the log carries the breakdown too.
    const where = lines.indexOf('### Where the time went (steps of 300 ms or more)');
    if (where >= 0) console.log(`\n${lines.slice(where).join('\n')}`);
    if (this.notes.length) lines.push('', '### Notes', '', ...this.notes.map((n) => `- **${n.app}**: ${n.text}`));
    const md = `${lines.join('\n')}\n`;
    this.save('report.md', md);
    this.save('report.json', JSON.stringify({ platform: this.platform, seconds, results: this.results, notes: this.notes }, null, 2));
    if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY, md);
    console.log(`\n${total - failed.length}/${total} steps passed, ${warned.length} warnings, ${seconds} s`);
    process.exitCode = strict && failed.length ? 1 : 0;
  }
}

/** Snapshot `scope`, save it, and report how big and how slow it was. */
export async function snapshotStats(run, desktop, scope, file) {
  return run.step('snapshot the window', async () => {
    const snap = await desktop.snapshot({ scope });
    run.save(file, snap.text);
    const lines = snap.text.split('\n').filter(Boolean);
    const unknown = lines.filter((l) => /^\s*- unknown\b/.test(l)).length;
    return `${lines.length} elements, ${unknown} with role unknown`;
  });
}

/** Inspect `scope` and check that every suggested selector finds exactly one element. */
export async function inspectStats(run, desktop, scope, file, { verify = 25 } = {}) {
  const inspection = await run.step('inspect the window', async () => {
    const i = await desktop.inspect({ scope });
    run.save(file, i.text);
    return i;
  });
  if (!inspection) return;
  const unknown = {};
  for (const e of inspection.elements) {
    if (e.info.role === 'unknown') unknown[e.info.nativeRole ?? '?'] = (unknown[e.info.nativeRole ?? '?'] ?? 0) + 1;
  }
  if (Object.keys(unknown).length) {
    run.note(`native roles mapped to \`unknown\`: ${Object.entries(unknown).map(([r, n]) => `${r} (${n})`).join(', ')}`);
  }
  const withSelector = inspection.elements.filter((e) => e.selector);
  // Spread the checks over the whole tree, not just the top of it.
  const step = Math.max(1, Math.floor(withSelector.length / verify));
  const sample = withSelector.filter((_, i) => i % step === 0).slice(0, verify);
  await run.step(`inspect selectors are unique (${sample.length} of ${withSelector.length} checked)`, async () => {
    const bad = [];
    for (const e of sample) {
      const n = await desktop.locator(e.selector).count();
      if (n !== 1) bad.push(`${e.selector} -> ${n}`);
    }
    if (bad.length) throw new Error(`${bad.length} selectors are not unique: ${bad.slice(0, 5).join('; ')}`);
    return `${inspection.elements.length} elements, ${withSelector.length} with selectors`;
  });
}

/** Time `fn` a few times and return the median in ms, for the perf rows of a report. */
export async function median(times, fn) {
  const samples = [];
  for (let i = 0; i < times; i++) {
    const t0 = performance.now();
    await fn();
    samples.push(performance.now() - t0);
  }
  samples.sort((a, b) => a - b);
  return Math.round(samples[Math.floor(samples.length / 2)]);
}
