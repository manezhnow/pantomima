#!/usr/bin/env bash
# Run a cmd.exe command line in the logged-on desktop session of the dogfood VM (UI Automation
# needs it; sshd's session has no desktop) through the PantoRun scheduled task, wait for it and
# print its output.
#
#   win-run.sh <ip> 'command line'
set -e
IP=$1; shift
KEY_DIR=${KEY_DIR:-$HOME/VMs/pantomima-win}
SSH=(ssh -i "$KEY_DIR/id_ed25519" -o IdentitiesOnly=yes -o StrictHostKeyChecking=no -o UserKnownHostsFile=/dev/null -o LogLevel=ERROR pantomima@"$IP")
printf '@echo off\r\n%s\r\necho __EXIT__ %%ERRORLEVEL%%\r\n' "$*" | "${SSH[@]}" '$input | Set-Content -Encoding ascii C:\pantomima-run\run.cmd'
"${SSH[@]}" 'Remove-Item C:\pantomima-run\run.log -ErrorAction SilentlyContinue; schtasks /Run /TN PantoRun | Out-Null; Start-Sleep 2; while ((Get-ScheduledTask PantoRun).State -eq "Running") { Start-Sleep -Milliseconds 500 }; Get-Content C:\pantomima-run\run.log'
