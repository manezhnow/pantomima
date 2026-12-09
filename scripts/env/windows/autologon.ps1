# Turn on automatic logon for the VM's test account, so that after every boot the account has an
# interactive desktop session (UI Automation and SendInput need one; sshd's session has none).
# Run as admin on the golden VM. A fresh install from scripts/dogfood/utm-windows/Autounattend.xml
# already logs on automatically; this script is for existing VMs and for repairing one.
#
#   autologon.ps1 [-User pantomima] [-Password <pw>]     # or set $env:PANTOMIMA_VM_PASSWORD
#   autologon.ps1 -Disable
#
# The password is stored in the registry in plain text (Winlogon DefaultPassword): fine for a
# throwaway VM with a throwaway local account, never for a real machine.
param(
  [string]$User = 'pantomima',
  [string]$Password = $env:PANTOMIMA_VM_PASSWORD,
  [switch]$Disable
)
$ErrorActionPreference = 'Stop'
$winlogon = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
if ($Disable) {
  Set-ItemProperty $winlogon AutoAdminLogon '0'
  Remove-ItemProperty $winlogon DefaultPassword -ErrorAction SilentlyContinue
  'autologon off'
  exit 0
}
if (-not $Password) { throw 'pass -Password or set PANTOMIMA_VM_PASSWORD' }
if (-not (Get-LocalUser -Name $User -ErrorAction SilentlyContinue)) { throw "no local account $User" }
Set-ItemProperty $winlogon AutoAdminLogon '1'
Set-ItemProperty $winlogon DefaultUserName $User
Set-ItemProperty $winlogon DefaultDomainName $env:COMPUTERNAME
Set-ItemProperty $winlogon DefaultPassword $Password
# Autounattend's <LogonCount> leaves a counter that turns autologon off when it reaches zero.
Remove-ItemProperty $winlogon AutoLogonCount -ErrorAction SilentlyContinue
# Windows 11 hides and ignores autologon while "passwordless sign-in" (Windows Hello only) is on.
$pwless = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\PasswordLess\Device'
New-Item $pwless -Force | Out-Null
Set-ItemProperty $pwless DevicePasswordLessBuildVersion 0 -Type DWord
"autologon on for $env:COMPUTERNAME\$User; takes effect at the next boot"
