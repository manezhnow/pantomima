// Dogfood on Linux (AT-SPI over X11): GNOME Calculator (GTK 4), Mousepad (GTK 3) and
// zenity dialogs, one of them a 1500-row list. Run inside scripts/with-linux-desktop.sh.
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { Run, inspectStats, median, pantomima, sleep, snapshotStats } from './harness.mjs';

const run = new Run('linux');
const work = mkdtempSync(join(tmpdir(), 'pantomima-dogfood-'));

// A bare Xvfb has no window manager, so nothing gives windows focus the way a real
// desktop does. Run openbox when it is installed (PANTOMIMA_DOGFOOD_WM=none to skip).
let wm;
if (process.env.PANTOMIMA_DOGFOOD_WM !== 'none' && spawnSync('which', ['openbox']).status === 0) {
  wm = spawn('openbox', [], { stdio: 'ignore' });
  await sleep(1000);
}
run.app = 'setup';
run.note(wm ? 'window manager: openbox' : 'no window manager (bare Xvfb)');

await run.scenario('cli', async () => {
  await run.step('pantomima doctor', () => run.cli(['doctor']));
  await run.step('pantomima windows', () => run.cli(['windows']));
});

const desktop = await pantomima.connect();

await run.scenario('gnome-calculator', async () => {
  const app = await run.step('launch', () => desktop.launch('gnome-calculator'), {
    expect: (a) => (a ? undefined : 'no app'),
    warnIf: (a) => (a.launchWindow?.role !== 'window' ? `first window has role ${a.launchWindow?.role}` : undefined),
  });
  if (!app) return;
  const win = app.window();
  run.watch(desktop, win);
  await sleep(500);
  await snapshotStats(run, desktop, win, 'calculator.tree.yaml');
  for (const key of ['7', '×', '6', '=']) {
    await run.step(`click button ${key}`, () => win.getByRole('button', { name: key, exact: true }).click());
  }
  await run.step('the result 42 is shown', async () => {
    await win.getByText('42', { exact: true }).first().waitFor({ timeout: 3000 });
    return 'found';
  });
  await run.step('press a key on the window itself', () => win.press('Escape'));
  await run.step('type 1+1 with keys on a button and press Enter', async () => {
    const focus = win.getByRole('button', { name: 'C', exact: true });
    await focus.click();
    for (const k of ['1', '+', '1', 'Enter']) await focus.press(k);
    await win.getByText('1+1', { exact: true }).first().waitFor({ timeout: 3000 });
    return 'found 1+1 in the history';
  });
  await run.step('switch to Advanced mode through the mode menu', async () => {
    await win.getByRole('button', { name: 'Basic', exact: true }).first().click();
    const advanced = desktop.getByRole('menuitem', { name: 'Advanced', exact: true }).first();
    await advanced.click();
    await win.getByRole('button', { name: 'sin', exact: true }).waitFor({ timeout: 3000 });
    return 'sin button appeared';
  });
  await run.step('median click time over 5 clicks', () => median(5, () => win.getByRole('button', { name: '1', exact: true }).click()));
  await run.step('window screenshot', async () => run.save('calculator.png', await app.screenshot()));
  await inspectStats(run, desktop, win, 'calculator.inspect.txt');
  await run.step('pantomima snapshot via the CLI', () => run.cli(['snapshot', '--scope', `app=${app.pid}`, '--depth', '6']));
  await run.step('close', () => app.close());
});

await run.scenario('mousepad', async () => {
  const file = join(work, 'note.txt');
  const app = await run.step('launch', () => desktop.launch('mousepad', {
      args: ['--disable-server'],
      // A fresh profile, so no session-restore question from an earlier run.
      env: { XDG_CONFIG_HOME: join(work, 'config'), XDG_DATA_HOME: join(work, 'data') },
    }));
  if (!app) return;
  const win = app.window();
  run.watch(desktop, win);
  await sleep(500);
  await snapshotStats(run, desktop, win, 'mousepad.tree.yaml');
  const editor = win.getByRole('textbox').first();
  await desktop.startRecording({ ignorePids: [process.pid] }).catch((e) => run.note(`could not start recording: ${e.message}`));
  await run.step('fill the editor', () => editor.fill('Hello from Pantomima\nline two'));
  await run.step('read the text back', () => editor.inputValue(), {
    expect: (v) => (v?.includes('Hello from Pantomima') ? undefined : `got ${JSON.stringify(v)}`),
  });
  // Keyboard first: a semantic click on a menu item that opens a modal dialog is tried last,
  // since it can leave the app unreachable.
  await run.step('press Mod+Shift+S for Save As', () => editor.press('Mod+Shift+S'));
  const dialog = desktop.locator('window~="Save As"');
  await run.step('the Save As dialog opens', () => dialog.waitFor({ timeout: 5000 }).then(() => 'open'));
  await run.step('type the file name', () => dialog.getByRole('textbox').first().fill(file));
  await run.step('press Enter to save', () => dialog.getByRole('textbox').first().press('Enter'));
  await run.step('the file is on disk', async () => {
    for (let i = 0; i < 20 && !existsSync(file); i++) await sleep(250);
    if (!existsSync(file)) {
      // Which window had the keyboard when Enter went out.
      const xprop = (args) => spawnSync('xprop', args, { encoding: 'utf8' }).stdout?.trim() ?? 'no xprop';
      const active = xprop(['-root', '_NET_ACTIVE_WINDOW']);
      const id = active.match(/0x[0-9a-f]+/)?.[0];
      throw new Error(`${file} was not saved; ${active}${id ? `, ${xprop(['-id', id, '_NET_WM_NAME'])}` : ''}`);
    }
    return readFileSync(file, 'utf8');
  }, { expect: (v) => (v?.startsWith('Hello from Pantomima') ? undefined : `got ${JSON.stringify(v)}`) });
  await run.step('title shows the file name', () => app.window().name(), {
    expect: (t) => (t?.includes('note.txt') ? undefined : `title is ${JSON.stringify(t)}`),
  });
  await run.step('select all with Mod+A then type over it with fill', async () => {
    await editor.press('Mod+A');
    await editor.fill('replaced');
    return editor.inputValue();
  });
  await run.step('scroll the editor', () => editor.scroll({ deltaY: 3 }));
  await run.step('hover the editor', () => editor.hover());
  await run.step('codegen (in-process recorder) saw our actions', async () => {
    const actions = await desktop.recordedActions();
    await desktop.stopRecording();
    run.save('mousepad.recorded.json', JSON.stringify(actions, null, 2));
    return `${actions.length} actions: ${actions.map((a) => `${a.action} ${a.selector}`).join('; ')}`;
  });
  await run.step('right-click the editor opens a context menu', async () => {
    await editor.click({ button: 'right' });
    // The Edit menu's own Paste item is in the tree too, hidden: look for a visible one.
    const items = desktop.getByRole('menuitem', { name: 'Paste', exact: false });
    for (let i = 0; i < 30; i++) {
      for (let j = 0; j < (await items.count()); j++) {
        if (await items.nth(j).isVisible()) {
          // The open menu holds the keyboard: send Escape from inside it.
          await items.nth(j).press('Escape');
          return 'menu seen';
        }
      }
      await sleep(100);
    }
    throw new Error(`no visible Paste item among ${await items.count()}`);
  });
  // Menus last: an open GTK 3 menu holds the keyboard, which the steps above need.
  await run.step('open the File menu', () => win.getByRole('menuitem', { name: 'File', exact: true }).click());
  await run.step('the open menu is a top-level window', async () => {
    const windows = await desktop.windows();
    return windows.map((w) => `${w.role} "${w.name}"`).join(', ');
  }, { warnIf: (v) => (v.includes('menu') ? undefined : 'windows() does not list the open menu') });
  await run.step('the Save As item is found from the desktop', () => desktop.getByRole('menuitem', { name: 'Save As' }).first().info().then((i) => i.name));
  const saveAs = desktop.getByRole('menuitem', { name: 'Save As' }).first();
  await run.step('close the menu with Escape on the open item', async () => {
    await saveAs.press('Escape', { timeout: 2000 });
    await saveAs.waitFor({ state: 'hidden', timeout: 2000 });
    return 'menu closed';
  });
  await run.step('close the menu by clicking File again', async () => {
    const file = win.getByRole('menuitem', { name: 'File', exact: true });
    if (!(await saveAs.isVisible())) {
      await file.click();
      await saveAs.waitFor({ timeout: 2000 });
    }
    await file.click();
    await saveAs.waitFor({ state: 'hidden', timeout: 2000 });
    return 'menu closed';
  });
  await run.step('File > Save As... with semantic clicks', async () => {
    await win.getByRole('menuitem', { name: 'File', exact: true }).click();
    await desktop.getByRole('menuitem', { name: 'Save As' }).first().click();
    await dialog.waitFor({ timeout: 5000 });
    return 'dialog open';
  });
  await run.step('the app still answers after the menu click', async () => {
    const windows = await desktop.windows();
    return windows.map((w) => `${w.role} "${w.name}"`).join(', ') || 'no windows';
  }, { expect: (v) => (v.includes('Mousepad') ? undefined : `windows(): ${v}`) });
  await run.step('cancel the dialog', () => dialog.getByRole('button', { name: 'Cancel', exact: true }).click());
  await run.step('close', () => app.close());
});

await run.scenario('codegen-cli', async () => {
  // A person's view: `pantomima codegen` runs in a terminal while someone uses an app.
  // Here a second driver plays the person, with pointer clicks the recorder can see.
  const app = await run.step('launch gnome-calculator', () => desktop.launch('gnome-calculator'));
  if (!app) return;
  const win = app.window();
  const out = join(run.dir, 'codegen.recorded.test.ts');
  const recording = run.cli(['codegen', '--no-session', '--duration', '9000', '-o', out], { timeout: 30000 });
  await sleep(2500);
  for (const key of ['4', '+', '5', '=']) {
    await run.step(`pointer-click ${key} while codegen records`, () =>
      win.getByRole('button', { name: key, exact: true }).click({ clickCount: 1, button: 'left' }).then(() =>
        // a double press of the same thing would be odd; a hover keeps the pointer there
        win.getByRole('button', { name: key, exact: true }).hover(),
      ),
    );
  }
  await run.step('codegen wrote a test', async () => {
    const msg = await recording;
    const code = readFileSync(out, 'utf8');
    return `${msg} · ${code.split('\n').filter((l) => l.includes('await')).length} await lines`;
  });
  await run.step('close', () => app.close());
});

await run.scenario('gtk4-bounds', async () => {
  // GTK 4 apps (zenity 4, GNOME Calculator) report element extents relative to
  // their window, so pointer input and screenshots land in the wrong place under
  // a window manager that does not put the window at 0,0.
  const app = await run.step('launch zenity --info', () => desktop.launch('zenity', { args: ['--info', '--title=Bounds', '--text=hello'] }));
  if (!app) return;
  const win = app.window();
  const w = await run.step('window bounds', () => win.info().then((i) => i.bounds));
  const b = await run.step('OK button bounds', () => win.getByRole('button', { name: 'OK', exact: true }).info().then((i) => i.bounds));
  await run.step('the OK button lies inside its window, not at its origin', async () => {
    if (!w || !b) throw new Error('no bounds');
    if (b.x === w.x && b.y === w.y) throw new Error(`button at ${b.x},${b.y} is at the window origin ${w.x},${w.y}`);
    return 'ok';
  });
  await run.step('pointer double-click OK closes the dialog', async () => {
    await win.getByRole('button', { name: 'OK', exact: true }).dblclick();
    await win.waitFor({ state: 'detached', timeout: 3000 });
    return 'closed';
  });
  await app.close().catch(() => {});
});

await run.scenario('zenity-big-list', async () => {
  const rows = Array.from({ length: 1500 }, (_, i) => `item ${i + 1}`);
  const app = await run.step('launch a 1500-row list', () =>
    desktop.launch('zenity', { args: ['--list', '--title=Big list', '--column=Name', ...rows], timeout: 30000 }),
  );
  if (!app) return;
  const win = desktop.locator('window~="Big list"');
  run.watch(desktop, win);
  await sleep(1000);
  await snapshotStats(run, desktop, win, 'zenity-list.tree.yaml');
  await run.step('count visible rows', () => win.getByText('item', { exact: false }).count());
  await run.step('click item 3 (on screen)', () => win.getByText('item 3', { exact: true }).first().click());
  // A GTK 4 list view creates rows only around what is shown, so row 750 is not in the
  // tree until it is scrolled to (docs/protocol.md). GTK 3 tree views have every row.
  await run.step('click item 750 (off screen) without scrolling', async () => {
    try {
      const r = await win.getByText('item 750', { exact: true }).first().click({ timeout: 2000 });
      return `${r.route}, ${r.effect}`;
    } catch (e) {
      if (/no element matches/.test(e.message)) return 'not in the tree: the list is virtualized';
      throw e;
    }
  }, { warnIf: (v) => (v?.startsWith('not in the tree') ? 'virtualized rows cannot be found before they are scrolled to' : undefined) });
  await run.step('scroll until item 750 shows, then click it', async () => {
    const list = win.getByRole('list').first();
    const t0 = performance.now();
    // 0.7 to 1 row per notch in GTK 4, three in GTK 3: steps of 10 never skip past the
    // 13 to 16 rows on screen.
    for (let notches = 0; notches < 1500; notches += 10) {
      if ((await win.getByText('item 750', { exact: true }).count()) > 0) {
        const r = await win.getByText('item 750', { exact: true }).first().click();
        return `after ${notches} notches and ${Math.round(performance.now() - t0)} ms: ${r.route}, ${r.effect}`;
      }
      await list.scroll({ deltaY: 10 });
    }
    throw new Error('item 750 never showed up');
  });
  await run.step('median click on a visible row (5 clicks)', () => median(5, () => win.getByText('item 750', { exact: true }).first().click()));
  // The text sits in a cell in a row; the row carries the selection.
  await run.step('row 750 is selected', async () => {
    const row = win.getByRole('row', { name: 'item 750', exact: true }).first();
    if (await row.isSelected()) return true;
    // Where the pointer went against where AT-SPI and X11 put the row and the window.
    const b = (i) => JSON.stringify(i.bounds);
    const x = (cmd, args) => spawnSync(cmd, args, { encoding: 'utf8' }).stdout?.trim() ?? `no ${cmd}`;
    const tree = x('xwininfo', ['-root', '-tree']).split('\n').filter((l) => /Big list/.test(l)).join(' | ');
    const selected = [];
    const rows = win.getByRole('row');
    for (let i = 0; i < (await rows.count()); i++) {
      const info = await rows.nth(i).info();
      if (info.states.selected) selected.push(info.name);
    }
    const before = await row.info();
    await sleep(1000);
    const later = await row.info();
    // Does a slower pointer, or the keyboard, select it?
    await row.hover();
    await sleep(500);
    const hovered = await row.isSelected();
    const viaKey = await row.press('space').then(() => sleep(300)).then(() => row.isSelected()).catch((e) => `error ${e.message}`);
    throw new Error(
      `not selected; row ${b(before)} (1 s later ${b(later)}, states ${JSON.stringify(later.states)}), window ${b(await win.info())}, X11: ${tree}; ` +
        `selected rows: ${selected.join(', ') || 'none'}; after hover ${hovered}; after Space ${viaKey}`,
    );
  });
  await run.step('press OK', () => win.getByRole('button', { name: 'OK', exact: true }).click());
  await run.step('the dialog closes', () => win.waitFor({ state: 'detached', timeout: 5000 }).then(() => 'closed'));
});

await run.scenario('zenity-forms', async () => {
  const app = await run.step('launch a form', () =>
    desktop.launch('zenity', {
      args: ['--forms', '--title=Sign up', '--add-entry=Name', '--add-password=Password', '--add-combo=Plan', '--combo-values=Free|Pro|Team', '--add-calendar=Start'],
    }),
  );
  if (!app) return;
  const win = desktop.locator('window~="Sign up"');
  run.watch(desktop, win);
  await snapshotStats(run, desktop, win, 'zenity-forms.tree.yaml');
  await inspectStats(run, desktop, win, 'zenity-forms.inspect.txt', { verify: 10 });
  await run.step('fill Name (as a textbox)', () => win.getByRole('textbox').first().fill('Roman', { timeout: 2000 }));
  await run.step('fill Name (found by its label)', () => win.locator('role=textbox[name="Name"]').fill('Roman'));
  await run.step('fill Password (found by its label)', () => win.locator('role=textbox[name="Password"]').fill('secret'));
  await run.step('choose Pro with selectOption', () => win.getByRole('combobox').first().selectOption('Pro'));
  await run.step('choose Pro by opening the combo', async () => {
    // A GTK 3 combobox pops up a menu; a GTK 4 drop-down, a list.
    await win.getByRole('combobox').first().click();
    const gtk3 = desktop.getByRole('menuitem', { name: 'Team', exact: true });
    const gtk4 = win.getByRole('listitem', { name: 'Team', exact: true });
    await (await gtk3.count() ? gtk3 : gtk4).first().click();
    return win.getByRole('combobox').first().inputValue();
  });
  await run.step('press OK', () => win.getByRole('button', { name: 'OK', exact: true }).click());
  await run.step('the dialog closes', () => win.waitFor({ state: 'detached', timeout: 5000 }).then(() => 'closed'));
});

await desktop.close();
wm?.kill();
run.finish();
