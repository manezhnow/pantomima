using System.Runtime.InteropServices;
using Pantomima.Ports;
using Pantomima.Platform.Windows.Native;

namespace Pantomima.Platform.Windows;

/// UIA property and pattern ids (UIAutomationClient.h), and HRESULTs.
internal static class Ids
{
    public const int BoundingRectangle = 30001;
    public const int ProcessId = 30002;
    public const int ControlType = 30003;
    public const int Name = 30005;
    public const int LocalizedControlType = 30004;
    public const int HasKeyboardFocus = 30008;
    public const int IsEnabled = 30010;
    public const int AutomationId = 30011;
    public const int IsOffscreen = 30022;
    public const int NativeWindowHandle = 30020;
    public const int IsExpandCollapsePatternAvailable = 30028;
    public const int IsInvokePatternAvailable = 30031;
    public const int IsSelectionItemPatternAvailable = 30036;
    public const int IsTogglePatternAvailable = 30041;
    public const int IsValuePatternAvailable = 30043;
    public const int IsSelectionPatternAvailable = 30037;
    public const int IsTextPatternAvailable = 30040;
    public const int ValueValue = 30045;
    public const int ValueIsReadOnly = 30046;
    public const int GridRowCount = 30062;
    public const int ExpandCollapseState = 30070;
    public const int IsItemContainerPatternAvailable = 30108;
    public const int IsVirtualizedItemPatternAvailable = 30109;
    public const int IsScrollItemPatternAvailable = 30035;
    public const int SelectionItemIsSelected = 30079;
    public const int ToggleState = 30086;

    public const int InvokePattern = 10000;
    public const int SelectionPattern = 10001;
    public const int ValuePattern = 10002;
    public const int TextPattern = 10014;
    public const int ExpandCollapsePattern = 10005;
    public const int SelectionItemPattern = 10010;
    public const int TogglePattern = 10015;
    public const int ScrollItemPattern = 10017;
    public const int ItemContainerPattern = 10019;
    public const int VirtualizedItemPattern = 10020;

    public const int UIA_E_ELEMENTNOTENABLED = unchecked((int)0x80040200);
    public const int UIA_E_ELEMENTNOTAVAILABLE = unchecked((int)0x80040201);
    public const int UIA_E_NOCLICKABLEPOINT = unchecked((int)0x80040202);
    public const int UIA_E_NOTSUPPORTED = unchecked((int)0x80040204);
    public const int UIA_E_TIMEOUT = unchecked((int)0x80131505);
    public const int UIA_E_INVALIDOPERATION = unchecked((int)0x80131509);
    public const int E_UNEXPECTED = unchecked((int)0x8000FFFF);
    public const int E_NOTIMPL = unchecked((int)0x80004001);
    public const int RPC_E_DISCONNECTED = unchecked((int)0x80010108);
    public const int RPC_S_SERVER_UNAVAILABLE = unchecked((int)0x800706BA);
    public const int CO_E_OBJNOTCONNECTED = unchecked((int)0x800401FD);
}

/// Runs UIA calls and turns their failures into the port's: a busy app (UIA_E_TIMEOUT) is Busy and
/// retried by the engine; a vanished element or process is Gone.
internal static class Uia
{
    private static long _calls;

    /// UIA calls made through <see cref="Call{T}"/> so far, by every thread: each is at least one
    /// cross-process round trip, so tests count them (fact win.uia.cache-request).
    public static long Calls => Interlocked.Read(ref _calls);

    public static T Call<T>(string what, Func<T> f)
    {
        Interlocked.Increment(ref _calls);
        return Local(what, f);
    }

    /// A UIA call that stays in this process (building a cache request or a condition, reading what a
    /// read already cached): not counted as a round trip, but its failures become port failures just
    /// the same. Every call on a UIA COM interface goes through Call or Local, or sits in a method
    /// marked <see cref="HandlesComFailuresAttribute"/> (ArchTests, rule 4).
    public static T Local<T>(string what, Func<T> f)
    {
        try
        {
            return f();
        }
        catch (TimeoutException e)
        {
            throw Busy(what, e);
        }
        catch (InvalidOperationException e)
        {
            // UIA_E_INVALIDOPERATION surfaces as InvalidOperationException.
            throw new PlatformException(PlatformFailure.NotActionable, $"{what}: {e.Message}", null, e);
        }
        catch (COMException e)
        {
            throw Translate(what, e);
        }
        catch (Exception e) when (e is not PlatformException && e.HResult < 0)
        {
            // Source-generated COM throws the .NET exception of the HRESULT, not a COMException:
            // E_INVALIDARG is an ArgumentException, E_NOTIMPL a NotImplementedException,
            // E_ACCESSDENIED an UnauthorizedAccessException. Every failure of a UIA call is a port
            // failure that names the call, never an internal error.
            throw Translate(what, e);
        }
    }

    public static void Call(string what, Action f) => Call(what, () =>
    {
        f();
        return 0;
    });

    public static void Local(string what, Action f) => Local(what, () =>
    {
        f();
        return 0;
    });

    /// A COM failure (an HRESULT), whatever .NET exception type source-generated COM gave it.
    public static bool IsComFailure(Exception e) => e is COMException || (e is not PlatformException && e.HResult < 0);

    private static PlatformException Busy(string what, Exception e) =>
        new(PlatformFailure.Busy, $"{what}: UI Automation timed out; the app's UI thread did not answer in time", null, e);

    public static PlatformException Translate(string what, Exception e) => e.HResult switch
    {
        Ids.UIA_E_TIMEOUT => Busy(what, e),
        Ids.UIA_E_ELEMENTNOTAVAILABLE or Ids.E_UNEXPECTED or Ids.RPC_E_DISCONNECTED or Ids.RPC_S_SERVER_UNAVAILABLE or Ids.CO_E_OBJNOTCONNECTED =>
            new PlatformException(PlatformFailure.Gone, $"{what}: the element is gone (0x{e.HResult:X8})", null, e),
        Ids.UIA_E_ELEMENTNOTENABLED => new PlatformException(PlatformFailure.NotActionable, $"{what}: the element is not enabled", null, e),
        Ids.UIA_E_INVALIDOPERATION => new PlatformException(PlatformFailure.NotActionable, $"{what}: invalid operation (0x{e.HResult:X8})", null, e),
        Ids.UIA_E_NOTSUPPORTED => new PlatformException(PlatformFailure.NoSemanticRoute, $"{what}: not supported (0x{e.HResult:X8})", null, e),
        Ids.E_NOTIMPL => new PlatformException(PlatformFailure.NoSemanticRoute, $"{what}: not implemented by the provider (0x{e.HResult:X8})", null, e),
        _ => new PlatformException(PlatformFailure.Other, $"{what}: UI Automation error 0x{e.HResult:X8} ({e.GetType().Name}): {e.Message}", null, e),
    };
}

/// A UIA element. Its RCW is released by the GC once the engine drops the handle.
internal sealed class UiaNodeId(int pid, IUIAutomationElement element, int controlType) : NodeId
{
    public int Pid { get; } = pid;
    public IUIAutomationElement Element { get; } = element;
    public int ControlType { get; } = controlType;

    public override string Describe() => $"controlType {ControlType}@{Pid}";
}

/// A top-level window, before UIA has been asked about it: a read resolves it and caches its subtree
/// in one cross-process call.
internal sealed class WindowNodeId(int pid, nint handle) : NodeId
{
    public int Pid { get; } = pid;
    public nint Handle { get; } = handle;

    public override string Describe() => $"window 0x{Handle:x}@{Pid}";
}

/// The method calls UIA COM interfaces directly and handles every COM failure itself (it catches
/// <see cref="Exception"/> filtered by <see cref="Uia.IsComFailure"/>). ArchTests check the handler.
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor)]
internal sealed class HandlesComFailuresAttribute(string why) : Attribute
{
    public string Why { get; } = why;
}
