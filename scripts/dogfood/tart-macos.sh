#!/usr/bin/env bash
# Run the macOS dogfood in a throwaway Tart VM on a real Mac, then delete the VM.
#
#   scripts/dogfood/tart-macos.sh            # main
#   scripts/dogfood/tart-macos.sh my-branch  # any ref on origin
#
# Results land in ./dogfood-results-vm (override with OUT=...). Runs on the host, not in the VM.
#
# One-time golden image (pantomima-dogfood-base):
#   tart clone ghcr.io/cirruslabs/macos-tahoe-base:latest pantomima-dogfood-base
#   tart set pantomima-dogfood-base --cpu 4 --memory 8192
#   tart run pantomima-dogfood-base &   # then, via `tart exec pantomima-dogfood-base zsh -lc '...'`:
#     curl --proto '=https' --tlsv1.2 -sSf https://sh.rustup.rs | sh -s -- -y --profile minimal
#     brew install node@22 && echo 'export PATH="/opt/homebrew/opt/node@22/bin:$PATH"' >> ~/.zprofile
#     brew pin tart-guest-agent   # its Accessibility grant is tied to the binary's Cellar path
#     git clone https://github.com/manezhnow/pantomima ~/pantomima && cd ~/pantomima &&
#       cargo build --release -p pantomima-driver && pnpm install --frozen-lockfile && pnpm build
#   tart stop pantomima-dogfood-base
# The Cirrus images already grant Accessibility, Screen Recording and Post Event to
# tart-guest-agent and sshd, so the driver works over `tart exec` with no clicks. Refresh the
# golden image now and then the same way (pull and build inside it) so per-run builds stay short.
#
# Apple allows two macOS VMs running at once per host.
set -euo pipefail

ref=${1:-main}
base=${BASE:-pantomima-dogfood-base}
run=${RUN:-pantomima-dogfood-run}
out=${OUT:-./dogfood-results-vm}

tart delete "$run" 2>/dev/null || true
tart clone "$base" "$run"
cleanup() {
  tart stop "$run" >/dev/null 2>&1 || true
  tart delete "$run" >/dev/null 2>&1 || true
}
trap cleanup EXIT

tart run --no-graphics "$run" >/dev/null 2>&1 &
for _ in $(seq 1 90); do
  tart exec "$run" true 2>/dev/null && break
  sleep 2
done

tart exec "$run" zsh -lc "cd ~/pantomima && git fetch -q origin '$ref' && git checkout -q --detach FETCH_HEAD &&
  git log -1 --oneline && cargo build --release -p pantomima-driver && pnpm install --frozen-lockfile && pnpm build"
status=0
tart exec "$run" zsh -lc 'cd ~/pantomima && rm -rf dogfood-results &&
  PANTOMIMA_DRIVER=$PWD/target/release/pantomima-driver node scripts/dogfood/macos.mjs' || status=$?

mkdir -p "$out"
tart exec "$run" tar -C /Users/admin/pantomima -cf - dogfood-results | tar -C "$out" -xf -
echo "results: $out/dogfood-results"
exit $status
