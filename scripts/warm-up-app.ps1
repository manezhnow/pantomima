# Start an app once and wait for its first window, then close it. The first start of a freshly
# built .NET app on a CI VM can take over 30 s (first-run JIT, Defender scanning the new files),
# which made the first e2e tests time out waiting for the window. Prints how long it took.
#
#   pwsh scripts/warm-up-app.ps1 fixtures\apps\wpf\bin\Release\net10.0-windows\PantomimaWpfTestApp.exe
param([Parameter(Mandatory)][string]$Path, [int]$TimeoutSeconds = 180)

$app = Start-Process -FilePath $Path -PassThru
$clock = [Diagnostics.Stopwatch]::StartNew()
while ($app.MainWindowHandle -eq 0 -and -not $app.HasExited -and $clock.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
  Start-Sleep -Milliseconds 250
  $app.Refresh()
}
$seconds = [math]::Round($clock.Elapsed.TotalSeconds, 1)
if ($app.HasExited) {
  Write-Error "$Path exited with code $($app.ExitCode) before it showed a window"
  exit 1
}
Stop-Process -Id $app.Id -Force
if ($app.MainWindowHandle -eq 0) {
  Write-Warning "$Path showed no window within $TimeoutSeconds s"
} else {
  Write-Host "$Path showed its first window after $seconds s"
}
