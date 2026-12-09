#!/usr/bin/env bash
# On a Mac with UTM: prove in a throwaway clone of the golden Windows VM that the test account
# logs on by itself after a reboot and that PantoRun commands get an interactive, unlocked
# desktop that UI Automation can see, while plain ssh does not. Then delete the clone.
#
#   scripts/env/windows/verify.sh [base-vm]    # default base: pantomima-win-base
#
# KEY_DIR holds id_ed25519 for the VM's `pantomima` account (default ~/VMs/pantomima-win).
# If the base has no autologon yet, set PANTOMIMA_VM_PASSWORD and this applies autologon.ps1 and
# interactive-session.ps1 to the clone first (apply them to the base the same way to keep them).
# Results: ./env-verify-windows. Shares the lock of scripts/dogfood/utm-windows/run.sh.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
dogfood=$(cd "$here/../../dogfood/utm-windows" && pwd)
export KEY_DIR=${KEY_DIR:-$HOME/VMs/pantomima-win}
BASE=${1:-${BASE:-pantomima-win-base}} RUN=${RUN:-pantomima-win-envcheck} OUT=${OUT:-./env-verify-windows}
U=utmctl
ssh_vm() { ssh -i "$KEY_DIR/id_ed25519" -o IdentitiesOnly=yes -o StrictHostKeyChecking=no -o UserKnownHostsFile=/dev/null -o LogLevel=ERROR -o ConnectTimeout=5 "pantomima@$IP" "$@"; }
t() { echo "[$(( $(date +%s) - T0 ))s] $*"; }
T0=$(date +%s)
LOCK=${LOCK:-/tmp/pantomima-win.lock}
until mkdir "$LOCK" 2>/dev/null; do echo "waiting for $LOCK (another run)"; sleep 10; done
cleanup() {
  ssh_vm 'Stop-Computer -Force' >/dev/null 2>&1 || true
  for _ in $(seq 1 40); do [ "$($U status "$RUN" 2>/dev/null)" = stopped ] && break; sleep 3; done
  $U stop "$RUN" --kill >/dev/null 2>&1 || true
  $U delete "$RUN" >/dev/null 2>&1 || true
  rmdir "$LOCK" 2>/dev/null || true
}
trap cleanup EXIT
$U status "$RUN" >/dev/null 2>&1 && { echo "$RUN exists: a leftover, delete it with utmctl delete $RUN" >&2; exit 1; }
$U clone "$BASE" --name "$RUN"; $U start "$RUN"; t "cloned and started"
wait_ssh() {
  IP=
  for _ in $(seq 1 100); do
    IP=$($U ip-address "$RUN" 2>/dev/null | grep -E '^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$' | head -1 || true)
    [ -n "$IP" ] && nc -z -G 2 "$IP" 22 2>/dev/null && return 0
    sleep 3
  done
  echo "sshd did not come up" >&2; return 1
}
# Autologon is done when explorer runs in a session other than 0.
wait_desktop() {
  for _ in $(seq 1 60); do
    ssh_vm '@(Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -ne 0).Count' 2>/dev/null | grep -q '^[1-9]' && return 0
    sleep 3
  done
  return 1
}
put() { ssh_vm "New-Item -ItemType Directory -Force C:\\pantomima-env | Out-Null; \$input | Set-Content -Encoding ascii C:\\pantomima-env\\$(basename "$1")" <"$1"; }
check_cmd='powershell -NoProfile -ExecutionPolicy Bypass -File C:\pantomima-env\check-session.ps1'
mkdir -p "$OUT"; fails=0
expect() { # expect <label> <true|false> <json>
  local ready; ready=$(sed -n 's/.*"ready":\([a-z]*\).*/\1/p' <<<"$3"); ready=${ready:-none}
  local r=PASS; [ "$ready" = "$2" ] || { r=FAIL; fails=$((fails+1)); }
  printf '%-40s expect ready=%-5s got=%-5s %s  %s\n' "$1" "$2" "$ready" "$r" "$3" | tee -a "$OUT/result.txt"
}
: >"$OUT/result.txt"

wait_ssh; t "sshd up at $IP"
for f in autologon.ps1 interactive-session.ps1 check-session.ps1; do put "$here/$f"; done
if [ -n "${PANTOMIMA_VM_PASSWORD:-}" ]; then
  ssh_vm "\$env:PANTOMIMA_VM_PASSWORD='$PANTOMIMA_VM_PASSWORD'; & C:\\pantomima-env\\autologon.ps1; & C:\\pantomima-env\\interactive-session.ps1"
else
  ssh_vm '& C:\pantomima-env\interactive-session.ps1'
fi
wait_desktop && t "desktop session up after first boot" || t "no desktop session after first boot"
expect "1 ssh (no desktop expected)" false "$(ssh_vm "$check_cmd" 2>&1 | tail -1)"
expect "2 PantoRun after first boot" true "$("$dogfood/win-run.sh" "$IP" "$check_cmd" 2>&1 | grep '^{' | tail -1)"
ssh_vm 'Restart-Computer -Force' || true; t "rebooting"
sleep 20; wait_ssh; t "sshd up again"
if wait_desktop; then t "autologon after reboot: desktop session up"; else t "autologon after reboot: NO desktop session"; fi
expect "3 PantoRun after reboot (autologon)" true "$("$dogfood/win-run.sh" "$IP" "$check_cmd" 2>&1 | grep '^{' | tail -1)"
t "done, failures: $fails"
exit $(( fails > 0 ))
