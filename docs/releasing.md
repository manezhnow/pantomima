# Releasing to npm

`.github/workflows/release.yml` builds `pantomima-driver` for five platforms and ships each one as
its own npm package, named after Node's `process.platform` and `process.arch`:

| Package | Rust target | Built on |
| --- | --- | --- |
| `@pantomima/driver-linux-x64` | `x86_64-unknown-linux-gnu` | ubuntu-22.04 (glibc 2.35+) |
| `@pantomima/driver-linux-arm64` | `aarch64-unknown-linux-gnu` | ubuntu-22.04, cross-linked |
| `@pantomima/driver-darwin-x64` | `x86_64-apple-darwin` | macos-latest |
| `@pantomima/driver-darwin-arm64` | `aarch64-apple-darwin` | macos-latest |
| `@pantomima/driver-win32-x64` | `x86_64-pc-windows-msvc` | windows-latest |

`pantomima` lists all five as `optionalDependencies` at its own version, and each driver package
declares its `os` and `cpu`, so npm installs only the one for the machine. The optional
dependencies are added at release time by `scripts/npm/prepare-client.mjs`; the workspace
`package.json` doesn't carry them, because local builds use `target/` instead.

The client looks for the driver in this order: `driverPath`, `PANTOMIMA_DRIVER`, the installed
`@pantomima/driver-<os>-<arch>` package, a local build in `target/debug` or `target/release`, and
finally `pantomima-driver` on `PATH`. The other clients use the same order.

## On every pull request

The workflow builds all five drivers, packs every package, installs the tarballs into a fresh
project on Linux, macOS and Windows and drives the mock backend through them
(`scripts/npm/smoke.mjs`), then runs `npm publish --dry-run`. Nothing is published.

## Cutting a release

One-time setup:

1. Create the `pantomima` organization on npmjs.com (it owns the `@pantomima/*` scope) and make
   sure the unscoped name `pantomima` is yours.
2. Create an npm automation token with publish rights, and add it as the `NPM_TOKEN` secret on a
   GitHub environment named `npm` (Settings > Environments). Add yourself as a required reviewer
   there to approve every publish by hand.

Then for each release:

```sh
git tag v0.1.0
git push origin v0.1.0
```

The tag's version (without the `v`) becomes the version of all six packages. Drivers are published
first and `pantomima` last, so the client never points at a driver that isn't on the registry yet.
npm provenance is attached automatically once the repository is public.
