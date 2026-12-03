#!/usr/bin/env bash
# One disposable Windows dogfood run on a Mac in UTM: clone the golden VM, boot it, update and
# build Pantomima, run scripts/dogfood/windows.mjs in the logged-on desktop session, copy
# dogfood-results to the host, shut down and delete the clone. Set-up of the golden VM: README.md.
#
#   scripts/dogfood/utm-windows/run.sh [out-dir] [git-ref]
#
# SCRIPT='experiments\\windows-store.mjs' runs another node script instead of the dogfood.
# PRE_SHUTDOWN='<powershell>' runs a command in the VM after dogfood, before shutdown (e.g. list files).
# KEY_DIR holds id_ed25519 for the VM's `pantomima` account (default ~/VMs/pantomima-win).
# Run only one of the base VM and a clone at a time: they share QMP/VNC ports.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
export KEY_DIR=${KEY_DIR:-$HOME/VMs/pantomima-win}
SCRIPT=${SCRIPT:-scripts\\dogfood\\windows.mjs} BASE=${BASE:-pantomima-win-base} RUN=${RUN:-pantomima-win-run} OUT=${1:-./dogfood-results-utm-windows} REF=${2:-}
U=utmctl
ssh_vm() { ssh -i "$KEY_DIR/id_ed25519" -o IdentitiesOnly=yes -o StrictHostKeyChecking=no -o UserKnownHostsFile=/dev/null -o LogLevel=ERROR "pantomima@$IP" "$@"; }
t() { echo "[$(( $(date +%s) - T0 ))s] $*"; }
T0=$(date +%s)
# One run at a time on this Mac (clones share QMP/VNC ports), whoever starts it. Never delete a
# clone another run is using: wait for the lock instead.
LOCK=${LOCK:-/tmp/pantomima-win.lock}
until mkdir "$LOCK" 2>/dev/null; do echo "waiting for $LOCK (another run)"; sleep 10; done
trap 'rmdir "$LOCK" 2>/dev/null || true' EXIT
if $U status "$RUN" >/dev/null 2>&1; then
  echo "$RUN exists but no run holds $LOCK: a leftover from a crashed run; delete it with utmctl delete $RUN" >&2
  exit 1
fi
$U clone "$BASE" --name "$RUN"; t cloned
$U start "$RUN"
IP=
until [ -n "$IP" ] && nc -z -G 2 "$IP" 22 2>/dev/null; do
  sleep 3
  IP=$($U ip-address "$RUN" 2>/dev/null | grep -E '^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$' | head -1 || true)
done
t "booted, sshd up at $IP"
if [ -n "$REF" ]; then UPD="git fetch -q origin $REF; git checkout -q FETCH_HEAD"; else UPD="git pull -q --ff-only"; fi
ssh_vm "cd C:\\pantomima; $UPD; git log -1 --oneline; cargo build --release -p pantomima-driver 2>&1 | Select-Object -Last 1; pnpm install --frozen-lockfile | Out-Null; pnpm build | Out-Null; if (\$LASTEXITCODE) { exit 1 }"
t built
"$here/win-run.sh" "$IP" 'cd /d C:\pantomima && set PANTOMIMA_DRIVER=C:\pantomima\target\release\pantomima-driver.exe && node '"$SCRIPT" || true
t "dogfood done"
mkdir -p "$OUT"; ssh_vm 'tar -C C:\pantomima -cf - dogfood-results' | tar -C "$OUT" -xf -; t "results in $OUT"
if [ -n "${PRE_SHUTDOWN:-}" ]; then ssh_vm "$PRE_SHUTDOWN" || true; fi
ssh_vm 'Stop-Computer -Force' || true
for _ in $(seq 1 60); do [ "$($U status "$RUN")" = stopped ] && break; sleep 3; done
$U stop "$RUN" --kill 2>/dev/null || true
$U delete "$RUN"; t "clone deleted"
