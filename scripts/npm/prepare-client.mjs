#!/usr/bin/env node
// Stamps a release version on packages/pantomima/package.json and adds every
// `@pantomima/driver-<os>-<arch>` as an optional dependency at that same version.
//
//   node scripts/npm/prepare-client.mjs --version 0.1.0
//
// The optional dependencies are only added at release time: in the workspace they would point at
// packages that don't exist yet, and local builds find the driver in target/ anyway.
import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

import { PLATFORMS, driverPackageName, normalizeVersion, parseArgs } from './platforms.mjs';

const args = parseArgs(process.argv.slice(2), ['version']);
const version = normalizeVersion(args.version);

const path = join(resolve(dirname(fileURLToPath(import.meta.url)), '..', '..'), 'packages', 'pantomima', 'package.json');
const manifest = JSON.parse(readFileSync(path, 'utf8'));
manifest.version = version;
manifest.optionalDependencies = Object.fromEntries(PLATFORMS.map((p) => [driverPackageName(p), version]));
writeFileSync(path, JSON.stringify(manifest, null, 2) + '\n');

console.log(`${manifest.name}@${version} with ${Object.keys(manifest.optionalDependencies).join(', ')}`);
