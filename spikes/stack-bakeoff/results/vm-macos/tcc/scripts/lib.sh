# Sourced inside the VM. Helpers for the TCC experiment.
B=~/pantomima/spikes/stack-bakeoff
R=$B/driver-rust/target/release/pantomima-spike
N=$B/driver-dotnet/out/osx-arm64/pantomima-spike
DB="/Library/Application Support/com.apple.TCC/TCC.db"
O=~/tcc/out; mkdir -p $O
ax_rows() { sudo sqlite3 "$DB" "select client,client_type,auth_value,length(csreq) from access where service='kTCCServiceAccessibility'"; }
grant() { # grant <client> <0 bundle|1 path> <path to the code for its requirement>
  local req; req=$(codesign -d -r- "$3" 2>&1 | sed -n 's/^#* *designated => //p')
  echo "$req" | csreq -r- -b /tmp/req.bin || return 1
  local hex; hex=$(xxd -p /tmp/req.bin | tr -d '\n')
  sudo sqlite3 "$DB" "delete from access where service='kTCCServiceAccessibility' and client='$1'; insert into access (service,client,client_type,auth_value,auth_reason,auth_version,csreq,flags) values('kTCCServiceAccessibility','$1',$2,2,4,1,X'$hex',0)"
  sudo killall tccd 2>/dev/null; sleep 1; echo "granted $1 req: $req"
}
revoke() { sudo sqlite3 "$DB" "delete from access where service='kTCCServiceAccessibility' and client='$1'"; sudo killall tccd 2>/dev/null; sleep 1; }
# Who tccd judged (the subject = responsible process) and the answer, for Accessibility requests.
tcclog() { sudo log show --last "${1:-2m}" --info --debug --style compact --predicate 'process == "tccd"' 2>/dev/null | grep 'Handling access request to kTCCServiceAccessibility' | sed -E 's/.*from Sub:\{([^}]*)\}.*Auth Right: ([A-Za-z]+).*/\1 -> \2/' | sort | uniq -c; }
# Runs a command in Terminal.app (so Terminal is the responsible app) and waits for the marker file.
in_terminal() { local tag=$1; shift; local f=~/tcc/$tag.command
  { echo '#!/bin/zsh -l'; echo "$*"; echo "touch ~/tcc/out/$tag.done; exit"; } > $f; chmod +x $f; rm -f $O/$tag.done
  open -a Terminal $f; for i in $(seq 1 180); do [ -f $O/$tag.done ] && return 0; sleep 1; done; echo "timeout $tag"; }
# Runs the driver as its own launchd job (responsible = the driver itself), stdin from a file.
as_job() { local tag=$1 drv=$2; local lbl=bakeoff.tcc.$tag
  local fpid; fpid=$(pgrep -x Finder)
  printf '%s\n%s\n' "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"app.attach\",\"params\":{\"pid\":$fpid}}" \
    "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"snapshot\",\"params\":{\"appId\":\"app-1\",\"depth\":2}}" > /tmp/$tag.in
  cat > ~/Library/LaunchAgents/$lbl.plist <<P
<?xml version="1.0" encoding="UTF-8"?><!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict><key>Label</key><string>$lbl</string>
<key>ProgramArguments</key><array><string>$drv</string><string>rpc</string></array>
<key>StandardInPath</key><string>/tmp/$tag.in</string><key>StandardOutPath</key><string>$O/$tag.txt</string>
<key>StandardErrorPath</key><string>$O/$tag.err</string><key>RunAtLoad</key><true/></dict></plist>
P
  launchctl bootout gui/$(id -u)/$lbl 2>/dev/null; rm -f $O/$tag.txt; launchctl bootstrap gui/$(id -u) ~/Library/LaunchAgents/$lbl.plist
  sleep 6; launchctl bootout gui/$(id -u)/$lbl 2>/dev/null; echo "$tag: $(head -c 300 $O/$tag.txt)"; }
