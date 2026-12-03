# First-logon set-up of the Windows dogfood VM, run by Autounattend.xml from the unattend ISO.
# Replace <SSH_PUBLIC_KEY> with the public half of $KEY_DIR/id_ed25519 before building the ISO.
# Do not add lines that turn Defender off: AMSI then blocks the whole script.
$ErrorActionPreference = 'Continue'
Start-Transcript -Path C:\setup-log.txt -Append
$src = Split-Path -Parent $MyInvocation.MyCommand.Path
# Power: never sleep, no lock screen.
powercfg -H OFF
powercfg /change monitor-timeout-ac 0
powercfg /change standby-timeout-ac 0
powercfg /change disk-timeout-ac 0
reg add "HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization" /v NoLockScreen /t REG_DWORD /d 1 /f
reg add "HKCU\Control Panel\Desktop" /v ScreenSaveActive /t REG_SZ /d 0 /f
# UTM guest tools (SPICE, qemu guest agent, virtio drivers).
Start-Process -Wait -FilePath (Get-ChildItem (Join-Path $src 'utm-guest-tools-*.exe') | Select-Object -First 1).FullName -ArgumentList '/S'
for ($i = 0; $i -lt 30 -and -not (Test-Connection 8.8.8.8 -Count 1 -Quiet); $i++) { Start-Sleep 5 }
# OpenSSH server with key auth for the host, PowerShell as the shell. Needs Windows Update, so
# it comes before Windows Update is turned off.
Get-WindowsCapability -Online -Name OpenSSH.Server* | Where-Object State -ne Installed | Add-WindowsCapability -Online
Set-Service sshd -StartupType Automatic
Start-Service sshd
New-NetFirewallRule -Name sshd-in -DisplayName 'OpenSSH Server (sshd)' -Enabled True -Direction Inbound -Protocol TCP -Action Allow -LocalPort 22 -ErrorAction SilentlyContinue
New-ItemProperty -Path 'HKLM:\SOFTWARE\OpenSSH' -Name DefaultShell -Value 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe' -PropertyType String -Force
Set-Content -Path C:\ProgramData\ssh\administrators_authorized_keys -Value '<SSH_PUBLIC_KEY>' -Encoding ascii
icacls C:\ProgramData\ssh\administrators_authorized_keys /inheritance:r /grant 'Administrators:F' /grant 'SYSTEM:F'
Set-NetConnectionProfile -NetworkCategory Private -ErrorAction SilentlyContinue
# Keep it lean: no Windows Update.
reg add "HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU" /v NoAutoUpdate /t REG_DWORD /d 1 /f
reg add "HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate" /v DisableWindowsUpdateAccess /t REG_DWORD /d 1 /f
Stop-Service wuauserv -Force; Set-Service wuauserv -StartupType Disabled
Stop-Service UsoSvc -Force; Set-Service UsoSvc -StartupType Disabled
# PantoRun: runs C:\pantomima-run\run.cmd in the logged-on desktop session (UI Automation needs it).
# Headless console: a visible cmd window would sit on the desktop with focus and take foreground input.
New-Item -ItemType Directory -Force C:\pantomima-run | Out-Null
schtasks /Create /TN PantoRun /TR "conhost.exe --headless cmd /c C:\pantomima-run\run.cmd > C:\pantomima-run\run.log 2>&1" /SC ONCE /ST 00:00 /RU pantomima /IT /RL HIGHEST /F
'DONE' | Out-File C:\setup-done.txt
Stop-Transcript
