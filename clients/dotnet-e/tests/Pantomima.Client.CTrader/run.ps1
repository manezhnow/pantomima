# The 15 cTrader gate scenarios on this Windows machine, read-only, against the cTrader that is running now.
# cTrader must be signed in to a demo account: the suite checks the account type before any click and stops otherwise.
# cTrader must be started with the argument allowautomation=true, as cTrader.UITests start it: without it Market Watch
# rows, category names and the content of a TradeWatch tab picked after start are not in UIA (fact win.ctrader.allowautomation).
#   cTrader.exe allowautomation=true
#   pwsh clients/dotnet-e/tests/Pantomima.Client.CTrader/run.ps1 [-Out <dir>] [-Rounds 1]
param([string]$Out = "$PWD/artifacts/ctrader", [int]$Rounds = 1)
$ErrorActionPreference = 'Stop'
$ct = @(Get-CimInstance Win32_Process -Filter "Name='cTrader.exe'")
if (-not ($ct | Where-Object { $_.CommandLine -match 'allowautomation=true' })) {
  throw "start cTrader with the argument allowautomation=true; running now: $(($ct | ForEach-Object CommandLine) -join ' | ')"
}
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
