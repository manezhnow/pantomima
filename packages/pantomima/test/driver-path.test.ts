// Finding the prebuilt driver that npm installed as an optional dependency.

import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, realpathSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { after, describe, it } from 'node:test';
import { pathToFileURL } from 'node:url';

import { driverPackageName, findInstalledDriver } from '../src/connection.js';

describe('the installed driver package', () => {
  // Real path: Node resolves through symlinks, and macOS's tmpdir is one (/var -> /private/var).
  const project = realpathSync(mkdtempSync(join(tmpdir(), 'pantomima-driver-path-')));
  // Resolve as if from node_modules/pantomima/dist/src/connection.js inside `project`.
  const from = pathToFileURL(join(project, 'node_modules', 'pantomima', 'dist', 'src', 'connection.js'));

  function install(platform: NodeJS.Platform, arch: string, withBinary = true): string {
    const dir = join(project, 'node_modules', '@pantomima', `driver-${platform}-${arch}`);
    mkdirSync(join(dir, 'bin'), { recursive: true });
    writeFileSync(join(dir, 'package.json'), JSON.stringify({ name: driverPackageName(platform, arch), version: '0.0.1' }));
    const binary = join(dir, 'bin', platform === 'win32' ? 'pantomima-driver.exe' : 'pantomima-driver');
    if (withBinary) writeFileSync(binary, '');
    return binary;
  }

  after(() => rmSync(project, { recursive: true, force: true }));

  it('is named after Node platform and arch', () => {
    assert.equal(driverPackageName('linux', 'x64'), '@pantomima/driver-linux-x64');
    assert.equal(driverPackageName('darwin', 'arm64'), '@pantomima/driver-darwin-arm64');
    assert.equal(driverPackageName('win32', 'x64'), '@pantomima/driver-win32-x64');
  });

  it('is found next to pantomima', () => {
    const linux = install('linux', 'x64');
    const windows = install('win32', 'x64');
    assert.equal(findInstalledDriver(from, 'linux', 'x64'), linux);
    assert.equal(findInstalledDriver(from, 'win32', 'x64'), windows);
  });

  it('is not found when this platform has no package', () => {
    assert.equal(findInstalledDriver(from, 'freebsd', 'x64'), undefined);
  });

  it('is not found when the package has no binary', () => {
    install('darwin', 'arm64', false);
    assert.equal(findInstalledDriver(from, 'darwin', 'arm64'), undefined);
  });
});
