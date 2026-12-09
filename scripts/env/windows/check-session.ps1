# Is this process able to automate the desktop? Prints one JSON line and exits 0 when it is.
# Run it the way the driver will run (through PantoRun: scripts/env/windows/verify.sh does both):
# from sshd it reports interactive=false, which is the point of PantoRun.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File check-session.ps1
$ErrorActionPreference = 'Stop'
Add-Type -Namespace PantoEnv -Name Native -MemberDefinition @'
[DllImport("kernel32.dll")] public static extern uint WTSGetActiveConsoleSessionId();
[DllImport("user32.dll", SetLastError = true)] public static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
[DllImport("user32.dll", SetLastError = true)] public static extern bool CloseDesktop(IntPtr h);
[DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
public static extern bool GetUserObjectInformation(IntPtr h, int index, System.Text.StringBuilder info, int length, out int needed);
'@
$session = [Diagnostics.Process]::GetCurrentProcess().SessionId
$console = [PantoEnv.Native]::WTSGetActiveConsoleSessionId()
# The input desktop is "Default" in an unlocked session, "Winlogon" (or unreadable) when locked.
$inputDesktop = $null
$h = [PantoEnv.Native]::OpenInputDesktop(0, $false, 0x0001)
if ($h -ne [IntPtr]::Zero) {
  $sb = New-Object System.Text.StringBuilder 256; $n = 0
  if ([PantoEnv.Native]::GetUserObjectInformation($h, 2, $sb, 512, [ref]$n)) { $inputDesktop = $sb.ToString() }
  [void][PantoEnv.Native]::CloseDesktop($h)
}
$groups = (whoami /groups) -join "`n"
$integrity = if ($groups -match 'S-1-16-16384') { 'system' } elseif ($groups -match 'S-1-16-12288') { 'high' } elseif ($groups -match 'S-1-16-8192') { 'medium' } else { 'low' }
$explorer = @(Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session).Count -gt 0
$uiaWindows = -1
try {
  Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
  $root = [System.Windows.Automation.AutomationElement]::RootElement
  $uiaWindows = $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition).Count
} catch { $uiaWindows = -1 }
$wl = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
$interactive = ($session -ne 0) -and ($session -eq $console)
$ready = $interactive -and ($inputDesktop -eq 'Default') -and $explorer -and ($uiaWindows -gt 0)
[ordered]@{
  ready = $ready; interactive = $interactive; session = $session; consoleSession = $console
  inputDesktop = $inputDesktop; integrity = $integrity; explorer = $explorer; uiaTopLevelWindows = $uiaWindows
  user = "$env:USERDOMAIN\$env:USERNAME"; autoAdminLogon = $wl.AutoAdminLogon; autoLogonCount = $wl.AutoLogonCount
} | ConvertTo-Json -Compress
if ($ready) { exit 0 } else { exit 1 }
