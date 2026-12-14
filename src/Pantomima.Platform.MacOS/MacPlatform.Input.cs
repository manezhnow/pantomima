using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;
using static Pantomima.Platform.MacOS.Native.CGEvents;

namespace Pantomima.Platform.MacOS;

/// Input of the macOS adapter: keyboard and pointer through Quartz events, each event confirmed by the
/// app (fact mac.input.event-processed) instead of fixed pauses. Every call runs on the platform
/// thread, whose run loop also carries the AXEventProcessed observers.
public sealed partial class MacPlatform : IPointerInput, IWindowFocus
{
    /// How far up from the hit element the walk looks for the target before calling it "other".
    private const int MaxHitDepth = 64;

    /// Fact mac.menu.click-after-key: AppKit ignores a click on a menu bar item that comes within
    /// 200 ms of a key.
    private const int ClickAfterKeyMs = 200;

    private static readonly IntPtr Parent = CF.Constant("AXParent");

    private InputConfirmation? _confirmation;
    private MacKeyboard? _keyboard;

    public IKeyboard? Keyboard => _keyboard ??= new MacKeyboard(this, () => Confirmation, _thread);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720", Justification = "the port's name for pointer input (ADR 0006)")]
    public IPointerInput? Pointer => this;

    /// Made on the platform thread, the first time input needs it: its observers go on that run loop.
    private InputConfirmation Confirmation => _confirmation ??= new InputConfirmation();

    // --- IWindowFocus ------------------------------------------------------------------------------

    int IWindowFocus.Pid(NodeId window) => Node(window).Pid;

    bool? IWindowFocus.HasFocus(NodeId window)
    {
        var w = Node(window);
        SetTimeout(Budget.FromMilliseconds(1000));
        var (pid, focused) = FrontApp();
        if (focused is null) return pid == 0 ? null : false;
        using (focused) return pid == w.Pid && CF.CFEqual(focused.Handle, w.Element.Handle);
    }

    // --- pointer -----------------------------------------------------------------------------------

    public Hit HitTest(NodeId target, int x, int y, Budget b) => _thread.Run(() =>
    {
        SetTimeout(b);
        var t = Node(target);
        using var hit = ElementAt(x, y);
        if (hit is null) return new Hit(HitKind.Nothing);
        var e = CFRef.Retain(hit.Handle);
        try
        {
            for (var depth = 0; depth < MaxHitDepth; depth++)
            {
                if (CF.CFEqual(e.Handle, t.Element.Handle)) return new Hit(Classify(depth, hitIsAncestor: false));
                var up = Copy(e.Handle, Parent, "AXParent");
                if (up is null) break;
                e.Dispose();
                e = up;
            }
        }
        finally
        {
            e.Dispose();
        }
        return Classify(onTargetAt: null, hitIsAncestor: IsAncestor(hit.Handle, t.Element.Handle))
            is HitKind.Inside ? new Hit(HitKind.Inside) : new Hit(HitKind.Other, Describe(hit.Handle));
    });

    /// What a hit test means. <paramref name="onTargetAt"/>: how many AXParent steps from the element at the point
    /// up to the target, null when the target is not above it. Fact mac.ax.hit-test-ancestor: AppKit's hit test can
    /// stop at a container above the target (cTrader's sidebar answers with its AXSplitGroup over its own search
    /// field), so an ancestor of the target at the point does not cover it: the point is inside that ancestor and on
    /// the target's frame, and nothing else answered there.
    internal static HitKind Classify(int? onTargetAt, bool hitIsAncestor) => onTargetAt switch
    {
        0 => HitKind.Target,
        > 0 => HitKind.Inside,
        _ => hitIsAncestor ? HitKind.Inside : HitKind.Other,
    };

    private static bool IsAncestor(IntPtr ancestor, IntPtr element)
    {
        var e = Copy(element, Parent, "AXParent");
        try
        {
            for (var depth = 0; e is not null && depth < MaxHitDepth; depth++)
            {
                if (CF.CFEqual(e.Handle, ancestor)) return true;
                var up = Copy(e.Handle, Parent, "AXParent");
                e.Dispose();
                e = up;
            }
            return false;
        }
        finally
        {
            e?.Dispose();
        }
    }

    /// The target's window to the top of its app's windows (AXRaise). Does not activate the app.
    public void Raise(NodeId target, Budget b) => _thread.Run(() =>
    {
        SetTimeout(b);
        var t = Node(target);
        using var window = t.AxRole == "AXWindow" ? CFRef.Retain(t.Element.Handle) : Copy(t.Element.Handle, AX.Window, "AXWindow");
        if (window is null) throw new PlatformException(PlatformFailure.Gone, "the element has no window to raise");
        var w = window.Handle;
        Ax.Call("AXRaise", () => AX.AXUIElementPerformAction(w, AX.Raise));
    });

    /// A left click as HID events: the cursor moves there, like a real mouse. AppKit does not act on
    /// mouse events posted to a process reliably (D `ax.rs`, `pointer`), so they go to the HID tap. An
    /// app that is not frontmost is brought forward first: AppKit's first click into an inactive
    /// window only activates it (NSView.acceptsFirstMouse is false by default; fact
    /// mac.input.first-mouse). Each event waits for the app's confirmation, not for a fixed pause.
    public void Click(int x, int y, Budget b) => _thread.Run(() =>
    {
        SetTimeout(b);
        var pid = PidAt(x, y);
        if (pid != 0 && FrontApp() is var (front, window))
        {
            window?.Dispose();
            if (front != pid)
            {
                using var app = new CFRef(AX.AXUIElementCreateApplication(pid));
                var a = app.Handle;
                Ax.Call("set AXFrontmost", () => AX.AXUIElementSetAttributeValue(a, AX.Frontmost, CF.True));
            }
        }
        var since = Environment.TickCount64 - (_keyboard?.LastKeyAt ?? long.MinValue / 2);
        // pacing: mac.menu.click-after-key
        if (since is >= 0 and < ClickAfterKeyMs) System.Threading.Thread.Sleep((int)(ClickAfterKeyMs - since));

        var confirmation = Confirmation;
        if (pid != 0) confirmation.Watch(pid);
        var at = new CG.CGPoint(x, y);
        foreach (var (type, clicks) in new[] { (MouseMoved, 0L), (LeftMouseDown, 1L), (LeftMouseUp, 1L) })
        {
            var serial = PostMouse(type, at, clicks, confirmation.Next());
            if (pid != 0) confirmation.Wait(pid, serial, b);
        }
    });

    private static long PostMouse(uint type, CG.CGPoint at, long clicks, long serial)
    {
        var ev = CGEventCreateMouseEvent(IntPtr.Zero, type, at, LeftButton);
        if (ev == IntPtr.Zero) throw new PlatformException(PlatformFailure.Other, "CGEventCreateMouseEvent failed");
        try
        {
            if (clicks > 0) CGEventSetIntegerValueField(ev, MouseEventClickState, clicks);
            CGEventSetIntegerValueField(ev, EventSourceUserData, serial);
            CGEventPost(HidEventTap, ev);
        }
        finally
        {
            CF.CFRelease(ev);
        }
        return serial;
    }

    /// The element on top at (x, y), seen from the whole system; null over nothing.
    private CFRef? ElementAt(int x, int y)
    {
        var element = IntPtr.Zero;
        var sys = _systemWide.Handle;
        var code = Ax.Code("AXUIElementCopyElementAtPosition", () => AXUIElementCopyElementAtPosition(sys, x, y, out element));
        if (code is AXError.NoValue or AXError.IllegalArgument) return null;
        if (code != AXError.Success) throw Ax.Translate("AXUIElementCopyElementAtPosition", code);
        return new CFRef(element);
    }

    /// The app on top at (x, y); 0 over nothing.
    private int PidAt(int x, int y)
    {
        using var hit = ElementAt(x, y);
        if (hit is null) return 0;
        var h = hit.Handle;
        var pid = 0;
        Ax.Call("AXUIElementGetPid", () => AX.AXUIElementGetPid(h, out pid));
        return pid;
    }

    /// "AXButton "Close overlay" (pid 123)": what is on top, for the error message.
    private static string Describe(IntPtr element)
    {
        try
        {
            var role = Text(element, AX.Role, "AXRole") ?? "an element";
            var name = Text(element, AX.Title, "AXTitle") is { Length: > 0 } t ? t : Text(element, AX.Description, "AXDescription");
            var pid = 0;
            _ = Ax.Code("AXUIElementGetPid", () => AX.AXUIElementGetPid(element, out pid));
            return $"{role}{(string.IsNullOrEmpty(name) ? "" : $" \"{name}\"")} (pid {pid})";
        }
        catch (PlatformException)
        {
            return "an element that went away";
        }
    }
}
