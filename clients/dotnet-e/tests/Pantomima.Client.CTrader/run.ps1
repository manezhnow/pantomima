# The 15 cTrader gate scenarios on this Windows machine, read-only, against the cTrader that is running now.
# cTrader must be signed in to a demo account: the suite checks the account type before any click and stops otherwise.
#   pwsh clients/dotnet-e/tests/Pantomima.Client.CTrader/run.ps1 [-Out <dir>] [-Rounds 1]
param([string]$Out = "$PWD/artifacts/ctrader", [int]$Rounds = 1)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot/../../../..").Path
$env:Path += ";C:\Program Files (x86)\Microsoft Visual Studio\Installer"
dotnet publish "$repo/src/Pantomima.Driver" -c Release -r win-x64 -p:PublishAot=true -p:WarningsNotAsErrors=NU1903 -o "$Out/driver"
if ($LASTEXITCODE) { throw "driver publish failed" }
$env:PANTOMIMA_CTRADER = '1'
$env:PANTOMIMA_DRIVER = "$Out/driver/pantomima-driver.exe"
for ($r = 1; $r -le $Rounds; $r++) {
  $env:PANTOMIMA_CTRADER_OUT = "$Out/round-$r"
  dotnet test "$PSScriptRoot" -c Release --logger "trx;LogFileName=round-$r.trx" --logger "console;verbosity=normal" --results-directory "$Out/round-$r"
}
