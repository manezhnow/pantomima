using Pantomima.Model;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS;

/// The TCC permissions the driver needs (facts mac.tcc.responsible-process, mac.tcc.screen-recording).
/// Both checks ask without prompting: no dialog appears, the driver only reports.
internal static class MacPermissions
{
    public const string Accessibility = "accessibility";
    public const string ScreenRecording = "screenRecording";

    public const string ScreenRecordingHint =
        "allow the app that runs pantomima-driver (Terminal, the IDE, the MCP host) in System Settings > Privacy & Security > "
        + "Screen & System Audio Recording; without it window images are empty (fact mac.tcc.screen-recording)";

    public static bool HasAccessibility() => AX.AXIsProcessTrusted();

    public static bool HasScreenRecording() => CG.CGPreflightScreenCaptureAccess();

    public static IReadOnlyList<PermissionMissing> Missing()
    {
        var missing = new List<PermissionMissing>();
        if (!HasAccessibility()) missing.Add(new PermissionMissing(Accessibility, Ax.AccessibilityHint));
        if (!HasScreenRecording()) missing.Add(new PermissionMissing(ScreenRecording, ScreenRecordingHint));
        return missing;
    }
}
