import assert from 'node:assert/strict';
import { dirname, resolve } from 'node:path';
import { describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

import { Desktop, generateTest, simplifyActions, type RecordedAction } from '../src/index.js';

const fixture = resolve(dirname(fileURLToPath(import.meta.url)), '../../../../fixtures/notepad.json');

function action(a: Partial<RecordedAction> & Pick<RecordedAction, 'action' | 'selector'>): RecordedAction {
  return { info: { role: 'textbox', name: '', states: { visible: true, enabled: true, focused: false, selected: false } }, ...a };
}

describe('codegen', () => {
  it('records actions through the driver and turns them into a test', async () => {
    const desktop = await Desktop.connect({ backend: 'mock', fixture });
    try {
      await desktop.startRecording();
      await desktop.getByTestId('editor').fill("it's");
      await desktop.getByTestId('save').click();
      const recorded = await desktop.recordedActions();
      await desktop.stopRecording();
      assert.equal(
        generateTest(recorded, { name: 'saves' }),
        [
          "import { test } from 'node:test';",
          '',
          "import { Desktop } from 'pantomima';",
          '',
          "test('saves', async () => {",
          '  const desktop = await Desktop.connect();',
          '  try {',
          `    await desktop.locator('window="Untitled - Notepad" >> testid=editor').fill('it\\'s');`,
          `    await desktop.locator('window="Untitled - Notepad" >> testid=save').click();`,
          '  } finally {',
          '    await desktop.close();',
          '  }',
          '});',
          '',
        ].join('\n'),
      );
    } finally {
      await desktop.close();
    }
  });

  it('drops focusing clicks and keeps the last fill in a row', () => {
    const simplified = simplifyActions([
      action({ action: 'click', selector: 'testid=a' }),
      action({ action: 'fill', selector: 'testid=a', value: 'h' }),
      action({ action: 'fill', selector: 'testid=a', value: 'hi' }),
      action({ action: 'click', selector: 'testid=b', info: { role: 'button', name: 'B', states: { visible: true, enabled: true, focused: false, selected: false } } }),
      action({ action: 'fill', selector: 'testid=a', value: 'hi!' }),
    ]);
    assert.deepEqual(
      simplified.map((a) => [a.action, a.selector, a.value]),
      [
        ['fill', 'testid=a', 'hi'],
        ['click', 'testid=b', undefined],
        ['fill', 'testid=a', 'hi!'],
      ],
    );
  });
});
