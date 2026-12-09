# Sourced by the scripts in this folder. One dev signing identity for Pantomima on every Mac and
# Tart VM: a self-signed code-signing certificate kept in its own keychain, so that a TCC grant
# made for the driver's designated requirement survives every rebuild. See docs/environment.md.

# The identity is exported once to a .p12 and imported everywhere (host, golden VMs), so the
# certificate, and with it the requirement TCC stores, is the same on all machines.
PANTOMIMA_SIGNING_DIR=${PANTOMIMA_SIGNING_DIR:-$HOME/.pantomima/signing}
PANTOMIMA_SIGNING_P12=${PANTOMIMA_SIGNING_P12:-$PANTOMIMA_SIGNING_DIR/pantomima-dev.p12}
# Dev-only secrets: the key signs nothing but local builds and no one trusts it as a root.
PANTOMIMA_SIGNING_P12_PASSWORD=${PANTOMIMA_SIGNING_P12_PASSWORD:-pantomima-dev}
PANTOMIMA_KEYCHAIN=${PANTOMIMA_KEYCHAIN:-$HOME/Library/Keychains/pantomima-signing.keychain-db}
PANTOMIMA_KEYCHAIN_PASSWORD=${PANTOMIMA_KEYCHAIN_PASSWORD:-pantomima-dev}
PANTOMIMA_CERT_NAME=${PANTOMIMA_CERT_NAME:-Pantomima Dev Signing}
# The code identifier is part of the designated requirement: keep it fixed across builds.
PANTOMIMA_CODE_ID=${PANTOMIMA_CODE_ID:-dev.pantomima.driver}

die() { echo "error: $*" >&2; exit 1; }

# SHA-1 of the identity's certificate, as codesign -s and the "certificate root" clause of the requirement expect (self-signed: root = leaf).
identity_sha1() {
  security find-certificate -c "$PANTOMIMA_CERT_NAME" -Z "$PANTOMIMA_KEYCHAIN" 2>/dev/null |
    sed -n 's/^SHA-1 hash: //p' | head -1
}

unlock_keychain() {
  [ -f "$PANTOMIMA_KEYCHAIN" ] || die "no signing keychain; run scripts/env/macos/signing-identity.sh create"
  security unlock-keychain -p "$PANTOMIMA_KEYCHAIN_PASSWORD" "$PANTOMIMA_KEYCHAIN"
  # Keep the keychain unlocked for this login session (default auto-lock is 5 minutes).
  security set-keychain-settings "$PANTOMIMA_KEYCHAIN"
}

# Designated requirement of signed code, one line (what TCC compares against on every check).
designated_requirement() {
  codesign -d -r- "$1" 2>&1 | sed -n 's/^#* *designated => //p'
}

cdhash() { codesign -dvvv "$1" 2>&1 | sed -n 's/^CDHash=//p'; }
