using System.Diagnostics;
using System.Globalization;
using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS;

/// The macOS adapter over the Accessibility (AX) API (ADR 0006, phase 4; ported from spike N). Every
/// port call runs on one platform thread (<see cref="MacThread"/>) with the AX messaging timeout set
/// from the call's budget (rule 21). Reads take one AX message per element; actions are AX actions or
/// attribute writes that never move the cursor or activate an app (rule 22), apart from Focus, whose
/// purpose is the keyboard focus. Never waits for an effect: the engine re-reads the proof. Every AX
/// failure leaves as a <see cref="PlatformException"/> (<see cref="Ax"/>, rule 4).
public sealed partial class MacPlatform : IPlatform, ICapture, IItemLookup, IDisposable
{
    /// The most text a probe returns: `expect text` needs no more.
    private const int MaxProbeText = 64 * 1024;

    private readonly MacThread _thread = new();
    private readonly AxTreeReader _reader = new();
    private readonly SortedDictionary<long, List<CFRef>> _held = [];
    private readonly CFRef _systemWide;

    public MacPlatform()
    {
        _systemWide = _thread.Run(() => new CFRef(AX.AXUIElementCreateSystemWide()));
    }

    /// The platform thread, for the input half of the adapter: its AXObserver for AXEventProcessed
    /// goes on this run loop, and its calls run here too.
    internal MacThread Thread => _thread;

    public Conventions Conventions { get; } = new("macos", ModifierKey.Command, CoordinateUnits.Points);

    public ICapture? Capture => this;

    public IItemLookup? Items => this;

    public IReadOnlyList<PermissionMissing> MissingPermissions() => MacPermissions.Missing();

    // --- reading ---------------------------------------------------------------------------------

    /// Fact mac.ax.messaging-timeout: the timeout set on the system-wide element is the one every AX
    /// call of this process uses. It follows the caller's remaining deadline (rule 21).
    private void SetTimeout(Budget b)
    {
        var seconds = (float)Math.Clamp(b.Remaining.TotalSeconds, 0.1, 30);
        Ax.Call("AXUIElementSetMessagingTimeout", () => AX.AXUIElementSetMessagingTimeout(_systemWide.Handle, seconds));
    }

    /// The app's windows, frontmost first (AXWindows is ordered front to back), without minimized ones,
    /// and, once it has a window, its menus: an open pop-up or context menu first (on top of the windows;
    /// fact mac.menu.layer-101) and the menu bar last (fact mac.menu.bar-on-app). Only the target app is
    /// asked: never every app of the desktop (fact mac.ax.roots-all-apps).
    public IReadOnlyList<NodeId> Roots(int pid, Epoch e, Budget b) => _thread.Run(() =>
    {
        RequireProcess(pid);
        SetTimeout(b);
        var roots = new List<NodeId>();
        foreach (var w in Windows(pid))
        {
            var handle = w.Handle;
            if (Bool(handle, AX.Minimized, "AXMinimized") == true)
            {
                w.Dispose();
                continue;
            }
            Track(e, w);
            roots.Add(new AxNodeId(pid, w, "AXWindow", null, e));
        }
        // Without a window the app has not started yet: launch waits for one (Automation.Launch).
        if (roots.Count == 0) return (IReadOnlyList<NodeId>)roots;
        using var app = new CFRef(AX.AXUIElementCreateApplication(pid));
        var menus = new List<NodeId>();
        // The menu is an AXMenu child of the app, not of a window; the window list says whether to look.
        if (WindowList.MenuOpen(pid))
        {
            using var children = Copy(app.Handle, AX.Children, "AXChildren");
            foreach (var child in children is null ? [] : CF.Items(children.Handle).Where(AX.IsElement))
            {
                using var role = Copy(child, AX.Role, "AXRole");
                if (CF.ToStringOrNull(role?.Handle ?? IntPtr.Zero) != "AXMenu") continue;
                var menu = CFRef.Retain(child);
                Track(e, menu);
                menus.Add(new AxNodeId(pid, menu, "AXMenu", null, e));
            }
        }
        if (Copy(app.Handle, AX.MenuBar, "AXMenuBar") is { } bar)
        {
            Track(e, bar);
            roots.Add(new AxNodeId(pid, bar, "AXMenuBar", null, e));
        }
        return (IReadOnlyList<NodeId>)[.. menus, .. roots];
    });

    public ReadResult Read(NodeId at, ReadSpec spec, Epoch e, Budget b) => _thread.Run(() =>
    {
        SetTimeout(b);
        return _reader.Read(Node(at), spec, e, b, r => Track(e, r));
    });

    /// Disposes the AX elements of reads older than `olderThan`: CFRelease now, not when the GC gets
    /// to them (ADR 0006, risk "Утечки COM и CF").
    public void Release(Epoch olderThan) => _thread.Run(() =>
    {
        foreach (var epoch in _held.Keys.Where(k => k < olderThan.Value).ToList())
        {
            foreach (var r in _held[epoch]) r.Dispose();
            _held.Remove(epoch);
        }
    });

    /// AX elements still held, for the soak test.
    internal int Held => _thread.Run(() => _held.Values.Sum(l => l.Count));

    private void Track(Epoch e, CFRef r)
    {
        if (!_held.TryGetValue(e.Value, out var list)) _held[e.Value] = list = [];
        list.Add(r);
    }

    private static AxNodeId Node(NodeId node) =>
        node as AxNodeId ?? throw new PlatformException(PlatformFailure.Other, $"{node} is not a macOS node");

    private static void RequireProcess(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");
        }
    }

    /// The app's AX windows (+1 each); none when the app has no AXWindows (yet).
    private static List<CFRef> Windows(int pid)
    {
        using var app = new CFRef(AX.AXUIElementCreateApplication(pid));
        using var windows = Copy(app.Handle, AX.Windows, "AXWindows");
        if (windows is null) return [];
        return CF.Items(windows.Handle).Where(AX.IsElement).Select(CFRef.Retain).ToList();
    }

    /// An attribute's value (+1), or null when the element has none.
    private static CFRef? Copy(IntPtr element, IntPtr attribute, string what)
    {
        var value = IntPtr.Zero;
        var code = Ax.Code(what, () => AX.AXUIElementCopyAttributeValue(element, attribute, out value));
        if (code is AXError.NoValue or AXError.AttributeUnsupported) return null;
        if (code != AXError.Success) throw Ax.Translate(what, code);
        return new CFRef(value);
    }

    private static bool? Bool(IntPtr element, IntPtr attribute, string what)
    {
        using var v = Copy(element, attribute, what);
        return v is null ? null : CF.ToBool(v.Handle);
    }

    private static string? Text(IntPtr element, IntPtr attribute, string what)
    {
        using var v = Copy(element, attribute, what);
        return v is null ? null : CF.ToText(v.Handle);
    }

    // --- actions ---------------------------------------------------------------------------------

    public Delivered Invoke(NodeId n, SemanticOp op, Budget b) => _thread.Run(() =>
    {
        SetTimeout(b);
        var id = Node(n);
        return op switch
        {
            ActivateOp => Activate(id),
            SetValueOp v => SetValue(id, v.Value),
            FocusOp => Focus(id),
            _ => throw new PlatformException(PlatformFailure.Unsupported, $"{op} is not a semantic operation of this adapter"),
        };
    });

    /// AXPress, else AXPick, else a settable AXSelected. A checkbox press is proven by its flipped
    /// AXValue; other routes by nothing a re-read could check (fact mac.ax.press-silent-noop: the
    /// engine never takes the success code for an effect).
    private static Delivered Activate(AxNodeId id)
    {
        var e = id.Element.Handle;
        var actions = ActionNames(e);
        if (actions.Contains("AXPress"))
        {
            Proof? proof = null;
            if (AxRoles.HasCheckedValue(id.AxRole, id.AxSubrole))
            {
                using var v = Copy(e, AX.Value, "AXValue");
                proof = (v is null ? null : CF.ToDouble(v.Handle)) switch
                {
                    0 => new Proof(id, ProofField.Checked, "true"),
                    1 => new Proof(id, ProofField.Checked, "false"),
                    _ => null,
                };
            }
            if (AxRoles.IsMenuItem(id.AxRole)) PressMenuItem(e);
            else Press(e, AX.Press, "AXPress");
            return proof is null ? Delivered.Unprovable(Route.Press) : Delivered.Proven(Route.Press, proof);
        }
        if (actions.Contains("AXPick"))
        {
            Press(e, AX.Pick, "AXPick");
            return Delivered.Unprovable(Route.Select);
        }
        if (Settable(e, AX.Selected, "AXSelected"))
        {
            // Fact mac.ax.no-action-items: the write can succeed and change nothing; the proof catches it.
            Ax.Call("set AXSelected", () => AX.AXUIElementSetAttributeValue(e, AX.Selected, CF.True));
            return Delivered.Proven(Route.Select, new Proof(id, ProofField.Selected, "true"));
        }
        throw new PlatformException(PlatformFailure.NoSemanticRoute,
            $"{id.Describe()} offers none of AXPress, AXPick or a settable AXSelected (its actions: {string.Join(", ", actions.Order(StringComparer.Ordinal))})",
            "this element can only be clicked with pointer input");
    }

    /// Fact mac.ax.press-unknown-outcome: a press that opens a menu, sheet or modal runs the app's modal
    /// loop before the call returns and times out (-25204) or fails to build the reply (-25205) although
    /// it happened. Delivered with an unknown outcome; pressing again would open a second one.
    /// Fact mac.menu.press-tracks: AXPress on a menu bar item or on an item of an open menu runs AppKit's
    /// menu tracking before the reply, so it blocks until the messaging timeout (the caller's whole
    /// budget) and answers -25204 although the menu opened or the item ran. The press gets a short
    /// timeout of its own on this element; its outcome stays unknown, and the effect is the app's to show.
    private static void PressMenuItem(IntPtr element)
    {
        Ax.Call("AXUIElementSetMessagingTimeout", () => AX.AXUIElementSetMessagingTimeout(element, MenuPressTimeoutSeconds));
        try
        {
            Press(element, AX.Press, "AXPress");
        }
        finally
        {
            // 0: the element follows the process-wide timeout again.
            Ax.Code("AXUIElementSetMessagingTimeout", () => AX.AXUIElementSetMessagingTimeout(element, 0));
        }
    }

    private const float MenuPressTimeoutSeconds = 0.25f;

    private static void Press(IntPtr element, IntPtr action, string name)
    {
        var code = Ax.Code(name, () => AX.AXUIElementPerformAction(element, action));
        if (code is AXError.Success or AXError.CannotComplete or AXError.AttributeUnsupported) return;
        throw Ax.Translate(name, code);
    }

    /// AXValue, as a number when the element holds a number (a slider), else as text. Proven by the
    /// value read back (fact mac.ax.value-fill: the write may not reach the app's change handlers).
    private static Delivered SetValue(AxNodeId id, string value)
    {
        var e = id.Element.Handle;
        if (!Settable(e, AX.Value, "AXValue"))
            throw new PlatformException(PlatformFailure.NotActionable, $"the AXValue of {id.Describe()} is not settable");
        using var current = Copy(e, AX.Value, "AXValue");
        var numeric = current is not null && CF.IsNumber(current.Handle);
        CFRef written;
        if (numeric)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                throw new PlatformException(PlatformFailure.NotActionable, $"{id.Describe()} holds a number; '{value}' is not one");
            written = CF.Number(d);
        }
        else written = CF.String(value);
        using (written)
        {
            var handle = written.Handle;
            Ax.Call("set AXValue", () => AX.AXUIElementSetAttributeValue(e, AX.Value, handle));
        }
        return Delivered.Proven(Route.Value, new Proof(id, ProofField.Value, value));
    }

    /// The keyboard focus, which needs the app in front: AXFrontmost on the app, AXRaise and AXMain on
    /// the element's window, then AXFocused on the element. The only operation that changes the
    /// foreground, as the port says.
    private static Delivered Focus(AxNodeId id)
    {
        var e = id.Element.Handle;
        using (var app = new CFRef(AX.AXUIElementCreateApplication(id.Pid)))
        {
            var a = app.Handle;
            Ax.Call("set AXFrontmost", () => AX.AXUIElementSetAttributeValue(a, AX.Frontmost, CF.True));
        }
        using (var window = id.AxRole == "AXWindow" ? CFRef.Retain(e) : Copy(e, AX.Window, "AXWindow"))
        {
            if (window is not null)
            {
                var w = window.Handle;
                Press(w, AX.Raise, "AXRaise");
                // Not every window can become main (panels): that is no failure of the focus.
                _ = Ax.Code("set AXMain", () => AX.AXUIElementSetAttributeValue(w, AX.Main, CF.True));
            }
        }
        if (id.AxRole != "AXWindow")
            Ax.Call("set AXFocused", () => AX.AXUIElementSetAttributeValue(e, AX.Focused, CF.True));
        return Delivered.Proven(Route.Focus, new Proof(id, ProofField.Focused, "true"));
    }

    private static HashSet<string> ActionNames(IntPtr element)
    {
        var names = IntPtr.Zero;
        var code = Ax.Code("AXUIElementCopyActionNames", () => AX.AXUIElementCopyActionNames(element, out names));
        if (code is AXError.NoValue or AXError.AttributeUnsupported or AXError.ActionUnsupported) return [];
        if (code != AXError.Success) throw Ax.Translate("AXUIElementCopyActionNames", code);
        using var n = new CFRef(names);
        return CF.Items(names).Select(CF.ToStringOrNull).OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    private static bool Settable(IntPtr element, IntPtr attribute, string name)
    {
        var settable = false;
        var code = Ax.Code("AXUIElementIsAttributeSettable " + name, () => AX.AXUIElementIsAttributeSettable(element, attribute, out settable));
        if (code is AXError.NoValue or AXError.AttributeUnsupported) return false;
        if (code != AXError.Success) throw Ax.Translate("AXUIElementIsAttributeSettable " + name, code);
        return settable;
    }

    // --- probe -----------------------------------------------------------------------------------

    /// A popup button or combobox holds its option in AXValue (its menu, and so its children, exist
    /// only while open: fact mac.menu.options-only-open); lists and tables in AXSelectedChildren or
    /// AXSelectedRows. Text is the AXValue string of a text element.
    public Observed Probe(NodeId n, ProbeQuery q, Budget b) => _thread.Run(() =>
    {
        SetTimeout(b);
        var id = Node(n);
        var e = id.Element.Handle;
        switch (q)
        {
            case ProbeQuery.SelectedItems when id.AxRole is "AXPopUpButton" or "AXComboBox":
                return Text(e, AX.Value, "AXValue") is { Length: > 0 } option ? new Observed([option]) : Observed.None;
            case ProbeQuery.SelectedItems:
                using (var selected = Copy(e, AX.SelectedChildren, "AXSelectedChildren") ?? Copy(e, AX.SelectedRows, "AXSelectedRows"))
                {
                    if (selected is null) return Observed.None;
                    return new Observed(CF.Items(selected.Handle).Where(AX.IsElement).Select(ItemName).ToList());
                }
            case ProbeQuery.Text:
                using (var v = Copy(e, AX.Value, "AXValue"))
                {
                    if (v is null || CF.ToStringOrNull(v.Handle) is not { } text) return Observed.None;
                    return new Observed([text.Length > MaxProbeText ? text[..MaxProbeText] : text]);
                }
            default:
                return Observed.None;
        }
    });

    private static string ItemName(IntPtr item) =>
        Text(item, AX.Title, "AXTitle") is { Length: > 0 } t ? t
        : Text(item, AX.Description, "AXDescription") is { Length: > 0 } d ? d
        : Text(item, AX.Value, "AXValue") ?? "";

    // --- foreground and focus ----------------------------------------------------------------------

    public ForegroundInfo Foreground() => _thread.Run(() =>
    {
        SetTimeout(Budget.FromMilliseconds(1000));
        var (pid, window) = FrontApp();
        var title = "";
        if (window is not null)
        {
            using (window) title = Text(window.Handle, AX.Title, "AXTitle") ?? "";
        }
        else if (pid != 0) title = WindowList.FrontTitle(pid) ?? "";
        var (x, y) = Cursor();
        return new ForegroundInfo(pid, title, x, y);
    });

    /// The focused app's focused window: keys go there (rule 16).
    public FocusedWindow? FocusedWindow() => _thread.Run(() =>
    {
        SetTimeout(Budget.FromMilliseconds(1000));
        var (pid, window) = FrontApp();
        return pid == 0 || window is null ? null : new FocusedWindow(pid, new AxNodeId(pid, window, "AXWindow", null, default));
    });

    /// The frontmost app and its focused window (+1, or null). Fact mac.ax.focused-application:
    /// AXFocusedApplication may answer -25204; then the owner of the front window of layer 0 is the app.
    private (int Pid, CFRef? Window) FrontApp()
    {
        var pid = 0;
        try
        {
            using var app = Copy(_systemWide.Handle, AX.FocusedApplication, "AXFocusedApplication");
            if (app is not null)
            {
                var a = app.Handle;
                var p = 0;
                Ax.Call("AXUIElementGetPid", () => AX.AXUIElementGetPid(a, out p));
                pid = p;
            }
        }
        catch (PlatformException x) when (x.Failure is PlatformFailure.Busy or PlatformFailure.Other or PlatformFailure.Gone)
        {
            pid = 0;
        }
        if (pid == 0) pid = WindowList.FrontOwner() ?? 0;
        if (pid == 0) return (0, null);
        try
        {
            using var app = new CFRef(AX.AXUIElementCreateApplication(pid));
            return (pid, Copy(app.Handle, AX.FocusedWindow, "AXFocusedWindow"));
        }
        catch (PlatformException x) when (x.Failure is PlatformFailure.Busy or PlatformFailure.Other or PlatformFailure.Gone)
        {
            return (pid, null);
        }
    }

    /// The cursor in global points, top-left origin: the same space as AX frames.
    private static (int X, int Y) Cursor()
    {
        using var evt = new CFRef(CG.CGEventCreate(IntPtr.Zero));
        if (evt.IsInvalid) return (0, 0);
        var at = CG.CGEventGetLocation(evt.Handle);
        return ((int)Math.Round(at.X), (int)Math.Round(at.Y));
    }

    // --- capture ---------------------------------------------------------------------------------

    /// The app's front window by its CGWindowID, without bringing it forward. Without Screen Recording
    /// the OS answers with an empty image or the wallpaper, not an error, so the permission is checked
    /// first (fact mac.tcc.screen-recording).
    public Png Window(int pid, Budget b) => _thread.Run(() =>
    {
        if (!MacPermissions.HasScreenRecording())
            throw new PlatformException(PlatformFailure.PermissionDenied, "no Screen Recording permission: window images would be empty", MacPermissions.ScreenRecordingHint);
        RequireProcess(pid);
        SetTimeout(b);
        var windows = Windows(pid);
        try
        {
            var front = windows.FirstOrDefault() ?? throw new PlatformException(PlatformFailure.Other, $"pid {pid} has no window");
            var h = front.Handle;
            uint windowId = 0;
            Ax.Call("_AXUIElementGetWindow", () => AX._AXUIElementGetWindow(h, out windowId));
            return WindowCapture.Capture(windowId, b);
        }
        finally
        {
            foreach (var w in windows) w.Dispose();
        }
    });

    public void Dispose()
    {
        _thread.Run(() =>
        {
            foreach (var r in _held.Values.SelectMany(l => l)) r.Dispose();
            _held.Clear();
            _systemWide.Dispose();
        });
        _thread.Dispose();
    }
}
