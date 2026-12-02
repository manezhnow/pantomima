#!/usr/bin/env node
// Installs packed tarballs into a fresh project outside the repo and checks that `pantomima`
// starts the prebuilt driver from its `@pantomima/driver-<os>-<arch>` package.
//
//   node scripts/npm/smoke.mjs --client pantomima-0.1.0.tgz --driver pantomima-driver-linux-x64-0.1.0.tgz
import { execFileSync } from 'node:child_process';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

import { parseArgs } from './platforms.mjs';

const args = parseArgs(process.argv.slice(2), ['client', 'driver']);
const fixture = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..', 'fixtures', 'notepad.json');
const project = mkdtempSync(join(tmpdir(), 'pantomima-smoke-'));

try {
  writeFileSync(join(project, 'package.json'), JSON.stringify({ name: 'smoke', private: true, type: 'module' }));
  // The other platforms' driver packages are optional and may not be on the registry yet (dry
  // runs), so install without optional dependencies and add this platform's tarball directly.
  const npm = process.platform === 'win32' ? 'npm.cmd' : 'npm';
  execFileSync(npm, ['install', '--omit=optional', '--no-audit', '--no-fund', resolve(args.driver), resolve(args.client)], {
    cwd: project,
    stdio: 'inherit',
    shell: process.platform === 'win32',
  });
  writeFileSync(
    join(project, 'smoke.mjs'),
    `import { pantomima } from 'pantomima';
const desktop = await pantomima.connect({ backend: 'mock', fixture: ${JSON.stringify(fixture)} });
const windows = (await desktop.windows()).map((w) => w.name);
await desktop.close();
if (desktop.hello.backend !== 'mock' || windows.length === 0) throw new Error('unexpected: ' + JSON.stringify({ hello: desktop.hello, windows }));
console.log('driver', desktop.hello.driverVersion, 'answered with windows', JSON.stringify(windows));
`,
  );
  const env = { ...process.env };
  delete env.PANTOMIMA_DRIVER;
  // Nothing else can supply the driver: no PANTOMIMA_DRIVER, no target/ next to this project, and
  // the runners have no pantomima-driver on PATH.
  execFileSync(process.execPath, ['smoke.mjs'], { cwd: project, stdio: 'inherit', env });
} finally {
  rmSync(project, { recursive: true, force: true });
}
