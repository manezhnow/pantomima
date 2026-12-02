// The platforms that get a prebuilt `pantomima-driver` on npm.
//
// Each one ships as `@pantomima/driver-<os>-<arch>`, where <os> and <arch> are Node's
// `process.platform` and `process.arch`, so the client finds its package without a lookup
// table (see `findInstalledDriver` in packages/pantomima/src/connection.ts).
export const PLATFORMS = [
  { target: 'x86_64-unknown-linux-gnu', os: 'linux', cpu: 'x64' },
  { target: 'aarch64-unknown-linux-gnu', os: 'linux', cpu: 'arm64' },
  { target: 'x86_64-apple-darwin', os: 'darwin', cpu: 'x64' },
  { target: 'aarch64-apple-darwin', os: 'darwin', cpu: 'arm64' },
  { target: 'x86_64-pc-windows-msvc', os: 'win32', cpu: 'x64' },
];

export function driverPackageName({ os, cpu }) {
  return `@pantomima/driver-${os}-${cpu}`;
}

export function platformForTarget(target) {
  const platform = PLATFORMS.find((p) => p.target === target);
  if (!platform) throw new Error(`unknown target ${target}; expected one of ${PLATFORMS.map((p) => p.target).join(', ')}`);
  return platform;
}

/** `v1.2.3` (a tag) or `1.2.3` -> `1.2.3`; anything that isn't semver is an error. */
export function normalizeVersion(raw) {
  const version = raw.replace(/^v/, '');
  if (!/^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$/.test(version)) throw new Error(`not a release version: ${raw}`);
  return version;
}

/** Parses `--name value` pairs; every name in `required` must be present. */
export function parseArgs(argv, required) {
  const args = {};
  for (let i = 0; i < argv.length; i += 2) {
    if (!argv[i].startsWith('--') || argv[i + 1] === undefined) throw new Error(`bad argument: ${argv[i]}`);
    args[argv[i].slice(2)] = argv[i + 1];
  }
  for (const name of required) if (!args[name]) throw new Error(`missing --${name}`);
  return args;
}
