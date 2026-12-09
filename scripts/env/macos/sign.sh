#!/usr/bin/env bash
# Sign a driver build with the stable dev identity, so TCC grants made for it survive rebuilds.
#
#   sign.sh <binary or .app> [identifier]    # identifier defaults to dev.pantomima.driver
#
# Prints the cdhash (changes with every code change) and the designated requirement (stays the
# same as long as the certificate and identifier do: that is what TCC checks).
# No hardened runtime: dev builds are not notarized, and a .NET single-file host would need
# JIT entitlements under it. Release signing (Developer ID, notarization) is separate.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
source "$here/lib.sh"
target=${1:?usage: sign.sh <binary or .app> [identifier]}
id=${2:-$PANTOMIMA_CODE_ID}
unlock_keychain
sha=$(identity_sha1)
[ -n "$sha" ] || die "no identity in $PANTOMIMA_KEYCHAIN; run signing-identity.sh create or import"
# Signing by SHA-1 works without the cert being trusted as a root (find-identity -v hides it).
codesign --force --sign "$sha" --keychain "$PANTOMIMA_KEYCHAIN" --identifier "$id" --timestamp=none "$target"
codesign --verify --strict "$target"
echo "cdhash:      $(cdhash "$target")"
echo "requirement: $(designated_requirement "$target")"
