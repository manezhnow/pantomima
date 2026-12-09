#!/usr/bin/env bash
# Runs inside a throwaway Tart VM (verify-rebuild.sh copies this folder in and starts it).
# Checks that a .NET binary signed with the stable dev identity keeps its TCC grants
# (Accessibility, PostEvent, ScreenCapture) after a code change and rebuild, and that an ad-hoc
# signed build of the same code does not. Prints a table and writes ~/env-verify/result.json.
#
#   FLAVORS="singlefile aot" vm-verify.sh
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
source "$here/lib.sh"
work=~/env-verify; rm -rf "$work"; mkdir -p "$work"
dest=/Users/Shared/pantomima-probe/tcc-probe   # fixed path: the grant is by path + requirement
FLAVORS=${FLAVORS:-singlefile aot}
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

if ! command -v dotnet >/dev/null || ! dotnet --list-sdks | grep -q '^10\.'; then
  echo "installing .NET 10 SDK to ~/.dotnet"
  curl -sSL https://dot.net/v1/dotnet-install.sh -o "$work/dotnet-install.sh"
  bash "$work/dotnet-install.sh" --channel 10.0 --install-dir ~/.dotnet >/dev/null
  export PATH=~/.dotnet:$PATH DOTNET_ROOT=~/.dotnet
fi
echo "dotnet $(dotnet --version), macOS $(sw_vers -productVersion), SIP: $(csrutil status | sed 's/.*: //')"

if [ -f "$PANTOMIMA_SIGNING_P12" ]; then "$here/signing-identity.sh" import; else "$here/signing-identity.sh" create; fi

build() { # build <flavor> <marker> -> path of the built binary
  local flavor=$1 marker=$2
  local src="$work/src-$marker" out="$work/out-$flavor-$marker"
  rm -rf "$src"; cp -R "$here/probe" "$src"
  sed -i '' "s/const string Marker = \"build-A\"/const string Marker = \"$marker\"/" "$src/Program.cs"
  local extra=(-p:PublishSingleFile=true --self-contained)
  [ "$flavor" = aot ] && extra=(-p:PublishAot=true)
  dotnet publish "$src/TccProbe.csproj" -c Release -r osx-arm64 "${extra[@]}" -o "$out" >"$work/build-$flavor-$marker.log" 2>&1 ||
    { echo "BUILD FAILED, see $work/build-$flavor-$marker.log" >&2; return 1; }
  echo "$out/tcc-probe"
}

install_at_dest() { sudo mkdir -p "$(dirname "$dest")"; sudo chown "$(id -u)" "$(dirname "$dest")"; rm -f "$dest"; cp "$1" "$dest"; }

run_job() { # run the probe as its own launchd agent: TCC then judges the probe itself
  local tag=$1 lbl=dev.pantomima.envprobe plist="$work/job.plist" out="$work/job-$1.out"
  cat >"$plist" <<P
<?xml version="1.0" encoding="UTF-8"?><!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict><key>Label</key><string>$lbl</string>
<key>ProgramArguments</key><array><string>$dest</string></array>
<key>StandardOutPath</key><string>$out</string><key>StandardErrorPath</key><string>$work/job-$tag.err</string>
<key>RunAtLoad</key><true/></dict></plist>
P
  launchctl bootout "gui/$(id -u)/$lbl" 2>/dev/null || true
  rm -f "$out"; launchctl bootstrap "gui/$(id -u)" "$plist"
  for _ in $(seq 1 40); do [ -s "$out" ] && break; sleep 0.5; done
  launchctl bootout "gui/$(id -u)/$lbl" 2>/dev/null || true
  cat "$out" 2>/dev/null || echo '{}'
}

rows=(); fails=0
check() { # check <flavor> <step> <expect true|false> <json> <cdhash> <requirement>
  local got; got=$(sed -n 's/.*"axTrusted":\([a-z]*\).*/\1/p' <<<"$4"); got=${got:-none}
  local ok=PASS; [ "$got" = "$3" ] || { ok=FAIL; fails=$((fails+1)); }
  printf '%-10s %-34s expect=%-5s got=%-5s %s  %s\n' "$1" "$2" "$3" "$got" "$ok" "$4"
  rows+=("{\"flavor\":\"$1\",\"step\":\"$2\",\"expect\":$3,\"probe\":$4,\"cdhash\":\"$5\",\"requirement\":\"${6//\"/\\\"}\",\"result\":\"$ok\"}")
}

for flavor in $FLAVORS; do
  "$here/tcc.sh" revoke "$dest" >/dev/null 2>&1 || true
  a=$(build "$flavor" build-A) || { rows+=("{\"flavor\":\"$flavor\",\"result\":\"BUILD FAILED\"}"); fails=$((fails+1)); continue; }
  install_at_dest "$a"; "$here/sign.sh" "$dest" >/dev/null
  reqA=$(designated_requirement "$dest"); cdA=$(cdhash "$dest")
  check "$flavor" "1 signed A, no grant yet" false "$(run_job "$flavor-1")" "$cdA" "$reqA"
  "$here/tcc.sh" grant "$dest" >/dev/null
  check "$flavor" "2 signed A, granted" true "$(run_job "$flavor-2")" "$cdA" "$reqA"
  b=$(build "$flavor" build-B); install_at_dest "$b"; "$here/sign.sh" "$dest" >/dev/null
  reqB=$(designated_requirement "$dest"); cdB=$(cdhash "$dest")
  check "$flavor" "3 code changed, rebuilt, re-signed" true "$(run_job "$flavor-3")" "$cdB" "$reqB"
  [ "$cdA" != "$cdB" ] || { echo "cdhash did not change between A and B: the check proves nothing"; fails=$((fails+1)); }
  [ "$reqA" = "$reqB" ] || { echo "requirement changed: $reqA -> $reqB"; fails=$((fails+1)); }
  c=$(build "$flavor" build-C); install_at_dest "$c"; codesign --force --sign - "$dest" 2>/dev/null
  check "$flavor" "4 control: rebuilt, ad-hoc signed" false "$(run_job "$flavor-4")" "$(cdhash "$dest")" "$(designated_requirement "$dest")"
  "$here/sign.sh" "$dest" >/dev/null
  check "$flavor" "5 same build re-signed with identity" true "$(run_job "$flavor-5")" "$(cdhash "$dest")" "$(designated_requirement "$dest")"
  "$here/tcc.sh" revoke "$dest" >/dev/null
done

{ echo '{"macos":"'"$(sw_vers -productVersion)"'","dotnet":"'"$(dotnet --version)"'","failures":'$fails',"rows":['
  (IFS=,; echo "${rows[*]}"); echo ']}'; } >"$work/result.json"
echo "result: $work/result.json, failures: $fails"
exit $(( fails > 0 ))
