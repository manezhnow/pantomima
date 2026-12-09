#!/usr/bin/env bash
# Write a PPPC (Privacy Preferences Policy Control) profile that pre-approves the signed driver
# for Accessibility and synthetic input, and lets a standard user allow Screen Recording.
#
#   pppc.sh <signed binary or .app> [out.mobileconfig] [path or bundle id to approve]
#
# macOS honours PPPC payloads only from an MDM server (user-approved or ADE enrolment); a profile
# installed by hand is rejected. So this is for managed Macs and future CI fleets. Tart VMs use
# tcc.sh instead. Apple does not let a profile allow Screen Recording outright: the most it can do
# is AllowStandardUserToSetSystemService.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
source "$here/lib.sh"
code=${1:?usage: pppc.sh <signed binary or .app> [out.mobileconfig] [identifier]}
out=${2:-pantomima-driver-pppc.mobileconfig}
ident=${3:-$(cd "$(dirname "$code")" && pwd)/$(basename "$code")}
req=$(designated_requirement "$code")
[ -n "$req" ] || die "$code is not signed"
if [[ $ident == /* ]]; then itype=path; else itype=bundleID; fi
xml_escape() { sed -e 's/&/\&amp;/g' -e 's/</\&lt;/g' -e 's/>/\&gt;/g' -e 's/"/\&quot;/g'; }
req_x=$(xml_escape <<<"$req"); ident_x=$(xml_escape <<<"$ident")
entry() { # entry <allowed-key> <allowed-value-xml>
  cat <<E
          <dict>
            <key>Identifier</key><string>$ident_x</string>
            <key>IdentifierType</key><string>$itype</string>
            <key>CodeRequirement</key><string>$req_x</string>
            <key>StaticCode</key><false/>
            <key>$1</key>$2
            <key>Comment</key><string>Pantomima driver (dev signing identity)</string>
          </dict>
E
}
uuid1=$(uuidgen); uuid2=$(uuidgen)
cat >"$out" <<P
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>PayloadType</key><string>Configuration</string>
  <key>PayloadVersion</key><integer>1</integer>
  <key>PayloadIdentifier</key><string>dev.pantomima.pppc</string>
  <key>PayloadUUID</key><string>$uuid1</string>
  <key>PayloadDisplayName</key><string>Pantomima driver privacy (PPPC)</string>
  <key>PayloadScope</key><string>System</string>
  <key>PayloadContent</key>
  <array>
    <dict>
      <key>PayloadType</key><string>com.apple.TCC.configuration-profile-policy</string>
      <key>PayloadVersion</key><integer>1</integer>
      <key>PayloadIdentifier</key><string>dev.pantomima.pppc.tcc</string>
      <key>PayloadUUID</key><string>$uuid2</string>
      <key>PayloadDisplayName</key><string>Pantomima driver</string>
      <key>Services</key>
      <dict>
        <key>Accessibility</key>
        <array>
$(entry Allowed '<true/>')
        </array>
        <key>PostEvent</key>
        <array>
$(entry Allowed '<true/>')
        </array>
        <key>ScreenCapture</key>
        <array>
$(entry Authorization '<string>AllowStandardUserToSetSystemService</string>')
        </array>
      </dict>
    </dict>
  </array>
</dict>
</plist>
P
plutil -lint "$out" >/dev/null
echo "wrote $out for $ident ($itype)"
echo "requirement: $req"
