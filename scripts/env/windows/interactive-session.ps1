# Keep the VM's logged-on desktop session usable for UI automation, and add the PantoRun task
# that runs commands inside it. Run once as admin (over ssh is fine) on the golden VM, after
# autologon.ps1. Same settings as scripts/dogfood/utm-windows/setup.ps1, for VMs set up another way.
#
# What breaks automation in a VM, and what this turns off:
#   - the session locks (lock screen, screen saver, Win+L, idle timeout, sign-in after wake):
#     the input desktop becomes Winlogon, UIA sees nothing and SendInput goes nowhere;
#   - the VM sleeps or hibernates;
#   - commands run from sshd: they live in a non-interactive session without a desktop.
# UIPI: PantoRun runs elevated (/RL HIGHEST), so the driver can also send input to elevated apps.
param([string]$User = 'pantomima')
$ErrorActionPreference = 'Continue'
# Never sleep, hibernate or turn the display off; no sign-in on wake.
powercfg -H OFF
powercfg /change monitor-timeout-ac 0
powercfg /change standby-timeout-ac 0
powercfg /change disk-timeout-ac 0
powercfg /setacvalueindex SCHEME_CURRENT SUB_NONE CONSOLELOCK 0
powercfg /setactive SCHEME_CURRENT
# No lock screen, no idle lock, no Win+L, no dynamic lock.
reg add "HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization" /v NoLockScreen /t REG_DWORD /d 1 /f | Out-Null
reg add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System" /v InactivityTimeoutSecs /t REG_DWORD /d 0 /f | Out-Null
reg add "HKLM\SOFTWARE\Policies\Microsoft\Windows\System" /v DisableLockScreenAppNotifications /t REG_DWORD /d 1 /f | Out-Null
# Screen saver and Win+L off for the test account (its own hive; load it if the account is not logged on).
$sid = (Get-LocalUser -Name $User).SID.Value
$hive = "Registry::HKEY_USERS\$sid"
$loaded = $false
if (-not (Test-Path $hive)) {
  reg load "HKU\$sid" "C:\Users\$User\NTUSER.DAT" | Out-Null; $loaded = $true
}
reg add "HKU\$sid\Control Panel\Desktop" /v ScreenSaveActive /t REG_SZ /d 0 /f | Out-Null
reg add "HKU\$sid\Software\Microsoft\Windows\CurrentVersion\Policies\System" /v DisableLockWorkstation /t REG_DWORD /d 1 /f | Out-Null
reg add "HKU\$sid\Software\Microsoft\Windows NT\CurrentVersion\Winlogon" /v EnableGoodbye /t REG_DWORD /d 0 /f | Out-Null
if ($loaded) { [gc]::Collect(); reg unload "HKU\$sid" | Out-Null }
# PantoRun: runs C:\pantomima-run\run.cmd in the logged-on desktop session. A headless console,
# because a visible cmd window would take the foreground and the keyboard focus.
New-Item -ItemType Directory -Force C:\pantomima-run | Out-Null
schtasks /Create /TN PantoRun /TR "conhost.exe --headless cmd /c C:\pantomima-run\run.cmd > C:\pantomima-run\run.log 2>&1" /SC ONCE /ST 00:00 /RU $User /IT /RL HIGHEST /F | Out-Null
"interactive session settings applied for $User; PantoRun task registered"
