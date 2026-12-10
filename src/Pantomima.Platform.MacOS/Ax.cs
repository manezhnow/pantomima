using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS;

/// Runs AX calls and turns their AXErrors into the port's failures (rules 4 and 22 of ADR 0006, as
/// Uia.Call does for COM since PR 106): a busy app is Busy and retried by the engine, a vanished
/// element is Gone, a process without the Accessibility permission is PermissionDenied. Every call of
/// an AX function that returns <see cref="AXError"/> sits in a lambda given to <see cref="Call"/> or
/// <see cref="Code"/>, or in a method marked <see cref="HandlesAxErrorsAttribute"/>; ArchTests check it
/// on the IL.
internal static class Ax
{
    public const string AccessibilityHint =
        "allow the app that runs pantomima-driver (Terminal, the IDE, the MCP host) in System Settings > Privacy & Security > Accessibility; "
        + "the permission belongs to the responsible app, not to the driver binary (fact mac.tcc.responsible-process)";

    private static long _calls;

    /// AX calls made through <see cref="Call"/> and <see cref="Code"/> so far: each is one message to
    /// the app's process (fact mac.ax.batch-attributes).
    public static long Calls => Interlocked.Read(ref _calls);

    /// An AX call that must succeed: any other AXError is a port failure that names the call.
    public static void Call(string what, Func<AXError> f)
    {
        var code = Code(what, f);
        if (code != AXError.Success) throw Translate(what, code);
    }

    /// An AX call whose AXError the caller reads (NoValue is an answer for an optional attribute). A
    /// .NET failure on the way (a released handle, a marshalling error) is a port failure too.
    public static AXError Code(string what, Func<AXError> f)
    {
        Interlocked.Increment(ref _calls);
        try
        {
            return f();
        }
        catch (ObjectDisposedException e)
        {
            throw new PlatformException(PlatformFailure.Gone, $"{what}: the element was released with an older read", null, e);
        }
        catch (Exception e) when (e is not PlatformException)
        {
            throw new PlatformException(PlatformFailure.Other, $"{what}: {e.GetType().Name}: {e.Message}", null, e);
        }
    }

    /// The port's failure for an AXError.
    public static PlatformException Translate(string what, AXError code) => code switch
    {
        // Fact mac.ax.cannot-complete-busy: the app did not answer within the messaging timeout. Not Gone.
        AXError.CannotComplete => new PlatformException(PlatformFailure.Busy,
            $"{what}: the app did not answer within the AX messaging timeout (kAXErrorCannotComplete)"),
        AXError.InvalidUIElement => new PlatformException(PlatformFailure.Gone, $"{what}: the element is gone (kAXErrorInvalidUIElement)"),
        AXError.IllegalArgument => new PlatformException(PlatformFailure.Gone, $"{what}: the element is no longer valid (kAXErrorIllegalArgument)"),
        AXError.APIDisabled => new PlatformException(PlatformFailure.PermissionDenied,
            $"{what}: this process is not trusted for Accessibility (kAXErrorAPIDisabled)", AccessibilityHint),
        AXError.ActionUnsupported or AXError.AttributeUnsupported or AXError.NotImplemented or AXError.ParameterizedAttributeUnsupported =>
            new PlatformException(PlatformFailure.NoSemanticRoute, $"{what}: the element does not support it ({Name(code)})"),
        AXError.NoValue => new PlatformException(PlatformFailure.NoSemanticRoute, $"{what}: the element has no value for it (kAXErrorNoValue)"),
        _ => new PlatformException(PlatformFailure.Other, $"{what}: {Name(code)}"),
    };

    public static string Name(AXError code) => Enum.IsDefined(code) ? $"kAXError{code} ({(int)code})" : $"AXError {(int)code}";
}

/// An AX element, retained (+1) in a SafeHandle. <see cref="MacPlatform.Release"/> disposes the
/// elements of old reads; whatever the engine dropped without a release the GC frees.
internal sealed class AxNodeId(int pid, CFRef element, string axRole, string? axSubrole, Epoch epoch, ItemContext context = ItemContext.None) : NodeId
{
    /// What the element's parent said about its role when it was read (fact mac.role.listitem): a re-read
    /// of the element alone keeps the role it had in the tree.
    public ItemContext Context { get; } = context;

    public int Pid { get; } = pid;
    public CFRef Element { get; } = element;
    public string AxRole { get; } = axRole;
    public string? AxSubrole { get; } = axSubrole;
    public Epoch Epoch { get; } = epoch;

    public override string Describe() => $"{AxRole}{(AxSubrole is null ? "" : "/" + AxSubrole)}@{Pid}";
}

/// The method calls AX functions directly and handles every AXError itself. ArchTests check that such
/// a method also catches every exception, as for [HandlesComFailures] on Windows.
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor)]
internal sealed class HandlesAxErrorsAttribute(string why) : Attribute
{
    public string Why { get; } = why;
}
