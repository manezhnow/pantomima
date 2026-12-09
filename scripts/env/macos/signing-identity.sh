#!/usr/bin/env bash
# The stable dev signing identity for the Pantomima driver on macOS.
#
#   signing-identity.sh create   # first Mac: new key and self-signed cert, saved to a .p12 and a keychain
#   signing-identity.sh import   # other Macs and VMs: put the same .p12 into the keychain
#   signing-identity.sh show     # SHA-1 and the requirement every signed build will carry
#   signing-identity.sh delete   # remove the keychain (the .p12 stays)
#
# The .p12 lives in ~/.pantomima/signing (PANTOMIMA_SIGNING_P12). Copy it to a VM with
# scripts/env/macos/tart-prepare.sh, never to git. Why a self-signed cert is enough for
# development, and what release builds use instead: docs/environment.md.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
source "$here/lib.sh"

ensure_keychain() {
  if [ ! -f "$PANTOMIMA_KEYCHAIN" ]; then
    security create-keychain -p "$PANTOMIMA_KEYCHAIN_PASSWORD" "$PANTOMIMA_KEYCHAIN"
  fi
  unlock_keychain
  # Add to the user search list (keeping what is there) so codesign and Keychain tools see it.
  local current
  current=$(security list-keychains -d user | tr -d '"' | sed 's/^ *//')
  if ! grep -qxF "$PANTOMIMA_KEYCHAIN" <<<"$current"; then
    # shellcheck disable=SC2086
    security list-keychains -d user -s "$PANTOMIMA_KEYCHAIN" $current
  fi
}

import_p12() {
  [ -f "$PANTOMIMA_SIGNING_P12" ] || die "$PANTOMIMA_SIGNING_P12 not found (run create on the first Mac, then copy it)"
  ensure_keychain
  if [ -n "$(identity_sha1)" ]; then
    echo "identity already in $PANTOMIMA_KEYCHAIN"
  else
    security import "$PANTOMIMA_SIGNING_P12" -k "$PANTOMIMA_KEYCHAIN" -P "$PANTOMIMA_SIGNING_P12_PASSWORD" \
      -T /usr/bin/codesign -T /usr/bin/security >/dev/null
  fi
  # Let codesign use the key without a GUI prompt (needed over ssh and tart exec).
  security set-key-partition-list -S apple-tool:,apple:,codesign: -s -k "$PANTOMIMA_KEYCHAIN_PASSWORD" \
    "$PANTOMIMA_KEYCHAIN" >/dev/null
}

create() {
  if [ -f "$PANTOMIMA_SIGNING_P12" ]; then
    echo "$PANTOMIMA_SIGNING_P12 exists; importing it instead of making a new identity"
    import_p12; return
  fi
  mkdir -p "$PANTOMIMA_SIGNING_DIR"; chmod 700 "$PANTOMIMA_SIGNING_DIR"
  local tmp; tmp=$(mktemp -d); trap 'rm -rf "$tmp"' RETURN
  cat >"$tmp/req.cnf" <<CNF
[req]
distinguished_name = dn
prompt = no
x509_extensions = ext
[dn]
CN = $PANTOMIMA_CERT_NAME
O = Pantomima
[ext]
basicConstraints = critical,CA:false
keyUsage = critical,digitalSignature
extendedKeyUsage = critical,codeSigning
subjectKeyIdentifier = hash
CNF
  # /usr/bin/openssl (LibreSSL) on purpose: its PKCS#12 algorithms are what `security import` reads.
  /usr/bin/openssl req -new -x509 -newkey rsa:2048 -nodes -days 3650 -sha256 \
    -keyout "$tmp/key.pem" -out "$tmp/cert.pem" -config "$tmp/req.cnf" 2>/dev/null
  /usr/bin/openssl pkcs12 -export -keypbe PBE-SHA1-3DES -certpbe PBE-SHA1-3DES -macalg sha1 \
    -inkey "$tmp/key.pem" -in "$tmp/cert.pem" -name "$PANTOMIMA_CERT_NAME" \
    -passout "pass:$PANTOMIMA_SIGNING_P12_PASSWORD" -out "$PANTOMIMA_SIGNING_P12"
  chmod 600 "$PANTOMIMA_SIGNING_P12"
  cp "$tmp/cert.pem" "$PANTOMIMA_SIGNING_DIR/pantomima-dev.cer.pem"
  import_p12
  echo "new identity saved to $PANTOMIMA_SIGNING_P12"
}

show() {
  local sha; sha=$(identity_sha1)
  [ -n "$sha" ] || die "no identity in $PANTOMIMA_KEYCHAIN"
  echo "keychain:    $PANTOMIMA_KEYCHAIN"
  echo "certificate: $PANTOMIMA_CERT_NAME"
  echo "sha1:        $sha"
  echo "requirement: identifier \"$PANTOMIMA_CODE_ID\" and certificate root = H\"$(tr 'A-F' 'a-f' <<<"$sha")\""
}

case "${1:-show}" in
  create) create; show ;;
  import) import_p12; show ;;
  show) show ;;
  delete) security delete-keychain "$PANTOMIMA_KEYCHAIN" ;;
  *) die "usage: $0 create|import|show|delete" ;;
esac
