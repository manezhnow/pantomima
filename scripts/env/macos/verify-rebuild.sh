#!/usr/bin/env bash
# On a Mac with Tart: prove in a throwaway VM that the stable signing identity keeps TCC grants
# across rebuilds (vm-verify.sh does the work inside), then delete the VM.
#
#   scripts/env/macos/verify-rebuild.sh [base-vm]      # default base: pantomima-dogfood-base
#
# Uses the host's ~/.pantomima/signing/pantomima-dev.p12 when it exists (so the check covers the
# identity you actually use); otherwise the VM makes a throwaway one. Results: ./env-verify-macos.
# Apple allows two macOS VMs running at once per host; this waits while two are running.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
base=${1:-${BASE:-pantomima-dogfood-base}}
run=${RUN:-pantomima-env-verify}
out=${OUT:-./env-verify-macos}
p12=${PANTOMIMA_SIGNING_P12:-$HOME/.pantomima/signing/pantomima-dev.p12}

while [ "$(tart list --format json | grep -o '"State" *: *"running"' | wc -l)" -ge 2 ]; do
  echo "two macOS VMs are running (Apple's limit); waiting"; sleep 30
done
tart delete "$run" 2>/dev/null || true
tart clone "$base" "$run"
cleanup() { tart stop "$run" >/dev/null 2>&1 || true; tart delete "$run" >/dev/null 2>&1 || true; }
trap cleanup EXIT
tart run --no-graphics "$run" >/dev/null 2>&1 &
for _ in $(seq 1 90); do tart exec "$run" true 2>/dev/null && break; sleep 2; done

tar -C "$here" -cf - --exclude bin --exclude obj . | tart exec -i "$run" sh -c 'rm -rf ~/pantomima-env && mkdir -p ~/pantomima-env && tar -C ~/pantomima-env -xf -'
if [ -f "$p12" ]; then
  tart exec -i "$run" sh -c 'mkdir -p ~/.pantomima/signing && cat > ~/.pantomima/signing/pantomima-dev.p12' <"$p12"
  echo "using the host identity $p12"
fi
status=0
tart exec "$run" zsh -lc 'bash ~/pantomima-env/vm-verify.sh' || status=$?
mkdir -p "$out"
tart exec "$run" sh -c 'tar -C ~ -cf - env-verify' | tar -C "$out" -xf -
echo "results: $out/env-verify/result.json"
exit $status
