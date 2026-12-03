// Dogfood on Windows (UI Automation): Notepad, Registry Editor, Character Map and the
// 7-Zip File Manager on a folder with thousands of files. All of them ship with the
// GitHub-hosted windows-latest image.
import { spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { Run, inspectStats, median, pantomima, sleep, snapshotStats } from './harness.mjs';

const run = new Run('windows');
const work = mkdtempSync(join(tmpdir(), 'pantomima-dogfood-'));

await run.scenario('cli', async () => {
  await run.step('pantomima doctor', () => run.cli(['doctor']));
  await run.step('pantomima windows', () => run.cli(['windows']));
});

const desktop = await pantomima.connect();

// The Store Notepad (Windows 11) is one process for all its windows and reopens the tabs
// and windows of its last session: stop it and forget the session, so each scenario gets
// one fresh window and none is left over to cover the next app.
function closeNotepad() {
  spawnSync('taskkill', ['/IM', 'notepad.exe', '/F'], { stdio: 'ignore' });
  const state = join(process.env.LOCALAPPDATA ?? '', 'Packages', 'Microsoft.WindowsNotepad_8wekyb3d8bbwe', 'LocalState');
  for (const dir of ['TabState', 'WindowState']) {
    try { rmSync(join(state, dir), { recursive: true, force: true }); } catch {}
  }
}

await run.scenario('notepad', async () => {
  closeNotepad();
  const file = join(work, 'note.txt');
  const app = await run.step('launch', () => desktop.launch('notepad.exe'));
  if (!app) return;
  const win = app.window();
  run.watch(desktop, win);
  await run.step('window title', () => win.name());
  await snapshotStats(run, desktop, win, 'notepad.tree.yaml');
  await inspectStats(run, desktop, win, 'notepad.inspect.txt');
  await run.step('what the edit area is', async () => {
    const i = await desktop.inspect({ scope: win });
    return i.elements.filter((e) => e.info.states.focused || /edit|document|text/i.test(e.info.nativeRole ?? '')).map((e) => `${e.info.role} "${e.info.name}" (${e.info.nativeRole}) ${e.selector}`).join('; ');
  });
  // The classic Notepad has an Edit control, the new one (Windows 11, Server 2025) an editable
  // RichEdit document: both are textboxes.
  const editor = win.getByRole('textbox').first();
  await desktop.startRecording({ ignorePids: [process.pid] }).catch((e) => run.note(`could not start recording: ${e.message}`));
  await run.step('fill the editor', () => editor.fill('Hello from Pantomima\r\nline two'));
  await run.step('read the text back', () => editor.inputValue(), {
    expect: (v) => (v?.includes('Hello from Pantomima') ? undefined : `got ${JSON.stringify(v)}`),
  });
  await run.step('type more with keys (End, then Enter)', async () => {
    await editor.press('Mod+End');
    await editor.press('Enter');
    return editor.inputValue();
  });
  // The classic Notepad has Format > Font...; the Store Notepad (Windows 11) has no Format
  // menu, and its font is a setting.
  const format = win.getByRole('menuitem', { name: 'Format', exact: true });
  if ((await format.count()) === 0) {
    run.note('no Format menu (the Store Notepad): the Font dialog steps are skipped');
    await run.step('click Bold in the formatting toolbar', () => win.getByRole('button', { name: 'Bold', exact: false }).first().click());
  } else {
    await run.step('open the Format menu', () => win.getByRole('menuitem', { name: 'Format', exact: true }).click());
    await run.step('click Font...', () => desktop.getByRole('menuitem', { name: 'Font' }).first().click());
    const font = desktop.locator('window="Font"');
    await run.step('the Font dialog opens', () => font.waitFor({ timeout: 5000 }).then(() => 'open'));
    await snapshotStats(run, desktop, font, 'notepad-font.tree.yaml');
    await run.step('pick the Bold style', () => font.getByRole('listitem', { name: 'Bold', exact: true }).first().click());
    await run.step('choose size 16', () => font.getByRole('listitem', { name: '16', exact: true }).first().click());
    await run.step('the sample updates (dialog screenshot)', async () => run.save('notepad-font.png', await font.windowScreenshot()));
    await run.step('cancel the Font dialog', () => font.getByRole('button', { name: 'Cancel', exact: true }).click());
    await run.step('the Font dialog closes', () => font.waitFor({ state: 'detached', timeout: 5000 }).then(() => 'closed'));
  }
  await run.step('right-click the editor', () => editor.click({ button: 'right' }));
  // A classic menu item, or in the Store Notepad an icon button in the menu's bottom row,
  // inside the popup window WinUI 3 draws the menu in.
  const classic = desktop.getByRole('menuitem', { name: 'Select All', exact: true });
  const store = desktop.locator('window="PopupHost"').getByRole('button', { name: 'Select all', exact: true });
  let selectAll = null;
  await run.step('the context menu shows Select All', async () => {
    for (let i = 0; i < 15 && !selectAll; i++) {
      if ((await classic.count()) > 0) selectAll = classic;
      else if ((await store.count()) > 0) selectAll = store;
      else await sleep(200);
    }
    if (!selectAll) {
      run.note(`top-level windows with the menu open:\n${topLevelWindows()}`);
      throw new Error('no Select All in a context menu');
    }
    return selectAll === classic ? 'menu item' : 'button in the menu';
  });
  if (selectAll) await run.step('click Select All in the context menu', () => selectAll.first().click());
  await run.step('press Mod+S for Save As', () => editor.press('Mod+S'));
  // With formatting on, the Store Notepad first asks, inside its window, whether to keep it
  // as Markdown.
  const asText = win.getByRole('button', { name: 'Save as text file', exact: true });
  for (let i = 0; i < 10 && (await asText.count()) === 0; i++) await sleep(200);
  if ((await asText.count()) > 0) {
    await run.step('save as a text file (the formatting prompt)', () => asText.first().click());
  }
  // "Save As" in the classic Notepad, "Save as" in the Store one.
  const save = desktop.locator('window~="Save as"');
  await run.step('the Save As dialog opens', () => save.waitFor({ timeout: 5000 }).then(() => 'open'));
  await snapshotStats(run, desktop, save, 'notepad-saveas.tree.yaml');
  // The file name box is an editable combobox. It and its edit both have AutomationId 1001.
  const fileName = save.getByRole('textbox', { name: 'File name:', exact: true });
  await run.step('fill the file name', () => fileName.fill(file));
  // The Windows 11 Save dialog ignores a Value pattern fill, so the backend types into
  // this box; the route says which way it went.
  await run.step('press Enter in the file name', () => fileName.press('Enter'));
  await run.step('the file is on disk', async () => {
    for (let i = 0; i < 20 && !existsSync(file); i++) await sleep(250);
    return readFileSync(file, 'utf8');
  }, { expect: (v) => (v?.startsWith('Hello from Pantomima') ? undefined : `got ${JSON.stringify(v)}`) });
  await run.step('the title shows the file name', () => win.name(), {
    expect: (t) => (t?.includes('note') ? undefined : `title is ${JSON.stringify(t)}`),
  });
  // The recorder sees what a person does: real pointer input and value changes. The steps
  // above use accessibility actions, which it does not see (and the Store Notepad's editor
  // raises no value changes), so give it one real double click.
  await run.step('double-click the editor with the pointer', () => editor.dblclick());
  // Actions name their elements when they are read, so read them while Notepad is open;
  // after it closes, its elements are gone and their actions are dropped.
  const recorded =
    (await run.step('read the recorded actions while Notepad is open', () => desktop.recordedActions(), {
      expect: (a) => (a?.length ? undefined : 'recorded nothing'),
    })) ?? [];
  await run.step('change the text, then close the window', async () => {
    await editor.fill('changed');
    return win.getByRole('button', { name: 'Close', exact: true }).first().click();
  });
  // The classic Notepad asks about unsaved changes; the Store one keeps them in its
  // session and closes.
  const prompt = desktop.locator('window="Notepad"');
  const asked = await run.step('the unsaved-changes prompt appears', async () => {
    for (let i = 0; i < 25; i++) {
      if ((await prompt.count()) > 0) return 'shown';
      if ((await win.count()) === 0) return 'closed without asking';
      await sleep(200);
    }
    throw new Error('no prompt, and Notepad is still open');
  });
  if (asked === 'shown') await run.step("click Don't Save", () => prompt.getByRole('button', { name: "Don't Save" }).first().click());
  await run.step('Notepad exits', () => win.waitFor({ state: 'detached', timeout: 5000 }).then(() => 'gone'));
  await run.step('the recorder saw our actions', async () => {
    const actions = [...recorded, ...(await desktop.recordedActions())];
    await desktop.stopRecording();
    run.save('notepad.recorded.json', JSON.stringify(actions, null, 2));
    return `${actions.length} actions: ${actions.map((a) => `${a.action} ${a.selector}`).join('; ')}`;
  });
  await app.close().catch(() => {});
});

/** Visible top-level windows (class, owner, pid, title, UIA control type), for a menu UIA misses. */
function topLevelWindows() {
  const ps = `
Add-Type -AssemblyName UIAutomationClient
Add-Type @'
using System; using System.Text; using System.Runtime.InteropServices; using System.Collections.Generic;
public static class W {
  public delegate bool P(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(P p, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint c);
  [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
  public static List<IntPtr> All() { var l = new List<IntPtr>(); EnumWindows((h, x) => { if (IsWindowVisible(h)) l.Add(h); return true; }, IntPtr.Zero); return l; }
}
'@
foreach ($h in [W]::All()) {
  $c = New-Object Text.StringBuilder 256; [void][W]::GetClassName($h, $c, 256)
  $t = New-Object Text.StringBuilder 256; [void][W]::GetWindowText($h, $t, 256)
  $p = 0; [void][W]::GetWindowThreadProcessId($h, [ref]$p)
  $o = [W]::GetWindow($h, 4)
  $ct = try { [Windows.Automation.AutomationElement]::FromHandle($h).Current.ControlType.ProgrammaticName } catch { '?' }
  "$h owner=$o pid=$p class=$c type=$ct title=$t"
  if ("$c" -eq 'Microsoft.UI.Content.PopupWindowSiteBridge') {
    $e = [Windows.Automation.AutomationElement]::FromHandle($h)
    foreach ($view in 'raw', 'control') {
      $walker = if ($view -eq 'raw') { [Windows.Automation.TreeWalker]::RawViewWalker } else { [Windows.Automation.TreeWalker]::ControlViewWalker }
      $script:n = 0
      function Dump($x, $d) {
        if ($script:n -ge 60) { return }; $script:n++
        "  $view $('  ' * $d)$($x.Current.ControlType.ProgrammaticName) '$($x.Current.Name)' class=$($x.Current.ClassName) hwnd=$($x.Current.NativeWindowHandle) fw=$($x.Current.FrameworkId) offscreen=$($x.Current.IsOffscreen) rect=$($x.Current.BoundingRectangle)"
        $k = $walker.GetFirstChild($x)
        while ($k -ne $null) { Dump $k ($d + 1); $k = $walker.GetNextSibling($k) }
      }
      Dump $e 0
    }
    $k = [W]::GetWindow($h, 5)
    while ($k -ne [IntPtr]::Zero) { $kc = New-Object Text.StringBuilder 256; [void][W]::GetClassName($k, $kc, 256); "  child hwnd $k class=$kc"; $k = [W]::GetWindow($k, 2) }
  }
}`;
  const r = spawnSync('powershell', ['-NoProfile', '-Command', ps], { encoding: 'utf8', timeout: 20000 });
  return (r.stdout || r.stderr || String(r.error)).split('\n').slice(0, 200).join('\n');
}

await run.scenario('codegen-cli', async () => {
  closeNotepad();
  // `pantomima codegen` in a terminal while someone uses Notepad; a second driver
  // plays the person with pointer clicks and text edits the recorder can see.
  const app = await run.step('launch notepad', () => desktop.launch('notepad.exe'));
  if (!app) return;
  const win = app.window();
  const out = join(run.dir, 'codegen.recorded.test.ts');
  const recording = run.cli(['codegen', '--no-session', '--duration', '12000', '-o', out], { timeout: 40000 });
  await sleep(3000);
  await run.step('pointer-click the editor', () => win.getByRole('textbox').first().click({ button: 'left', clickCount: 1 }));
  await run.step('fill the editor', () => win.getByRole('textbox').first().fill('recorded text'));
  await run.step('pointer-click the Edit menu', () => win.getByRole('menuitem', { name: 'Edit', exact: true }).hover().then(() =>
    win.getByRole('menuitem', { name: 'Edit', exact: true }).click({ clickCount: 1 }),
  ));
  await run.step('codegen wrote a test', async () => {
    const msg = await recording;
    const code = readFileSync(out, 'utf8');
    return `${msg} · ${code.split('\n').filter((l) => l.includes('await')).length} await lines`;
  });
  await app.close().catch(() => {});
});

await run.scenario('regedit', async () => {
  closeNotepad();
  const app = await run.step('launch', () => desktop.launch('regedit.exe', { args: ['/m'] }));
  if (!app) return;
  const win = app.window();
  run.watch(desktop, win);
  await snapshotStats(run, desktop, win, 'regedit.tree.yaml');
  const tree = win.getByRole('tree').first();
  await run.step('expand HKEY_LOCAL_MACHINE', () => tree.getByRole('treeitem', { name: 'HKEY_LOCAL_MACHINE', exact: true }).expand());
  await run.step('expand SOFTWARE', () => tree.getByRole('treeitem', { name: 'SOFTWARE', exact: true }).first().expand());
  await run.step('count tree items', () => tree.getByRole('treeitem').count());
  await run.step('snapshot the expanded tree', async () => {
    const t0 = performance.now();
    const snap = await desktop.snapshot({ scope: tree });
    run.save('regedit-expanded.tree.yaml', snap.text);
    return `${snap.text.split('\n').length} lines in ${Math.round(performance.now() - t0)} ms`;
  });
  await run.step('select Microsoft under SOFTWARE', () =>
    tree.getByRole('treeitem', { name: 'SOFTWARE', exact: true }).first().getByRole('treeitem', { name: 'Microsoft', exact: true }).first().click(),
  );
  await run.step('median click on Microsoft (3 clicks)', () =>
    median(3, () => tree.getByRole('treeitem', { name: 'Microsoft', exact: true }).first().click()),
  );
  await run.step('the address bar shows the key', () => win.getByRole('textbox').first().inputValue().catch(() => win.getByRole('statusbar').first().name()));
  await run.step('scroll the tree', () => tree.scroll({ deltaY: 10 }));
  // Spelled Wow6432Node on some images and WOW6432Node on others.
  await run.step('select an off-screen key (WOW6432Node)', () =>
    tree.getByRole('treeitem', { name: 'wow6432node' }).first().click(),
  );
  await run.step('window screenshot', async () => run.save('regedit.png', await app.screenshot()));
  await run.step('close', () => app.close());
});

await run.scenario('charmap', async () => {
  const app = await run.step('launch', () => desktop.launch('charmap.exe'));
  if (!app) return;
  const win = app.window();
  run.watch(desktop, win);
  await snapshotStats(run, desktop, win, 'charmap.tree.yaml');
  await inspectStats(run, desktop, win, 'charmap.inspect.txt');
  const advanced = win.getByRole('checkbox', { name: 'Advanced view' });
  await run.step('tick Advanced view', () => advanced.click());
  await run.step('Advanced view is checked', () => advanced.isChecked(), { expect: (v) => (v ? undefined : 'not checked') });
  // Advanced view adds the Character set combobox before the Font one.
  const fontBox = win.getByRole('combobox', { name: 'Font', exact: false }).first();
  await run.step('choose the Courier New font', () => fontBox.selectOption('Courier New'));
  await run.step('the font combobox shows Courier New', () => fontBox.inputValue(), {
    expect: (v) => (v === 'Courier New' ? undefined : `shows ${JSON.stringify(v)}`),
  });
  await run.step('click Select (picks the current character)', () => win.getByRole('button', { name: 'Select', exact: true }).click());
  await run.step('the copy box has a character', () => win.getByRole('textbox').first().inputValue());
  await run.step('fill Characters to copy', () => win.getByRole('textbox').first().fill('Pantomima'));
  // By title: Character Map can show a second top-level window for a moment (a pop-up).
  await run.step('window screenshot', async () => run.save('charmap.png', await desktop.locator('window="Character Map"').windowScreenshot()));
  await run.step('close', () => app.close());
});

await run.scenario('7-zip-small-folder', async () => {
  // The same app on a folder of about a hundred entries, to compare with System32.
  const exe = 'C:\\Program Files\\7-Zip\\7zFM.exe';
  if (!existsSync(exe)) return;
  const folder = 'C:\\Windows';
  run.note(`${readdirSync(folder).length} entries in ${folder}`);
  const app = await run.step('launch on C:\\Windows', () => desktop.launch(exe, { args: [folder] }));
  if (!app) return;
  const win = app.window();
  run.watch(desktop, win);
  await sleep(1000);
  const list = win.getByRole('list').first();
  await run.step('count list items', () => list.getByRole('listitem').count());
  await run.step('median click on the first item (3 clicks)', () => median(3, () => list.getByRole('listitem').first().click()));
  await run.step('click notepad.exe', () => list.getByRole('listitem', { name: 'notepad.exe', exact: true }).click());
  await run.step('close', () => app.close());
});

await run.scenario('7-zip-system32', async () => {
  const exe = 'C:\\Program Files\\7-Zip\\7zFM.exe';
  if (!existsSync(exe)) {
    run.note('7-Zip is not installed on this image');
    return;
  }
  const folder = 'C:\\Windows\\System32';
  run.note(`${readdirSync(folder).length} entries in ${folder}`);
  const app = await run.step('launch on System32', () => desktop.launch(exe, { args: [folder] }));
  if (!app) return;
  const win = app.window();
  run.watch(desktop, win);
  await sleep(1500);
  await run.step('snapshot the window (big list)', async () => {
    const snap = await desktop.snapshot({ scope: win });
    run.save('7zip.tree.yaml', snap.text);
    // The shape of the list items (do they have children?) decides what a walk over them costs.
    console.log('::group::7-zip-system32: first lines of the tree');
    console.log(snap.text.split('\n').slice(0, 60).join('\n'));
    console.log('::endgroup::');
    return `${snap.text.split('\n').length} lines`;
  });
  const list = win.getByRole('list').first();
  await run.step('count list items', () => list.getByRole('listitem').count());
  await run.step('click the first item (on screen)', () => list.getByRole('listitem').first().click({ timeout: 60000 }));
  await run.step('click notepad.exe (off screen)', () => list.getByRole('listitem', { name: 'notepad.exe', exact: true }).click({ timeout: 60000 }));
  await run.step('close', () => app.close());
});

await run.scenario('calc', async () => {
  // Windows Server has no Store Calculator; record what happens.
  // calc.exe hands off to the Store app: the driver follows it to the new process.
  const app = await run.step('launch calc.exe', async () => {
    try {
      return await desktop.launch('calc.exe', { timeout: 10000 });
    } catch (e) {
      if (/exited \(exit code: 0\)/.test(e.message)) return 'no Calculator window: no Store Calculator here';
      throw e;
    }
  }, { warnIf: (v) => (typeof v === 'string' ? v : undefined) });
  if (app && typeof app !== 'string') {
    await run.step('the Calculator window', () => desktop.locator(`app=${app.pid}`).first().info().then((i) => i.name));
    await run.step('close Calculator', () => desktop.locator(`app=${app.pid}`).first().press('Alt+F4'));
  }
});

await desktop.close();
run.finish();
