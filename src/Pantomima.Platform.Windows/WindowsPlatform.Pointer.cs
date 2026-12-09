using System.Runtime.InteropServices;
using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Platform.Windows.Native;

namespace Pantomima.Platform.Windows;

/// Pointer input: UIA ElementFromPoint for the hit test, SetWindowPos for raise, SendInput for the
/// click. Coordinates are physical pixels, like UIA bounds (the driver is per-monitor-v2 DPI aware,
/// fact win.input.dpi). A pointer click moves the cursor and may activate the window: unlike semantic
/// routes it is real input, so rule 22 does not cover it.
public sealed partial class WindowsPlatform
{
    /// How far up from the hit element the walk looks for the target before calling it "other".
    private const int MaxHitDepth = 64;

    private IUIAutomationTreeWalker? _rawWalker;
    private IUIAutomationCacheRequest? _hitProbe;

    public Hit HitTest(NodeId target, int x, int y, Budget b)
    {
        SetTimeouts(b);
        var t = Node(target);
        var hit = Uia.Call("ElementFromPoint", () => _uia.ElementFromPoint(new UiaPoint { X = x, Y = y }));
        if (hit is null) return new Hit(HitKind.Nothing);
        _rawWalker ??= Uia.Local("GetRawViewWalker", _uia.GetRawViewWalker);
        var e = hit;
        for (var depth = 0; e is not null && depth < MaxHitDepth; depth++)
        {
            var at = e;
            if (Uia.Call("CompareElements", () => _uia.CompareElements(at, t.Element)) != 0)
                return new Hit(depth == 0 ? HitKind.Target : HitKind.Inside);
            e = Uia.Call("GetParentElement", () => _rawWalker.GetParentElement(at));
        }
        // UIA's hit test inside one WPF window is not where the click lands: ElementFromPoint can
        // answer a sibling, a template part or a hidden copy (fact win.uia.raw-view-only-content). A
        // cover that takes the click is another top-level window (fact win.window.transparent-overlay),
        // so the window under the point decides.
        if (InTopWindowAt(t.Element, x, y)) return new Hit(HitKind.Inside);
        return new Hit(HitKind.Other, $"{Describe(hit)} in {TopWindowAt(x, y)}");
    }

    /// Whether the target is inside the top-level window that Win32 says is under the point.
    private bool InTopWindowAt(IUIAutomationElement target, int x, int y)
    {
        var root = User32.GetAncestor(User32.WindowFromPoint(new User32.POINT { X = x, Y = y }), User32.GA_ROOT);
        if (root == IntPtr.Zero) return false;
        var window = Uia.Call("ElementFromHandle", () => _uia.ElementFromHandle(root));
        var e = target;
        for (var depth = 0; e is not null && depth < MaxHitDepth; depth++)
        {
            var at = e;
            if (Uia.Call("CompareElements", () => _uia.CompareElements(at, window)) != 0) return true;
            e = Uia.Call("GetParentElement", () => _rawWalker!.GetParentElement(at));
        }
        return false;
    }

    /// The top-level window under the point, by title, class and pid: which window covers the target.
    private static unsafe string TopWindowAt(int x, int y)
    {
        var root = User32.GetAncestor(User32.WindowFromPoint(new User32.POINT { X = x, Y = y }), User32.GA_ROOT);
        if (root == IntPtr.Zero) return "no window";
        User32.GetWindowThreadProcessId(root, out var pid);
        var buffer = stackalloc char[256];
        var n = User32.GetClassNameW(root, buffer, 256);
        return $"window \"{TopLevel.Title(root)}\" (class {new string(buffer, 0, Math.Max(0, n))}, pid {pid})";
    }

    /// "button "Close overlay" (pid 123)": what is on top, for the error message (fact
    /// win.window.transparent-overlay).
    private string Describe(IUIAutomationElement e)
    {
        _hitProbe ??= Probe(Ids.Name, Ids.ControlType, Ids.ProcessId);
        try
        {
            var c = Uia.Call("BuildUpdatedCache", () => e.BuildUpdatedCache(_hitProbe));
            var role = UiaRoles.Map(Cached<int>(c, Ids.ControlType) ?? 0).WireName();
            var name = CachedRef<string>(c, Ids.Name);
            return $"{role}{(string.IsNullOrEmpty(name) ? "" : $" \"{name}\"")} (pid {Cached<int>(c, Ids.ProcessId)})";
        }
        catch (PlatformException)
        {
            return "an element that went away";
        }
    }

    /// The target's process's top-level windows go to the top of the z-order, the frontmost last so
    /// their order stays; none is activated. HWND_TOP from a background process leaves the window under
    /// the foreground one (CI: the runner's terminal stayed on top), so each window goes topmost and back:
    /// that lands it at the top of the non-topmost band. Topmost windows (an overlay) stay above them.
    public void Raise(NodeId target, Budget b)
    {
        var pid = target switch
        {
            UiaNodeId u => u.Pid,
            WindowNodeId w => w.Pid,
            _ => throw new ArgumentException("not a Windows node", nameof(target)),
        };
        var windows = TopLevel.VisibleUnownedWindows(pid);
        for (var i = windows.Count - 1; i >= 0; i--)
        {
            const uint flags = User32.SWP_NOMOVE | User32.SWP_NOSIZE | User32.SWP_NOACTIVATE;
            User32.SetWindowPos(windows[i], User32.HWND_TOPMOST, 0, 0, 0, 0, flags);
            User32.SetWindowPos(windows[i], User32.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
        }
    }

    public unsafe void Click(int x, int y, Budget b)
    {
        EnsurePhysicalPixels();
        if (!User32.SetCursorPos(x, y))
            throw new PlatformException(PlatformFailure.Other, $"SetCursorPos({x}, {y}) failed: error {Marshal.GetLastPInvokeError()}");
        // Never click blind: the cursor must be where the bounds say. A scaled position means the
        // coordinates are not physical pixels on this thread (fact win.input.dpi).
        if (User32.GetCursorPos(out var at) && (at.X != x || at.Y != y))
            throw new PlatformException(PlatformFailure.Other,
                $"the cursor went to ({at.X}, {at.Y}), not ({x}, {y}); no click was sent",
                "DPI scaling: the driver must be per-monitor-v2 DPI aware (fact win.input.dpi)");
        var inputs = stackalloc User32.MOUSE_INPUT[2];
        inputs[0] = new User32.MOUSE_INPUT { Type = User32.INPUT_MOUSE, Mi = new User32.MOUSEINPUT { Flags = User32.MOUSEEVENTF_LEFTDOWN } };
        inputs[1] = new User32.MOUSE_INPUT { Type = User32.INPUT_MOUSE, Mi = new User32.MOUSEINPUT { Flags = User32.MOUSEEVENTF_LEFTUP } };
        var sent = User32.SendInput(2, inputs, sizeof(User32.MOUSE_INPUT));
        if (sent != 2)
            throw new PlatformException(PlatformFailure.PermissionDenied,
                $"SendInput delivered {sent} of 2 mouse events (error {Marshal.GetLastPInvokeError()})",
                "UIPI blocks input into a process with a higher integrity level, and SendInput needs an interactive session (facts win.session.uipi, win.session.interactive)");
    }
}
