#!/usr/bin/env bash
# Grant or revoke TCC services for a signed driver by writing the system TCC database, the same
# record System Settings writes. For Tart VMs only: it needs SIP off (the Cirrus Labs images
# have it off) and sudo. On a managed Mac use the PPPC profile from pppc.sh instead.
#
#   tcc.sh grant  <binary path | bundle id> [code path] [services...]
#   tcc.sh revoke <binary path | bundle id> [services...]
#   tcc.sh show   [client]
#
# A path client (starts with /) is matched by path, a bundle id by bundle id. The stored
# requirement is the code's designated requirement, so a build signed by sign.sh keeps the grant
# after a rebuild; an ad-hoc build is pinned to its cdhash and loses it.
# Services default to Accessibility, ScreenCapture and PostEvent (synthetic input).
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
source "$here/lib.sh"
DB="/Library/Application Support/com.apple.TCC/TCC.db"
DEFAULT_SERVICES=(kTCCServiceAccessibility kTCCServiceScreenCapture kTCCServicePostEvent)

client_type() { [[ $1 == /* ]] && echo 1 || echo 0; }
restart_tccd() { sudo killall tccd 2>/dev/null || true; sleep 1; }
sip_check() {
  csrutil status 2>/dev/null | grep -q disabled ||
    die "SIP is on: the system TCC.db is read-only. Use a Tart image with SIP off, or a PPPC profile (pppc.sh)"
}

grant() {
  local client=$1; shift
  local code=$client
  if [ $# -gt 0 ] && [[ $1 != kTCCService* ]]; then code=$1; shift; fi
  [ -e "$code" ] || die "code not found: $code (for a bundle id client pass the .app path as the second argument)"
  local services=("$@"); [ ${#services[@]} -gt 0 ] || services=("${DEFAULT_SERVICES[@]}")
  local req; req=$(designated_requirement "$code")
  [ -n "$req" ] || die "$code has no designated requirement (is it signed?)"
  local tmp; tmp=$(mktemp)
  csreq -r- -b "$tmp" <<<"$req"
  local hex; hex=$(xxd -p "$tmp" | tr -d '\n'); rm -f "$tmp"
  local type; type=$(client_type "$client")
  sip_check
  for s in "${services[@]}"; do
    sudo sqlite3 "$DB" "delete from access where service='$s' and client='$client';
      insert into access (service,client,client_type,auth_value,auth_reason,auth_version,csreq,flags,last_modified)
      values('$s','$client',$type,2,4,1,X'$hex',0,cast(strftime('%s','now') as integer));"
    echo "granted $s to $client"
  done
  echo "requirement: $req"
  restart_tccd
}

revoke() {
  local client=$1; shift
  local services=("$@"); [ ${#services[@]} -gt 0 ] || services=("${DEFAULT_SERVICES[@]}")
  sip_check
  for s in "${services[@]}"; do
    sudo sqlite3 "$DB" "delete from access where service='$s' and client='$client'"
  done
  restart_tccd
}

show() {
  local where=""; [ -n "${1:-}" ] && where="and client='$1'"
  sudo sqlite3 -header "$DB" "select service, client, client_type, auth_value, length(csreq) as csreq_len
    from access where service in ('kTCCServiceAccessibility','kTCCServiceScreenCapture','kTCCServicePostEvent') $where
    order by client, service"
}

cmd=${1:-show}; shift || true
case "$cmd" in
  grant) grant "$@" ;;
  revoke) revoke "$@" ;;
  show) show "$@" ;;
  *) die "usage: $0 grant|revoke|show ..." ;;
esac
