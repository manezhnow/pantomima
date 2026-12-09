using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices.Marshalling;
using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Platform.Windows.Native;

namespace Pantomima.Platform.Windows;

/// The Windows adapter over UI Automation. Reads a window's whole control-view subtree in one
/// cross-process call (ElementFromHandleBuildCache with a Subtree CacheRequest of only the asked
/// properties); acts only through patterns, so the cursor never moves and no window is activated.
/// Never waits for an effect.
public sealed class WindowsPlatform : IPlatform
{
    private readonly IUIAutomation _uia;
    private readonly IUIAutomation2? _uia2;
    private readonly IUIAutomationCondition _controlView;
    private readonly Dictionary<(ReadField, TreeScope), IUIAutomationCacheRequest> _requests = [];
    private readonly ConcurrentDictionary<int, Process> _children = new();
    private IUIAutomationCacheRequest? _clickProbe;
    private IUIAutomationCacheRequest? _fillProbe;

    public WindowsPlatform() : this(autoSetFocus: false)
    {
    }

    /// autoSetFocus: true only in the test that proves UIA's default steals the foreground.
    internal WindowsPlatform(bool autoSetFocus)
    {
        // Physical pixels everywhere: UIA bounds, GetWindowRect and PrintWindow then agree.
        User32.SetProcessDpiAwarenessContext(User32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        // The adapter's calls run on whatever thread the engine uses: join (or create) the
        // multithreaded apartment, so every thread without its own apartment is in it implicitly.
        // S_FALSE (already in it) and RPC_E_CHANGED_MODE (an STA thread) are both fine for UIA.
        _ = Ole32.CoInitializeEx(0, Ole32.COINIT_MULTITHREADED);
        _uia = Create(Ole32.CLSID_CUIAutomation8) ?? Create(Ole32.CLSID_CUIAutomation) // CUIAutomation8: Windows 8+, has timeouts
            ?? throw new PlatformException(PlatformFailure.Other, "could not create the UI Automation client (CoCreateInstance failed)");
        _uia2 = _uia as IUIAutomation2;
        // UIA's default is to set focus to the element before every pattern call (Invoke, SetValue,
        // Toggle, ...). Focusing an element of a background window activates that window, so every
        // action stole the foreground. Off: actions must never activate or focus the window (SPEC).
        _uia2?.SetAutoSetFocus(autoSetFocus ? 1 : 0);
        _controlView = _uia.GetControlViewCondition();
    }

    private static IUIAutomation? Create(Guid clsid)
    {
        var iid = typeof(IUIAutomation).GUID;
        return Ole32.CoCreateInstance(clsid, 0, Ole32.CLSCTX_INPROC_SERVER, iid, out var p) < 0 || p == 0 ? null : Ole32.Wrap<IUIAutomation>(p);
    }

    public string Name => "windows";

    public IReadOnlyList<string> Capabilities { get; } =
    [
        "hello", "app.launch", "app.attach", "app.close", "snapshot", "locator.count", "locator.click", "locator.fill",
        "locator.expect", "window.screenshot", "system.foreground", "driver.stats",
    ];

    // --- processes -------------------------------------------------------------------------------

    public int Start(string path, IReadOnlyList<string> args)
    {
        if (!File.Exists(path)) throw new PlatformException(PlatformFailure.AppNotFound, $"no such file: {path}");
        var psi = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            // The driver's stdin/stdout carry the protocol: the app must not inherit them (anything
            // it printed would corrupt the stream). Its stdout is drained and dropped; stderr is shared.
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(path)),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            var p = Process.Start(psi) ?? throw new PlatformException(PlatformFailure.Other, $"could not start {path}");
            p.OutputDataReceived += static (_, _) => { };
            p.BeginOutputReadLine();
            _children[p.Id] = p;
            return p.Id;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new PlatformException(PlatformFailure.Other, $"could not start {path}: {e.Message}", null, e);
        }
    }

    public bool IsRunning(int pid)
    {
        try
        {
            if (_children.TryGetValue(pid, out var child)) return !child.HasExited;
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return true; // exists, but we may not query it
        }
    }

    public bool HasWindow(int pid, TimeSpan budget) => TopLevel.VisibleUnownedWindows(pid).Count > 0;

    public void RequestClose(int pid)
    {
        foreach (var hwnd in TopLevel.VisibleUnownedWindows(pid)) User32.PostMessageW(hwnd, User32.WM_CLOSE, 0, 0);
    }

    public void Kill(int pid)
    {
        try
        {
            if (_children.TryRemove(pid, out var child)) child.Kill();
            else
            {
                using var p = Process.GetProcessById(pid);
                p.Kill();
            }
        }
        catch (ArgumentException) { /* gone */ }
        catch (InvalidOperationException) { /* gone */ }
        catch (System.ComponentModel.Win32Exception) { /* exiting */ }
    }

    // --- reading ---------------------------------------------------------------------------------

    /// UIA's connection and transaction timeouts follow the caller's remaining deadline.
    private void SetTimeouts(TimeSpan budget)
    {
        if (_uia2 is null) return;
        var ms = (uint)Math.Clamp(budget.TotalMilliseconds, 100, 60_000);
        _uia2.SetConnectionTimeout(ms);
        _uia2.SetTransactionTimeout(ms);
    }

    /// One cached CacheRequest per (fields, scope): only the asked properties, in the control view.
    private IUIAutomationCacheRequest Request(ReadField fields, TreeScope scope)
    {
        if (_requests.TryGetValue((fields, scope), out var r)) return r;
        r = _uia.CreateCacheRequest();
        r.AddProperty(Ids.ControlType);
        if ((fields & (ReadField.Name | ReadField.Value)) != 0) r.AddProperty(Ids.Name); // a Text's value is its name
        if ((fields & ReadField.TestId) != 0) r.AddProperty(Ids.AutomationId);
        if ((fields & ReadField.Value) != 0) r.AddProperty(Ids.ValueValue);
        if ((fields & ReadField.Enabled) != 0) r.AddProperty(Ids.IsEnabled);
        if ((fields & ReadField.Checked) != 0) r.AddProperty(Ids.ToggleState);
        if ((fields & ReadField.Bounds) != 0) r.AddProperty(Ids.BoundingRectangle);
        if ((fields & ReadField.Focused) != 0) r.AddProperty(Ids.HasKeyboardFocus);
        if ((fields & ReadField.Offscreen) != 0) r.AddProperty(Ids.IsOffscreen);
        if ((fields & ReadField.Selected) != 0) r.AddProperty(Ids.SelectionItemIsSelected);
        if ((fields & ReadField.Expanded) != 0) r.AddProperty(Ids.ExpandCollapseState);
        r.SetTreeScope(scope);
        r.SetTreeFilter(_controlView);
        _requests[(fields, scope)] = r;
        return r;
    }

    public RawTree ReadTree(int pid, ReadSpec spec, TimeSpan budget)
    {
        if (!IsRunning(pid)) throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");
        SetTimeouts(budget);
        var scope = spec.MaxDepth == 0 ? TreeScope.Element : TreeScope.Subtree;
        var request = Request(spec.Fields, scope);
        var windows = new List<RawNode>();
        var count = 0;
        var truncated = false;
        foreach (var hwnd in TopLevel.VisibleUnownedWindows(pid))
        {
            IUIAutomationElement window;
            try
            {
                // One cross-process call for the whole window.
                window = Uia.Call("ElementFromHandleBuildCache", () => _uia.ElementFromHandleBuildCache(hwnd, request));
            }
            catch (PlatformException e) when (e.Failure == PlatformFailure.Gone)
            {
                continue; // the window closed between EnumWindows and the read
            }
            windows.Add(Build(pid, window, spec, 0, ref count, ref truncated));
            if (truncated) break;
        }
        return new RawTree(ProcessName(pid), windows) { Truncated = truncated };
    }

    public RawNode ReadNode(NodeId node, ReadSpec spec, TimeSpan budget)
    {
        SetTimeouts(budget);
        var id = Node(node);
        var fresh = Uia.Call("BuildUpdatedCache", () => id.Element.BuildUpdatedCache(Request(spec.Fields, TreeScope.Element)));
        var count = 0;
        var truncated = false;
        var raw = Build(id.Pid, fresh, spec with { MaxDepth = 0 }, 0, ref count, ref truncated);
        return new RawNode
        {
            Id = node, Role = raw.Role, Name = raw.Name, TestId = raw.TestId, Value = raw.Value, Enabled = raw.Enabled, Checked = raw.Checked,
            Bounds = raw.Bounds, Focused = raw.Focused, Offscreen = raw.Offscreen, Selected = raw.Selected, Expanded = raw.Expanded,
        };
    }

    /// A node and its subtree from an element whose subtree is already cached: no cross-process
    /// calls here.
    private static RawNode Build(int pid, IUIAutomationElement e, ReadSpec spec, int depth, ref int count, ref bool truncated)
    {
        var controlType = Cached<int>(e, Ids.ControlType) ?? 0;
        var role = UiaRoles.Map(controlType);
        var n = new RawNode { Id = new UiaNodeId(pid, e, controlType), Role = role };
        count++;
        var name = spec.Has(ReadField.Name) || spec.Has(ReadField.Value) ? CachedRef<string>(e, Ids.Name) : null;
        if (spec.Has(ReadField.Name)) n.Name = string.IsNullOrEmpty(name) ? null : name;
        if (spec.Has(ReadField.TestId)) n.TestId = CachedRef<string>(e, Ids.AutomationId) is { Length: > 0 } id ? id : null;
        if (spec.Has(ReadField.Value)) n.Value = controlType == UiaRoles.Text ? name : CachedRef<string>(e, Ids.ValueValue);
        if (spec.Has(ReadField.Enabled)) n.Enabled = Cached<bool>(e, Ids.IsEnabled);
        if (spec.Has(ReadField.Checked)) n.Checked = Cached<int>(e, Ids.ToggleState) switch { 0 => false, 1 => true, _ => null };
        if (spec.Has(ReadField.Focused)) n.Focused = Cached<bool>(e, Ids.HasKeyboardFocus);
        if (spec.Has(ReadField.Offscreen)) n.Offscreen = Cached<bool>(e, Ids.IsOffscreen);
        if (spec.Has(ReadField.Selected)) n.Selected = Cached<bool>(e, Ids.SelectionItemIsSelected);
        if (spec.Has(ReadField.Expanded)) n.Expanded = Cached<int>(e, Ids.ExpandCollapseState) switch { 0 => false, 1 or 2 => true, _ => null };
        if (spec.Has(ReadField.Bounds) && CachedRect(e) is { } r) n.Bounds = new Bounds(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

        if (spec.MaxDepth is { } max && depth >= max) return n;
        IUIAutomationElementArray? kids;
        try
        {
            kids = e.GetCachedChildren();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            kids = null; // no children were cached
        }
        if (kids is null) return n;
        var length = kids.GetLength();
        for (var i = 0; i < length; i++)
        {
            if (spec.MaxNodes is { } maxNodes && count >= maxNodes)
            {
                truncated = true;
                break;
            }
            n.Children.Add(Build(pid, kids.GetElement(i), spec, depth + 1, ref count, ref truncated));
        }
        return n;
    }

    /// A cached property, or null when the element does not support it (UIA answers with its
    /// ReservedNotSupportedValue, an IUnknown) or it was not cached.
    private static object? CachedObject(IUIAutomationElement e, int property)
    {
        ComVariant v;
        try
        {
            v = e.GetCachedPropertyValue(property);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null;
        }
        using (v)
        {
            return v.VarType switch
            {
                System.Runtime.InteropServices.VarEnum.VT_BSTR => v.As<string>(),
                System.Runtime.InteropServices.VarEnum.VT_BOOL => v.As<bool>(),
                System.Runtime.InteropServices.VarEnum.VT_I4 => v.As<int>(),
                _ => null, // VT_EMPTY, the not-supported IUnknown, or a type the adapter never asks for
            };
        }
    }

    private static T? Cached<T>(IUIAutomationElement e, int property) where T : struct => CachedObject(e, property) is T t ? t : null;

    private static T? CachedRef<T>(IUIAutomationElement e, int property) where T : class => CachedObject(e, property) as T;

    /// The cached bounding rectangle in physical pixels, or null when it was not cached.
    private static UiaRect? CachedRect(IUIAutomationElement e)
    {
        try
        {
            return e.GetCachedBoundingRectangle();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static UiaNodeId Node(NodeId node) => node as UiaNodeId ?? throw new ArgumentException("not a Windows node", nameof(node));

    private static string ProcessName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch (ArgumentException)
        {
            throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");
        }
    }

    // --- actions ---------------------------------------------------------------------------------

    /// Semantic routes only, in SPEC order: Invoke, Toggle, SelectionItem.Select, ExpandCollapse.
    public Delivered Click(NodeId node, TimeSpan budget)
    {
        SetTimeouts(budget);
        var id = Node(node);
        _clickProbe ??= Probe(Ids.IsInvokePatternAvailable, Ids.IsTogglePatternAvailable, Ids.IsSelectionItemPatternAvailable,
            Ids.IsExpandCollapsePatternAvailable, Ids.ToggleState, Ids.ExpandCollapseState);
        // One call reads which patterns the element has and its current toggle/expand state.
        var e = Uia.Call("BuildUpdatedCache", () => id.Element.BuildUpdatedCache(_clickProbe));
        bool Has(int property) => Cached<bool>(e, property) == true;

        if (Has(Ids.IsInvokePatternAvailable))
        {
            Uia.Call("Invoke", () => Pattern<IUIAutomationInvokePattern>(e, Ids.InvokePattern).Invoke());
            return new Delivered(Route.Invoke, null);
        }
        if (Has(Ids.IsTogglePatternAvailable))
        {
            var before = Cached<int>(e, Ids.ToggleState);
            Uia.Call("Toggle", () => Pattern<IUIAutomationTogglePattern>(e, Ids.TogglePattern).Toggle());
            Proof? proof = before switch
            {
                0 => new Proof(node, ProofField.Checked, "true"),
                1 => new Proof(node, ProofField.Checked, "false"),
                _ => null, // from indeterminate the next state is the provider's choice
            };
            return new Delivered(Route.Toggle, proof);
        }
        if (Has(Ids.IsSelectionItemPatternAvailable))
        {
            Uia.Call("Select", () => Pattern<IUIAutomationSelectionItemPattern>(e, Ids.SelectionItemPattern).Select());
            return new Delivered(Route.Select, new Proof(node, ProofField.Selected, "true"));
        }
        if (Has(Ids.IsExpandCollapsePatternAvailable))
        {
            var state = Cached<int>(e, Ids.ExpandCollapseState);
            if (state == 3) throw new PlatformException(PlatformFailure.NoRoute, "a leaf node: ExpandCollapse has nothing to do");
            var pattern = Pattern<IUIAutomationExpandCollapsePattern>(e, Ids.ExpandCollapsePattern);
            var expand = state == 0;
            Uia.Call(expand ? "Expand" : "Collapse", () => { if (expand) pattern.Expand(); else pattern.Collapse(); });
            return new Delivered(Route.Expand, new Proof(node, ProofField.Expanded, expand ? "true" : "false"));
        }
        throw new PlatformException(PlatformFailure.NoRoute,
            $"control type {id.ControlType} has none of the Invoke, Toggle, SelectionItem or ExpandCollapse patterns",
            "this element can only be clicked with pointer input, which the spike does not do");
    }

    /// A cache request for some properties of one element.
    private IUIAutomationCacheRequest Probe(params int[] properties)
    {
        var r = _uia.CreateCacheRequest();
        foreach (var p in properties) r.AddProperty(p);
        r.SetTreeScope(TreeScope.Element);
        return r;
    }

    public Delivered Fill(NodeId node, string value, TimeSpan budget)
    {
        SetTimeouts(budget);
        var id = Node(node);
        _fillProbe ??= Probe(Ids.IsValuePatternAvailable, Ids.ValueIsReadOnly);
        var e = Uia.Call("BuildUpdatedCache", () => id.Element.BuildUpdatedCache(_fillProbe));
        if (Cached<bool>(e, Ids.IsValuePatternAvailable) != true)
            throw new PlatformException(PlatformFailure.NoRoute, $"control type {id.ControlType} has no Value pattern");
        if (Cached<bool>(e, Ids.ValueIsReadOnly) == true)
            throw new PlatformException(PlatformFailure.NotActionable, "the element's value is read-only");
        Uia.Call("SetValue", () => Pattern<IUIAutomationValuePattern>(e, Ids.ValuePattern).SetValue(value));
        return new Delivered(Route.Value, new Proof(node, ProofField.Value, value));
    }

    private static T Pattern<T>(IUIAutomationElement e, int patternId) where T : class
    {
        var iid = typeof(T).GUID;
        var p = Uia.Call("GetCurrentPatternAs", () => e.GetCurrentPatternAs(patternId, iid));
        if (p == 0) throw new PlatformException(PlatformFailure.NoRoute, $"pattern {patternId} is not available");
        return Ole32.Wrap<T>(p);
    }

    // --- screenshot, foreground, stats --------------------------------------------------------------

    public Png Screenshot(int pid, TimeSpan budget)
    {
        var windows = TopLevel.VisibleUnownedWindows(pid);
        if (windows.Count == 0) throw new PlatformException(PlatformFailure.Other, $"pid {pid} has no visible window");
        return WindowCapture.Capture(windows[0]); // EnumWindows order: the frontmost first
    }

    public ForegroundInfo Foreground()
    {
        var hwnd = User32.GetForegroundWindow();
        uint pid = 0;
        if (hwnd != IntPtr.Zero) User32.GetWindowThreadProcessId(hwnd, out pid);
        User32.GetCursorPos(out var at);
        return new ForegroundInfo((int)pid, hwnd == IntPtr.Zero ? "" : TopLevel.Title(hwnd), at.X, at.Y);
    }

    public SelfStats Stats()
    {
        using var me = Process.GetCurrentProcess();
        return new SelfStats(me.WorkingSet64, me.HandleCount);
    }
}
