#!/usr/bin/env bash
# Put the dev signing identity into a Tart VM (a golden image, usually) and, optionally, grant
# TCC to a driver path inside it. The VM must be running. Run on the host.
#
#   scripts/env/macos/tart-prepare.sh <vm> [driver path in the VM]
#
# After this, inside the VM: sign every build with scripts/env/macos/sign.sh and the grant holds.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
vm=${1:?usage: tart-prepare.sh <vm> [driver path in the VM]}; driver=${2:-}
p12=${PANTOMIMA_SIGNING_P12:-$HOME/.pantomima/signing/pantomima-dev.p12}
[ -f "$p12" ] || { echo "no $p12: run scripts/env/macos/signing-identity.sh create on this Mac first" >&2; exit 1; }
tar -C "$here" -cf - --exclude bin --exclude obj . | tart exec -i "$vm" sh -c 'rm -rf ~/pantomima-env && mkdir -p ~/pantomima-env && tar -C ~/pantomima-env -xf -'
tart exec -i "$vm" sh -c 'mkdir -p ~/.pantomima/signing && chmod 700 ~/.pantomima/signing && cat > ~/.pantomima/signing/pantomima-dev.p12 && chmod 600 ~/.pantomima/signing/pantomima-dev.p12' <"$p12"
tart exec "$vm" zsh -lc 'bash ~/pantomima-env/signing-identity.sh import'
if [ -n "$driver" ]; then
  tart exec "$vm" zsh -lc "bash ~/pantomima-env/sign.sh '$driver' && bash ~/pantomima-env/tcc.sh grant '$driver'"
fi
