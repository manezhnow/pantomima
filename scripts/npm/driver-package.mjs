#!/usr/bin/env node
// Lays out one per-platform npm package around a built `pantomima-driver` binary.
//
//   node scripts/npm/driver-package.mjs --target x86_64-unknown-linux-gnu \
//     --binary target/x86_64-unknown-linux-gnu/release/pantomima-driver \
//     --version 0.1.0 --out npm-dist
//
// writes npm-dist/driver-linux-x64/{package.json,README.md,bin/pantomima-driver} and prints
// that directory, ready for `npm pack` or `npm publish`.
import { chmodSync, copyFileSync, existsSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

import { driverPackageName, normalizeVersion, parseArgs, platformForTarget } from './platforms.mjs';

const args = parseArgs(process.argv.slice(2), ['target', 'binary', 'version', 'out']);
const platform = platformForTarget(args.target);
const version = normalizeVersion(args.version);
const name = driverPackageName(platform);
const exe = platform.os === 'win32' ? 'pantomima-driver.exe' : 'pantomima-driver';

if (!existsSync(args.binary)) throw new Error(`no driver binary at ${args.binary}`);

const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const client = JSON.parse(readFileSync(join(repoRoot, 'packages', 'pantomima', 'package.json'), 'utf8'));

const dir = resolve(args.out, `driver-${platform.os}-${platform.cpu}`);
rmSync(dir, { recursive: true, force: true });
mkdirSync(join(dir, 'bin'), { recursive: true });
copyFileSync(args.binary, join(dir, 'bin', exe));
chmodSync(join(dir, 'bin', exe), 0o755);
copyFileSync(join(repoRoot, 'LICENSE'), join(dir, 'LICENSE'));

const manifest = {
  name,
  version,
  description: `The pantomima-driver binary for ${platform.os} ${platform.cpu}. Installed by the pantomima package; not meant to be used directly.`,
  license: client.license,
  repository: { type: 'git', url: 'git+https://github.com/manezhnow/pantomima.git' },
  os: [platform.os],
  cpu: [platform.cpu],
  files: ['bin', 'LICENSE', 'README.md'],
  preferUnplugged: true,
};
writeFileSync(join(dir, 'package.json'), JSON.stringify(manifest, null, 2) + '\n');
writeFileSync(
  join(dir, 'README.md'),
  `# ${name}\n\nThe prebuilt \`pantomima-driver\` (${args.target}) for [pantomima](https://www.npmjs.com/package/pantomima).\n` +
    `npm installs it as an optional dependency of \`pantomima\` on ${platform.os} ${platform.cpu}; you don't need to add it yourself.\n`,
);

console.log(dir);
