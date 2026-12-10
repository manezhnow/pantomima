# The cTrader ID login of the stand, kept in the Windows Credential Manager of the stand's user (DPAPI, per user, never
# in the repo, never in an environment variable, never printed). Dot-source it: . "$PSScriptRoot/stand-login.ps1".
#
# One-time set-up, typed by the person who owns the login (a demo cTID), not by an agent:
#   powershell -File clients/dotnet-e/tests/Pantomima.Client.CTrader/stand-login.ps1 -Set
# It asks for the email and the password in a Windows prompt and stores them as the generic credential
# "Pantomima cTrader stand". `-Remove` deletes it; `-Check` says whether it is there (without showing it).
param([switch]$Set, [switch]$Remove, [switch]$Check)

$StandCredentialTarget = 'Pantomima cTrader stand'

if (-not ('Pantomima.StandCred' -as [type])) {
  Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace Pantomima {
  public static class StandCred {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct CREDENTIAL {
      public int Flags; public int Type; public string TargetName; public string Comment;
      public long LastWritten; public int CredentialBlobSize; public IntPtr CredentialBlob; public int Persist;
      public int AttributeCount; public IntPtr Attributes; public string TargetAlias; public string UserName;
    }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredReadW(string target, int type, int flags, out IntPtr cred);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWriteW(ref CREDENTIAL cred, int flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDeleteW(string target, int type, int flags);
    [DllImport("advapi32.dll")]
    static extern void CredFree(IntPtr cred);
    const int Generic = 1, LocalMachine = 2;

    public static string[] Read(string target) {
      IntPtr p;
      if (!CredReadW(target, Generic, 0, out p)) return null;
      try {
        var c = (CREDENTIAL)Marshal.PtrToStructure(p, typeof(CREDENTIAL));
        var secret = c.CredentialBlobSize > 0 ? Marshal.PtrToStringUni(c.CredentialBlob, c.CredentialBlobSize / 2) : "";
        return new[] { c.UserName, secret };
      } finally { CredFree(p); }
    }

    public static void Write(string target, string user, string secret) {
      var blob = Marshal.StringToCoTaskMemUni(secret);
      try {
        var c = new CREDENTIAL { Type = Generic, TargetName = target, UserName = user, CredentialBlob = blob,
          CredentialBlobSize = secret.Length * 2, Persist = LocalMachine };
        if (!CredWriteW(ref c, 0)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
      } finally { Marshal.ZeroFreeCoTaskMemUnicode(blob); }
    }

    public static bool Delete(string target) { return CredDeleteW(target, Generic, 0); }
  }
}
'@
}

# The stored login as @{ Login; Password }, or $null when the stand has none.
function Get-StandLogin {
  $c = [Pantomima.StandCred]::Read($StandCredentialTarget)
  if ($null -eq $c -or -not $c[0] -or -not $c[1]) { return $null }
  return @{ Login = $c[0]; Password = $c[1] }
}

# A command line with the cTID password (and any token) replaced, for every message that shows one.
function Hide-StandSecrets([string]$text) {
  return ($text -replace '(?i)(tt\.ctidpassword=)("[^"]*"|\S+)', '$1<redacted>' -replace '(?i)\b(authToken|token|password)=[^&\s''"]+', '$1=<redacted>')
}

if ($Set) {
  $c = Get-Credential -Message "cTrader ID of the Pantomima stand (a demo login). Stored in Windows Credential Manager as '$StandCredentialTarget'."
  if (-not $c) { throw 'cancelled' }
  [Pantomima.StandCred]::Write($StandCredentialTarget, $c.UserName, $c.GetNetworkCredential().Password)
  Write-Host "stored '$StandCredentialTarget' for $($c.UserName)"
}
if ($Remove) { [void][Pantomima.StandCred]::Delete($StandCredentialTarget); Write-Host "removed '$StandCredentialTarget'" }
if ($Check) {
  $l = Get-StandLogin
  if ($l) { Write-Host "'$StandCredentialTarget' is set for $($l.Login)" } else { Write-Host "'$StandCredentialTarget' is not set" }
}
