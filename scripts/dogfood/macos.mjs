// Dogfood on macOS (Accessibility): TextEdit, Calculator and Activity Monitor, which
// ship with every Mac, so also with the GitHub-hosted macos-latest image.
import { existsSync, mkdtempSync, readFileSync, readdirSync } from 'node:fs';
import { homedir } from 'node:os';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { Run, inspectStats, median, pantomima, sleep, snapshotStats } from './harness.mjs';

const run = new Run('macos');
const work = mkdtempSync(join(tmpdir(), 'pantomima-dogfood-'));
const bin = (app) => `/System/Applications/${app}.app/Contents/MacOS/${app.split('/').pop()}`;

await run.scenario('cli', async () => {
  await run.step('pantomima doctor', () => run.cli(['doctor']));
  await run.step('pantomima windows', () => run.cli(['windows']));
});

const desktop = await pantomima.connect();

await run.scenario('launch-bundle', async () => {
  // What a Mac user types first: the .app bundle, not the binary inside it.
  const app = await run.step('launch /System/Applications/TextEdit.app', () =>
    desktop.launch('/System/Applications/TextEdit.app', { timeout: 10000 }),
  );
  if (app) await app.close().catch(() => {});
});

await run.scenario('textedit', async () => {
  const app = await run.step('launch', () => desktop.launch(bin('TextEdit')));
  if (!app) return;
  await sleep(1500);
  await run.step('top-level windows', async () => (await app.windows()).map((w) => `${w.role} "${w.name}"`).join(', '));
  // TextEdit opens with an Open panel (iCloud document browser) when it has no document.
  const any = desktop.locator(`app=${app.pid}`).first();
  run.watch(desktop, any);
  await snapshotStats(run, desktop, any, 'textedit-start.tree.yaml');
  await run.step('click New Document if the Open panel is up', async () => {
    const button = desktop.locator(`app=${app.pid} >> role=button[name="New Document"]`);
    if ((await button.count()) === 0) return 'no Open panel';
    return button.first().click();
  });
  await run.step('or press Mod+N for a new document', async () => {
    if ((await desktop.locator(`app=${app.pid} >> role=textbox`).count()) > 0) return 'already have one';
    return desktop.locator(`app=${app.pid}`).first().press('Mod+N');
  });
  const win = desktop.locator(`app=${app.pid} >> nth=0`);
  const editor = desktop.locator(`app=${app.pid} >> role=textbox`).first();
  await run.step('the document has a text area', () => editor.waitFor({ timeout: 5000 }).then(() => 'found'));
  run.watch(desktop, win);
  await snapshotStats(run, desktop, win, 'textedit.tree.yaml');
  await inspectStats(run, desktop, win, 'textedit.inspect.txt');
  await desktop.startRecording({ ignorePids: [process.pid] }).catch((e) => run.note(`could not start recording: ${e.message}`));
  await run.step('fill the text area', () => editor.fill('Hello from Pantomima\nline two'));
  await run.step('read the text back', () => editor.inputValue(), {
    expect: (v) => (v?.includes('Hello from Pantomima') ? undefined : `got ${JSON.stringify(v)}`),
  });
  await run.step('type with keys (Mod+Down, then Enter)', async () => {
    await editor.press('Mod+Down');
    await editor.press('Enter');
    return editor.inputValue();
  });
  await run.step('open the Format menu from the app scope', () =>
    desktop.locator(`app=${app.pid} >> role=menubar >> role=menuitem[name="Format"]`).first().click({ timeout: 2000 }),
  );
  await run.step('menu bars on the desktop', async () => {
    const n = await desktop.getByRole('menubar').count();
    const pids = [];
    for (let i = 0; i < n; i++) pids.push((await desktop.getByRole('menubar').nth(i).info()).pid);
    return `${n} menubars, pids ${pids.join(', ')}`;
  });
  // The menu opened above is still open: a second click on Format would close it.
  await run.step('find the Format menu with role=menubar[pid=...]', async () => {
    const format = await desktop.locator(`role=menubar[pid=${app.pid}] >> role=menuitem[name="Format"]`).first().info();
    return `expanded: ${format.states.expanded}`;
  });
  await run.step('click Make Plain Text', () => desktop.getByRole('menuitem', { name: 'Make Plain Text' }).first().click());
  await run.step('the Make Plain Text confirmation (if any) is accepted', async () => {
    const ok = desktop.locator(`app=${app.pid} >> role=button[name="OK"]`);
    if ((await ok.count()) === 0) return 'no confirmation';
    return ok.first().click();
  });
  await run.step('right-click the text area', () => editor.click({ button: 'right' }));
  await run.step('the context menu shows Paste', () =>
    desktop.getByRole('menuitem', { name: 'Paste', exact: true }).first().waitFor({ timeout: 3000 }).then(() => 'seen'),
  );
  await run.step('close the context menu with Escape', () => editor.press('Escape'));
  await run.step('press Mod+S to save', () => editor.press('Mod+S'));
  const file = join(work, 'note.txt');
  await sleep(1500);
  const fields = await run.step('text fields after Mod+S', async () => {
    const all = desktop.locator(`app=${app.pid} >> role=textbox`);
    const n = await all.count();
    const out = [];
    for (let i = 0; i < n; i++) {
      const info = await all.nth(i).info();
      out.push({ i, name: info.name, value: (info.value ?? '').slice(0, 30), native: info.nativeRole, testId: info.testId });
    }
    return out;
  });
  const nameIndex = fields?.find((f) => f.value === 'Untitled' || /save as/i.test(f.name))?.i;
  const sheet = desktop.locator(`app=${app.pid} >> role=textbox`).nth(nameIndex ?? 99);
  await run.step('the save sheet has a name field', () => sheet.waitFor({ timeout: 5000 }).then(() => `field ${nameIndex}`));
  await run.step('type the name', () => sheet.fill('note'));
  await run.step('go to the folder with Mod+Shift+G', async () => {
    const boxes = desktop.locator(`app=${app.pid} >> role=textbox`);
    const before = await boxes.count();
    await sheet.press('Mod+Shift+G');
    // The Go to folder field is new; the save sheet's search field is not it.
    let go;
    for (let i = 0; i < 20 && !go; i++) {
      await sleep(250);
      const n = await boxes.count();
      for (let j = n - 1; j >= 0 && n > before; j--) {
        const info = await boxes.nth(j).info();
        if (info.testId !== '_SC_SEARCH_FIELD' && j !== nameIndex) { go = boxes.nth(j); break; }
      }
    }
    if (!go) throw new Error(`no Go to folder field: ${before} text fields before Mod+Shift+G, ${await boxes.count()} after`);
    await go.fill(work);
    await go.press('Enter');
    return 'typed folder';
  });
  await run.step('the save sheet after Go to folder', async () => {
    const snap = await desktop.snapshot({ scope: desktop.locator(`app=${app.pid}`).first() });
    run.save('textedit-save-sheet.tree.yaml', snap.text);
    return snap.text.split('\n').filter((l) => /textbox|button "Save"|sheet|dialog/.test(l)).slice(0, 12).join(' | ');
  });
  await run.step('press Enter to save', () => sheet.press('Enter'));
  await run.step('click Save if Enter did not save', async () => {
    for (let i = 0; i < 8 && !existsSync(file); i++) await sleep(250);
    if (existsSync(file)) return 'saved by Enter';
    const save = desktop.locator(`app=${app.pid} >> role=button[name="Save"]`).first();
    await save.click({ timeout: 2000 });
    return 'clicked Save';
  }, { warnIf: (v) => (v === 'clicked Save' ? 'Enter in the save sheet did not save' : undefined) });
  await run.step('the file is on disk', async () => {
    for (let i = 0; i < 20 && !existsSync(file); i++) await sleep(250);
    if (!existsSync(file)) {
      const look = (d) => { try { return readdirSync(d).filter((f) => /^note|^Untitled/.test(f)).join(', ') || 'none'; } catch (e) { return e.code; } };
      throw new Error(`no ${file}; in the folder: ${look(work)}; in Documents: ${look(join(homedir(), 'Documents'))}; on the Desktop: ${look(join(homedir(), 'Desktop'))}`);
    }
    return readFileSync(file, 'utf8');
  }, { expect: (v) => (v?.startsWith('Hello from Pantomima') ? undefined : `got ${JSON.stringify(v)}`) });
  await run.step('the recorder saw our actions', async () => {
    const actions = await desktop.recordedActions();
    await desktop.stopRecording();
    run.save('textedit.recorded.json', JSON.stringify(actions, null, 2));
    return `${actions.length} actions: ${actions.map((a) => `${a.action} ${a.selector}`).join('; ')}`;
  });
  await run.step('window screenshot', async () => run.save('textedit.png', await win.windowScreenshot()));
  await run.step('close', () => app.close());
});

await run.scenario('calculator', async () => {
  const app = await run.step('launch', () => desktop.launch(bin('Calculator')));
  if (!app) return;
  const win = app.window();
  run.watch(desktop, win);
  await sleep(1000);
  await snapshotStats(run, desktop, win, 'calculator.tree.yaml');
  await inspectStats(run, desktop, win, 'calculator.inspect.txt');
  // Calculator's buttons are named by what they do (Multiply, Equals) in recent macOS.
  const press = async (...names) => {
    for (const n of names) {
      const b = win.getByRole('button', { name: n, exact: true });
      if ((await b.count()) === 1) return b.click();
    }
    throw new Error(`no button named any of ${names.join(', ')}`);
  };
  await run.step('click 7', () => press('7', 'seven'));
  await run.step('click ×', () => press('multiply', 'Multiply', '×'));
  await run.step('click 6', () => press('6', 'six'));
  await run.step('click =', () => press('equals', 'Equals', '='));
  await run.step('the display shows 42', () => win.getByText('42').first().waitFor({ timeout: 3000 }).then(() => 'found'));
  await run.step('type 1+1= with keys', async () => {
    for (const k of ['Escape', '1', '+', '1', '=']) await win.press(k);
    await win.getByText('2', { exact: true }).first().waitFor({ timeout: 3000 });
    return 'found 2';
  });
  await run.step('median click time (5 clicks on 1)', () => median(5, () => press('1', 'one')));
  await run.step('window screenshot', async () => run.save('calculator.png', await app.screenshot()));
  await run.step('close', () => app.close());
});

await run.scenario('activity-monitor', async () => {
  const app = await run.step('launch', () => desktop.launch(bin('Utilities/Activity Monitor'), { timeout: 30000 }));
  if (!app) return;
  const win = desktop.locator(`app=${app.pid} >> nth=0`);
  run.watch(desktop, win);
  await sleep(2000);
  await run.step('snapshot the window (process table)', async () => {
    const snap = await desktop.snapshot({ scope: win });
    run.save('activity-monitor.tree.yaml', snap.text);
    return `${snap.text.split('\n').length} lines`;
  });
  await run.step('snapshot again, with depth 6', async () => {
    const snap = await desktop.snapshot({ scope: win, depth: 6 });
    run.save('activity-monitor.tree.yaml', snap.text);
    return `${snap.text.split('\n').length} lines`;
  });
  // The process table is an outline: its rows are tree items.
  await run.step('count rows', async () => `${await win.getByRole('row').count()} rows, ${await win.getByRole('treeitem').count()} tree items`);
  await run.step('what the app exposes', async () => {
    const out = [];
    for (const role of ['window', 'toolbar', 'textbox', 'button', 'group']) {
      out.push(`${role}: ${await desktop.locator(`app=${app.pid} >> role=${role}`).count()}`);
    }
    const i = await desktop.inspect({ scope: win });
    const counts = {};
    for (const e of i.elements) counts[`${e.info.role}<${e.info.nativeRole}>`] = (counts[`${e.info.role}<${e.info.nativeRole}>`] ?? 0) + 1;
    run.save('activity-monitor.roles.json', JSON.stringify(counts, null, 2));
    const rows = Object.entries(counts).filter(([k]) => /row|cell|text|search|field|toolbar/i.test(k));
    run.note(`roles: ${rows.map(([k, n]) => `${k} ${n}`).join(', ')}`);
    out.push(`${i.elements.length} elements`);
    return out.join('; ');
  });
  // Search for Activity Monitor itself: it is always running, unlike Finder on a CI runner.
  const target = 'Activity Monitor';
  await run.step('search for Activity Monitor', async () => {
    // The toolbar may show search as a button until it is clicked.
    if ((await win.getByRole('textbox').count()) === 0) {
      const button = win.getByRole('button', { name: 'Search', exact: false }).first();
      if (await button.count()) await button.click();
    }
    const search = win.getByRole('textbox').first();
    await search.fill(target);
    await search.press('Enter');
    await sleep(1000);
    return `field holds ${JSON.stringify(await search.inputValue())}, ${await win.getByRole('treeitem').count()} tree items`;
  });
  const row = win.getByText(target, { exact: true }).first();
  await run.step('the Activity Monitor row shows up', async () => {
    try {
      await row.waitFor({ timeout: 5000 });
      return 'found';
    } catch (e) {
      const items = win.getByRole('treeitem');
      const names = [];
      for (let i = 0; i < Math.min(8, await items.count()); i++) names.push((await items.nth(i).info()).name);
      throw new Error(`${e.message}; first rows: ${names.join(' | ')}`);
    }
  });
  await run.step('click the Activity Monitor row', () => row.click());
  await run.step('switch to the Memory tab', () => win.getByRole('radio', { name: 'Memory' }).first().click()
    .catch(() => win.getByRole('button', { name: 'Memory' }).first().click()));
  await run.step('window screenshot', async () => run.save('activity-monitor.png', await win.windowScreenshot()));
  await run.step('close', () => app.close());
});

await desktop.close();
run.finish();
