using System.Runtime.InteropServices;
using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS;

/// Captures one window by its CGWindowID without bringing it forward (fact mac.capture.window-image).
internal static class WindowCapture
{
    public static Png Capture(uint windowId, Budget budget)
    {
        // CGWindowListCreateImage: deprecated since macOS 14 but present. The screencapture fallback of D
        // and spike N is not ported: starting a tool is process control, which rule 18 keeps in IProcesses.
        using var image = new CFRef(CG.CGWindowListCreateImage(CG.CGRect.Null, CG.WindowListOptionIncludingWindow, windowId, CG.WindowImageBoundsIgnoreFraming));
        if (image.IsInvalid)
            throw new PlatformException(PlatformFailure.Other, $"CGWindowListCreateImage gave no image of window {windowId} (budget {budget.Remaining.TotalMilliseconds:0} ms)");
        return EncodePng(image);
    }

    private static Png EncodePng(CFRef image)
    {
        using var data = new CFRef(CF.CFDataCreateMutable(IntPtr.Zero, 0));
        using var dest = new CFRef(CG.CGImageDestinationCreateWithData(data.Handle, CG.PngType, 1, IntPtr.Zero));
        if (dest.IsInvalid) throw new PlatformException(PlatformFailure.Other, "ImageIO cannot create a PNG destination");
        CG.CGImageDestinationAddImage(dest.Handle, image.Handle, IntPtr.Zero);
        if (!CG.CGImageDestinationFinalize(dest.Handle)) throw new PlatformException(PlatformFailure.Other, "ImageIO could not encode the PNG");
        var length = (int)CF.CFDataGetLength(data.Handle);
        var bytes = new byte[length];
        Marshal.Copy(CF.CFDataGetBytePtr(data.Handle), bytes, 0, length);
        return new Png(bytes, (int)CG.CGImageGetWidth(image.Handle), (int)CG.CGImageGetHeight(image.Handle));
    }
}

/// The window server's list of on-screen windows (CGWindowListCopyWindowInfo), front to back. Needs no
/// AX call, so it answers when an app's AX does not (fact mac.ax.focused-application).
internal static class WindowList
{
    /// The owner of the frontmost normal window (layer 0).
    public static int? FrontOwner() => Front(null)?.Pid;

    /// The title of the app's frontmost normal window (empty without Screen Recording).
    public static string? FrontTitle(int pid) => Front(pid)?.Title;

    /// Fact mac.menu.layer-101: an open pop-up or context menu is a window of layer 101
    /// (kCGPopUpMenuWindowLevel). True when the app has one on screen: then it has a menu open.
    public static bool MenuOpen(int pid)
    {
        using var list = new CFRef(CG.CGWindowListCopyWindowInfo(CG.WindowListOptionOnScreenOnly | CG.WindowListExcludeDesktopElements, 0));
        if (list.IsInvalid) return false;
        return CF.Items(list.Handle).Any(info =>
            CF.ToDouble(CF.Get(info, CG.WindowLayer)) == PopUpMenuLayer && CF.ToDouble(CF.Get(info, CG.WindowOwnerPid)) == pid);
    }

    private const double PopUpMenuLayer = 101;

    private static (int Pid, string? Title)? Front(int? owner)
    {
        using var list = new CFRef(CG.CGWindowListCopyWindowInfo(CG.WindowListOptionOnScreenOnly | CG.WindowListExcludeDesktopElements, 0));
        if (list.IsInvalid) return null;
        foreach (var info in CF.Items(list.Handle))
        {
            if (CF.ToDouble(CF.Get(info, CG.WindowLayer)) != 0) continue;
            if (CF.ToDouble(CF.Get(info, CG.WindowOwnerPid)) is not { } p) continue;
            var pid = (int)p;
            if (owner is { } o && o != pid) continue;
            return (pid, CF.ToStringOrNull(CF.Get(info, CG.WindowName)));
        }
        return null;
    }
}
