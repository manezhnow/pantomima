using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS;

internal static class AxErrors
{
    public const string TrustHint =
        "allow the app that runs pantomima-spike (Terminal, the IDE, or the binary) in System Settings > Privacy & Security > Accessibility";

    /// An AXError as the port's failure: busy apps are retried by the engine, vanished elements
    /// are Gone, a process that is not trusted for Accessibility is Unsupported with a hint.
    public static PlatformException ToException(int code, string what) => code switch
    {
        AX.CannotComplete => new PlatformException(PlatformFailure.Busy, $"{what}: the app did not answer (kAXErrorCannotComplete)"),
        AX.InvalidUIElement or AX.IllegalArgument => new PlatformException(PlatformFailure.Gone, $"{what}: the element is gone ({code})"),
        AX.APIDisabled => new PlatformException(PlatformFailure.Unsupported, $"{what}: this process is not trusted for Accessibility", TrustHint),
        AX.ActionUnsupported or AX.AttributeUnsupported or AX.NotImplemented =>
            new PlatformException(PlatformFailure.NoRoute, $"{what}: not supported by the element ({code})"),
        _ => new PlatformException(PlatformFailure.Other, $"{what}: AXError {code}"),
    };

    public static void Check(int code, string what)
    {
        if (code != AX.Success) throw ToException(code, what);
    }
}
