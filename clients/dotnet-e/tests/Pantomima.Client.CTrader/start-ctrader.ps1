# Windows PowerShell 5.1 or pwsh.
# Starts the cTrader of the Pantomima stand, or finds it if it already runs, and prints its pid.
#
#   pwsh clients/dotnet-e/tests/Pantomima.Client.CTrader/start-ctrader.ps1 [-Build consstable] [-Profile Pantomima]
#
# The stand never drives the cTrader a person works in. It runs its own instance of the same install:
#   /startup-profile=<hex>  its own <Profile>.ctr201 next to Default.ctr201: its own last account and workspace, so the
#                           account a person picks in their cTrader (a Live one too) never becomes the stand's, and the
#                           stand's last account (the pinned demo) sticks from run to run;
#   useLocalWorkspace=true  the workspace stays in that file and never syncs through the cloud to the person's cTrader
#                           (scenarios switch the theme, periods, tabs);
#   allowautomation=true    with the user variable ctrader-test-tools=1: cTrader's UI-test mode, its own automation
#                           peers (fact win.ctrader.allowautomation).
# cTrader allows several instances unless StartupMode is Single in HKCU\Software\Spotware\cTrader; the script stops
# if the instance does not come up. See docs/ctrader-stand.md.
param(
  [string]$Build = 'consstable',
  [string]$Profile = 'Pantomima',
  [string]$Exe = '',
  [int]$TimeoutSec = 180
)
$ErrorActionPreference = 'Stop'

# cTrader names a profile by the hex of its UTF-8 bytes (any case, no prefix). Its ArgumentsParser takes this key only
# with a leading / - or --: a bare startup-profile=... silently leaves the profile Default. allowautomation and
# useLocalWorkspace go through another parser and take no slash.
$hex = -join ([Text.Encoding]::UTF8.GetBytes($Profile) | ForEach-Object { $_.ToString('X2') })

if (-not $Exe) {
  $found = @(Get-ChildItem "$env:LOCALAPPDATA\Spotware\cTrader\*\cTrader.exe" -ErrorAction SilentlyContinue |
    Where-Object { $_.VersionInfo.ProductName -match "^$([regex]::Escape($Build))\b" -or $_.VersionInfo.FileDescription -match "^$([regex]::Escape($Build))\b" })
  if ($found.Count -ne 1) {
    $all = Get-ChildItem "$env:LOCALAPPDATA\Spotware\cTrader\*\cTrader.exe" -ErrorAction SilentlyContinue |
      ForEach-Object { "$($_.VersionInfo.ProductName) $($_.VersionInfo.ProductVersion): $($_.FullName)" }
    throw "$($found.Count) cTrader installs match '$Build'; pass -Exe. Installed:`n$($all -join "`n")"
  }
  $Exe = $found[0].FullName
}

if ([Environment]::GetEnvironmentVariable('ctrader-test-tools', 'User') -ne '1') {
  throw "set the user environment variable ctrader-test-tools=1 (cTrader's UI-test mode), then run again: [Environment]::SetEnvironmentVariable('ctrader-test-tools','1','User')"
}
[Environment]::SetEnvironmentVariable('ctrader-test-tools', '1', 'Process')

$mine = @(Get-CimInstance Win32_Process -Filter "Name='cTrader.exe'" |
  Where-Object { $_.CommandLine -match "[/-]startup-profile=$hex(\s|$)" })
if ($mine.Count -gt 1) { throw "$($mine.Count) cTrader instances run with the profile $Profile; close the extra ones" }
if ($mine.Count -eq 1) {
  if ($mine[0].CommandLine -notmatch 'allowautomation=true') {
    throw "the $Profile instance (pid $($mine[0].ProcessId)) runs without allowautomation=true; close it and run again"
  }
  Write-Host "cTrader $Profile already runs: pid $($mine[0].ProcessId)"
  return $mine[0].ProcessId
}

$p = Start-Process -FilePath $Exe -ArgumentList @('allowautomation=true', "/startup-profile=$hex", 'useLocalWorkspace=true') -PassThru
Write-Host "started $Exe as profile $Profile (/startup-profile=$hex): pid $($p.Id)"
# The main window is titled "<Profile> - <build> cTrader <version>" once the profile is loaded.
$deadline = (Get-Date).AddSeconds($TimeoutSec)
while ((Get-Date) -lt $deadline) {
  Start-Sleep -Seconds 2
  $p.Refresh()
  if ($p.HasExited) { throw "cTrader exited with $($p.ExitCode) (StartupMode Single? another instance holding the profile?)" }
  if ($p.MainWindowTitle -like "$Profile - *") { Write-Host "ready: $($p.MainWindowTitle)"; return $p.Id }
}
throw "cTrader pid $($p.Id) has no window '$Profile - ...' after $TimeoutSec s"
