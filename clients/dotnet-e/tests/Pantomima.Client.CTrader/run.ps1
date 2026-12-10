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
  # Allure results of the round (steps, and the tree and a screenshot of every failure); view them with
  # `allure serve <dir>` (Allure CLI) or turn them into a page with `allure generate <dir> -o <page>`.
  $allure = "$Out/round-$r/allure-results"
  New-Item -ItemType Directory -Force -Path "$Out/round-$r" | Out-Null
  @{ allure = @{ directory = $allure } } | ConvertTo-Json | Set-Content -Encoding utf8 "$Out/round-$r/allureConfig.json"
  $env:ALLURE_CONFIG = (Resolve-Path "$Out/round-$r/allureConfig.json").Path
  dotnet test "$PSScriptRoot" -c Release --logger "trx;LogFileName=round-$r.trx" --logger "console;verbosity=normal" --results-directory "$Out/round-$r"
  Write-Host "allure: $allure"
}
