# The cTrader gate scenarios on this Windows machine, read-only, against the stand's own cTrader instance (profile
# Pantomima, see start-ctrader.ps1 and docs/ctrader-stand.md), started here when it does not run yet.
# The stand is pinned to one demo account: -Account or the user variable PANTOMIMA_CTRADER_ACCOUNT. The suite reads the
# active account before any click and again during the run, and stops unless it is that demo account.
#   pwsh clients/dotnet-e/tests/Pantomima.Client.CTrader/run.ps1 [-Out <dir>] [-Rounds 1] [-Account <number>] [-CTraderPid <pid>] [-Restart]
param([string]$Out = "$PWD/artifacts/ctrader", [int]$Rounds = 1, [string]$Account = '', [int]$CTraderPid = 0,
      [string]$Build = 'consstable', [switch]$Restart)
$ErrorActionPreference = 'Stop'
if (-not $Account) { $Account = [Environment]::GetEnvironmentVariable('PANTOMIMA_CTRADER_ACCOUNT', 'User') }
if (-not $Account) { $Account = $env:PANTOMIMA_CTRADER_ACCOUNT }
if (-not $Account) {
  throw "pin the stand's demo account: -Account <number> or [Environment]::SetEnvironmentVariable('PANTOMIMA_CTRADER_ACCOUNT','<number>','User')"
}
. "$PSScriptRoot/stand-login.ps1"
# -Restart: stop the stand's own instance and start it again (with the stand's login, when it has one).
if (-not $CTraderPid) { $CTraderPid = & "$PSScriptRoot/start-ctrader.ps1" -Build $Build -Account $Account -Restart:$Restart | Select-Object -Last 1 }
$ct = Get-CimInstance Win32_Process -Filter "ProcessId=$CTraderPid"
if (-not $ct -or $ct.CommandLine -notmatch 'allowautomation=true') {
  throw "cTrader pid $CTraderPid must run with the argument allowautomation=true (fact win.ctrader.allowautomation): $(Hide-StandSecrets $ct.CommandLine)"
}
$env:PANTOMIMA_CTRADER_ACCOUNT = $Account
$env:PANTOMIMA_CTRADER_PID = "$CTraderPid"
$repo = (Resolve-Path "$PSScriptRoot/../../../..").Path
$env:Path += ";C:\Program Files (x86)\Microsoft Visual Studio\Installer"
dotnet publish "$repo/src/Pantomima.Driver" -c Release -r win-x64 -p:PublishAot=true -p:WarningsNotAsErrors=NU1903 -o "$Out/driver"
if ($LASTEXITCODE) { throw "driver publish failed" }
$env:PANTOMIMA_CTRADER = '1'
$env:PANTOMIMA_DRIVER = "$Out/driver/pantomima-driver.exe"
for ($r = 1; $r -le $Rounds; $r++) {
  $env:PANTOMIMA_CTRADER_OUT = "$Out/round-$r"
  # Allure results of the round (steps, and the tree and a screenshot of every failure); view them with
  # `allure serve <dir>` (Allure CLI) or turn them into a page with `allure generate <dir> -o <page>`.
  $allure = "$Out/round-$r/allure-results"
  New-Item -ItemType Directory -Force -Path "$Out/round-$r" | Out-Null
  @{ allure = @{ directory = $allure } } | ConvertTo-Json | Set-Content -Encoding utf8 "$Out/round-$r/allureConfig.json"
  $env:ALLURE_CONFIG = (Resolve-Path "$Out/round-$r/allureConfig.json").Path
  dotnet test "$PSScriptRoot" -c Release --logger "trx;LogFileName=round-$r.trx" --logger "console;verbosity=normal" --results-directory "$Out/round-$r"
  Write-Host "allure: $allure"
}
