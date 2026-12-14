#!/usr/bin/env bash
# The TCC facts of the phase 4 gate, inside a Tart VM with SIP off (mac.tcc.responsible-process, mac.tcc.cdhash).
# Run in the VM from the repository root, after signing-identity.sh create or import:
#
#   scripts/env/macos/tart-gate.sh [results dir]
#
# Publishes the NativeAOT driver twice (build A, and build B whose version string differs, so its code and cdhash do),
# then runs tests/Pantomima.Platform.MacOS.Contract, category tart (TartTccTests), against the two builds.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../../.." && pwd)
out=${1:-$root/artifacts/tart-gate}
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
csrutil status | grep -q disabled || { echo "SIP is on: the TCC tests need a Tart VM with SIP off" >&2; exit 1; }
rm -rf "$out"; mkdir -p "$out"
publish() { # publish <dir> [msbuild args...]
  local dir=$1; shift
  dotnet publish "$root/src/Pantomima.Driver" -c Release -r osx-arm64 -p:PublishAot=true -p:WarningsNotAsErrors=NU1903 "$@" -o "$dir" >"$dir.log" 2>&1 ||
    { echo "publish failed, see $dir.log" >&2; exit 1; }
}
publish "$out/driver-a"
publish "$out/driver-b" -p:Version=0.1.0-tartgate
PANTOMIMA_TART_GATE=1 PANTOMIMA_DRIVER="$out/driver-a/pantomima-driver" PANTOMIMA_DRIVER_B="$out/driver-b/pantomima-driver" \
  dotnet test "$root/tests/Pantomima.Platform.MacOS.Contract" -c Release --filter TestCategory=tart \
  --logger trx --logger "console;verbosity=normal" --results-directory "$out"
python3 "$root/scripts/e/check-trx.py" "$out" Pantomima.Platform.MacOS.Contract
