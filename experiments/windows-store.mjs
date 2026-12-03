// E3 (experiments/README.md): who owns a Store app's window on Windows 11, with another Store app
// already open. Prints one JSON line per run to stdout and writes dogfood-results/e3.jsonl.
// Run on desktop Windows 11 (not the Server runner, which has no Store apps):
//   node experiments/windows-store.mjs
import { execFileSync, spawnSync } from 'node:child_process';
import { appendFileSync, mkdirSync } from 'node:fs';
import { pantomima } from '../scripts/dogfood/harness.mjs';

const RUNS = Number(process.env.RUNS ?? 10);
mkdirSync('dogfood-results', { recursive: true });
const out = 'dogfood-results/e3.jsonl';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const kill = (im) => spawnSync('taskkill', ['/IM', im, '/F'], { stdio: 'ignore' });
function image(pid) {
  try {
    const line = execFileSync('tasklist', ['/FI', `PID eq ${pid}`, '/FO', 'CSV', '/NH'], { encoding: 'utf8' }).trim();
    return line.split('","')[0].replace(/^"/, '') || null;
  } catch { return null; }
}
async function attempt(f) {
  const t = Date.now();
  try { return { ok: true, value: await f(), ms: Date.now() - t }; }
  catch (e) { return { ok: false, error: String(e.message ?? e).slice(0, 300), ms: Date.now() - t }; }
}

const desktop = await pantomima.connect();
for (let run = 0; run < RUNS; run++) {
  kill('CalculatorApp.exe'); kill('notepad.exe'); await sleep(1000);
  const r = { exp: 'E3', run };
  // Another framed Store app first: Notepad on Windows 11.
  const other = await attempt(() => desktop.launch('notepad.exe', { timeout: 15000 }));
  r.other = { ok: other.ok, pid: other.value?.pid, image: other.value && image(other.value.pid), ms: other.ms, error: other.error };
  const calc = await attempt(() => desktop.launch('calc.exe', { timeout: 15000 }));
  r.launch = { ok: calc.ok, pid: calc.value?.pid, image: calc.value && image(calc.value.pid), ms: calc.ms, error: calc.error };
  const all = await attempt(() => desktop.windows());
  r.windows = all.ok ? all.value.map((w) => ({ name: w.name, pid: w.pid, image: image(w.pid) })) : all.error;
  if (calc.ok) {
    const app = calc.value;
    const mine = await attempt(() => app.windows());
    r.app_windows = mine.ok ? mine.value.map((w) => w.name) : mine.error;
    r.app_scope_count = (await attempt(() => desktop.locator(`app=${app.pid}`).count())).value;
    r.app_scope_sees_notepad = (await attempt(() => desktop.locator(`app=${app.pid} >> role=document`).count())).value;
    r.close = await attempt(() => app.close());
    await sleep(2000);
    r.calculator_left_after_close = (await attempt(() => desktop.locator('window="Calculator"').count())).value;
  }
  r.pass = !!(calc.ok && r.launch.image && /calculator/i.test(r.launch.image) && r.close?.ok && r.calculator_left_after_close === 0
    && Array.isArray(r.app_windows) && r.app_windows.every((n) => /calculator/i.test(n)));
  console.log(JSON.stringify(r));
  appendFileSync(out, JSON.stringify(r) + '\n');
}
kill('CalculatorApp.exe'); kill('notepad.exe');
await desktop.close();
