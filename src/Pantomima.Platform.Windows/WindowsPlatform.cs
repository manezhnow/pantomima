using System.Diagnostics;
using System.Runtime.InteropServices.Marshalling;
using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Platform.Windows.Native;

namespace Pantomima.Platform.Windows;

/// The Windows adapter over UI Automation (ADR 0006, ported from spike N). Reads a window's whole
/// raw-view subtree in one cross-process call (ElementFromHandleBuildCache with a Subtree
/// CacheRequest of only the asked properties); acts only through patterns with AutoSetFocus off, so
/// the cursor never moves and no window is activated (rule 22). Never waits for an effect: the
/// engine re-reads the proof, because a pattern call's success says nothing (fact
/// win.uia.invoke-silent-noop).
///
/// Raw view, not control view: some WPF UIs (cTrader's Algo view) show their content only there
/// (fact win.uia.raw-view-only-content). Visibility therefore comes from bounds, not IsOffscreen
/// (<see cref="Visibility"/>).
public sealed partial class WindowsPlatform : IPlatform, ICapture, IItemLookup, IPointerInput
{
    private readonly IUIAutomation _uia;
    private readonly IUIAutomation2? _uia2;
    private readonly IUIAutomationCondition _rawView;
    private readonly Dictionary<(ReadField, TreeScope, Selector?, bool), IUIAutomationCacheRequest> _requests = [];

    /// Distinct filters a session asks for are few (one per selector in a test); the cap only keeps a
    /// long session from growing the table without bound.
    private const int MaxCachedRequests = 128;
    private readonly WindowsProcesses _processes;
    private IUIAutomationCacheRequest? _clickProbe;
    private IUIAutomationCacheRequest? _fillProbe;
    private IUIAutomationCacheRequest? _itemProbe;
    private IUIAutomationCacheRequest? _countProbe;

    public WindowsPlatform(WindowsProcesses processes) : this(processes, autoSetFocus: false)
    {
    }

    /// autoSetFocus: true only in the test that proves UIA's default steals the foreground.
    internal WindowsPlatform(WindowsProcesses processes, bool autoSetFocus)
    {
        _processes = processes ?? throw new ArgumentNullException(nameof(processes));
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
        if (_uia2 is { } u2) Uia.Local("SetAutoSetFocus", () => u2.SetAutoSetFocus(autoSetFocus ? 1 : 0));
        _rawView = Uia.Local("GetRawViewCondition", _uia.GetRawViewCondition);
    }

    private static IUIAutomation? Create(Guid clsid)
    {
        var iid = typeof(IUIAutomation).GUID;
        return Ole32.CoCreateInstance(clsid, 0, Ole32.CLSCTX_INPROC_SERVER, iid, out var p) < 0 || p == 0 ? null : Ole32.Wrap<IUIAutomation>(p);
    }

    /// The UIA client and the raw view condition, for tests that read a property the adapter never asks for.
    internal IUIAutomation Client => _uia;

    internal IUIAutomationCondition RawView => _rawView;

    public Conventions Conventions { get; } = new("windows", ModifierKey.Control, CoordinateUnits.PhysicalPixels);

    public ICapture? Capture => this;

    public IKeyboard? Keyboard { get; } = new WindowsKeyboard();
    public IItemLookup? Items => this;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720", Justification = "the port's name for pointer input (ADR 0006)")]
    public IPointerInput? Pointer => this;

    // --- reading ---------------------------------------------------------------------------------

    /// UIA's connection and transaction timeouts follow the caller's remaining deadline.
    /// Fact win.input.dpi: physical pixels on the calling thread. The process default comes from the
    /// driver's manifest and the constructor; a thread can still differ (a host that set its own
    /// awareness, a thread created in another context), and then UIA bounds and SetCursorPos disagree
    /// by the monitor's scale. Cheap: one call when the thread is already per-monitor-v2.
    internal static void EnsurePhysicalPixels()
    {
        if (!User32.AreDpiAwarenessContextsEqual(User32.GetThreadDpiAwarenessContext(), User32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
            User32.SetThreadDpiAwarenessContext(User32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    }

    private void SetTimeouts(Budget budget)
    {
        EnsurePhysicalPixels();
        if (_uia2 is not { } u2) return;
        var ms = (uint)Math.Clamp(budget.Remaining.TotalMilliseconds, 100, 60_000);
        Uia.Local("SetConnectionTimeout", () => u2.SetConnectionTimeout(ms));
        Uia.Local("SetTransactionTimeout", () => u2.SetTransactionTimeout(ms));
    }

    /// One cached CacheRequest per (fields, scope, filter, contentUnread): only the asked properties, in
    /// the raw view, filtered in the app's process when the spec has a filter (fact win.uia.tree-filter).
    private IUIAutomationCacheRequest Request(ReadSpec spec, TreeScope scope)
    {
        var fields = spec.Fields;
        var key = (fields, scope, spec.Filter, spec.ContentUnread);
        if (_requests.TryGetValue(key, out var r)) return r;
        if (_requests.Count >= MaxCachedRequests) _requests.Clear();
        var filter = spec.Filter is { } f && scope != TreeScope.Element ? Filter(f, spec.ContentUnread, spec.Has(ReadField.ItemContainer)) : _rawView;
        r = Uia.Local("CreateCacheRequest", () =>
        {
            var request = _uia.CreateCacheRequest();
            foreach (var property in Properties(fields, spec.ContentUnread)) request.AddProperty(property);
            request.SetTreeScope(scope);
            request.SetTreeFilter(filter);
            return request;
        });
        _requests[key] = r;
        return r;
    }

    /// The UIA properties a read of `fields` caches. Each one costs a cross-process message per element
    /// under an MSAA proxy, so only what the ReadSpec asks for; never LocalizedControlType, and
    /// HasKeyboardFocus only for Focused (fact win.uia.property-cost).
    internal static List<int> Properties(ReadField fields, bool contentUnread = false)
    {
        var p = new List<int> { Ids.ControlType };
        if ((fields & (ReadField.Name | ReadField.Value)) != 0) p.Add(Ids.Name); // a Text's value is its name
        if ((fields & ReadField.TestId) != 0) p.Add(Ids.AutomationId);
        if ((fields & ReadField.Value) != 0) p.Add(Ids.ValueValue);
        if ((fields & ReadField.Enabled) != 0) p.Add(Ids.IsEnabled);
        if ((fields & ReadField.Checked) != 0) p.Add(Ids.ToggleState);
        // Offscreen is computed from bounds; so is which rows a contentUnread read leaves unread.
        if ((fields & (ReadField.Bounds | ReadField.Offscreen)) != 0 || contentUnread) p.Add(Ids.BoundingRectangle);
        // UIA's own flag only breaks a tie between copies on screen by their bounds (fact win.wpf.collapsed-stale-bounds).
        if ((fields & ReadField.Offscreen) != 0) p.Add(Ids.IsOffscreen);
        // An owned window that Win32 does not show is hidden with all it holds (fact win.wpf.hidden-owned-window).
        if ((fields & (ReadField.Offscreen | ReadField.Bounds)) != 0 || contentUnread) p.Add(Ids.NativeWindowHandle);
        if ((fields & ReadField.Focused) != 0) p.Add(Ids.HasKeyboardFocus);
        if ((fields & ReadField.Selected) != 0) p.Add(Ids.SelectionItemIsSelected);
        if ((fields & ReadField.Expanded) != 0) p.Add(Ids.ExpandCollapseState);
        if ((fields & ReadField.ItemContainer) != 0) p.Add(Ids.IsItemContainerPatternAvailable);
        return p;
    }

    /// Raw view AND (the selector's role, name and testId OR an element the read needs for its own
    /// rules). The title bar and the slider stay in the filtered tree so their parts still nest under
    /// them and are left out (facts win.uia.titlebar-chrome, win.wpf.slider-parts); with contentUnread
    /// the rows stay so an off-screen row's cells still nest under it and are left unread.
    private IUIAutomationCondition Filter(Selector selector, bool keepRows, bool keepContainers)
    {
        IUIAutomationCondition? match = null;
        void And(IUIAutomationCondition c) => match = match is null ? c : AndCondition(match, c);
        if (selector.Role is { } role && UiaRoles.ControlTypes(role) is { Count: > 0 } types) And(AnyControlType(types));
        if (selector.Name is { } name) And(StringCondition(Ids.Name, name));
        if (selector.TestId is { } id) And(StringCondition(Ids.AutomationId, id));
        if (match is null) return _rawView;
        var structure = new List<int> { UiaRoles.TitleBar, UiaRoles.Slider };
        if (keepRows) structure.AddRange(UiaRoles.Rows);
        var keep = OrCondition(match, AnyControlType(structure));
        // The engine looks for virtualized items in the containers of the read (IItemLookup).
        if (keepContainers) keep = OrCondition(keep, BoolCondition(Ids.IsItemContainerPatternAvailable, true));
        return AndCondition(_rawView, keep);
    }

    private IUIAutomationCondition AndCondition(IUIAutomationCondition a, IUIAutomationCondition b) =>
        Uia.Local("CreateAndCondition", () => _uia.CreateAndCondition(a, b));

    private IUIAutomationCondition OrCondition(IUIAutomationCondition a, IUIAutomationCondition b) =>
        Uia.Local("CreateOrCondition", () => _uia.CreateOrCondition(a, b));

    private IUIAutomationCondition AnyControlType(IReadOnlyList<int> types)
    {
        IUIAutomationCondition? any = null;
        foreach (var t in types)
        {
            var c = IntCondition(Ids.ControlType, t);
            any = any is null ? c : OrCondition(any, c);
        }
        return any ?? throw new ArgumentException("no control types", nameof(types));
    }

    private IUIAutomationCondition IntCondition(int property, int value)
    {
        var v = ComVariant.Create(value);
        try
        {
            return Uia.Local("CreatePropertyCondition", () => _uia.CreatePropertyCondition(property, v));
        }
        finally
        {
            v.Dispose();
        }
    }

    private IUIAutomationCondition BoolCondition(int property, bool value)
    {
        var v = ComVariant.Create(value);
        try
        {
            return Uia.Local("CreatePropertyCondition", () => _uia.CreatePropertyCondition(property, v));
        }
        finally
        {
            v.Dispose();
        }
    }

    private IUIAutomationCondition StringCondition(int property, string value)
    {
        var v = ComVariant.Create(value);
        try
        {
            return Uia.Local("CreatePropertyCondition", () => _uia.CreatePropertyCondition(property, v));
        }
        finally
        {
            v.Dispose();
        }
    }

    /// The app's visible unowned top-level windows, frontmost first (EnumWindows order). No UIA call:
    /// the window is resolved in the read, in the same cross-process call that caches its subtree.
    public IReadOnlyList<NodeId> Roots(int pid, Epoch e, Budget b)
    {
        if (!_processes.IsRunning(pid)) throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");
        return TopLevel.VisibleUnownedWindows(pid).Select(h => (NodeId)new WindowNodeId(pid, h)).ToList();
    }

    public ReadResult Read(NodeId at, ReadSpec spec, Epoch e, Budget b)
    {
        SetTimeouts(b);
        var request = Request(spec, spec.MaxDepth == 0 ? TreeScope.Element : TreeScope.Subtree);
        var (pid, element) = at switch
        {
            // One cross-process call for the whole window.
            WindowNodeId w => (w.Pid, Uia.Call("ElementFromHandleBuildCache", () => _uia.ElementFromHandleBuildCache(w.Handle, request))),
            UiaNodeId u => (u.Pid, Uia.Call("BuildUpdatedCache", () => u.Element.BuildUpdatedCache(request))),
            _ => throw new ArgumentException("not a Windows node", nameof(at)),
        };
        var count = 0;
        var truncated = false;
        // A window passes its own rect down for visibility; a single element read has no window
        // rect, so offscreen only says whether its bounds are empty.
        var root = Build(pid, element, null, true, null, spec, 0, ref count, ref truncated)
            ?? throw new PlatformException(PlatformFailure.Gone, "the element is a title bar, which reads leave out");
        return new ReadResult(root) { Truncated = truncated };
    }

    /// Native handles are RCWs whose lifetime the GC owns; nothing is cached per epoch yet.
    public void Release(Epoch olderThan)
    {
    }

    /// A node and its subtree from an element whose subtree is already cached: no cross-process
    /// calls here. `window` is the top-level window's rect (null for the window itself, which then
    /// passes its own rect down). Null for a title bar, which reads leave out.
    private static RawNode? Build(int pid, IUIAutomationElement e, UiaRect? window, bool windowShown, UiaRect? clip, ReadSpec spec, int depth, ref int count, ref bool truncated)
    {
        var controlType = Cached<int>(e, Ids.ControlType) ?? 0;
        if (controlType == UiaRoles.TitleBar) return null;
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

        if (spec.Has(ReadField.Selected)) n.Selected = Cached<bool>(e, Ids.SelectionItemIsSelected);
        if (spec.Has(ReadField.ItemContainer)) n.ItemContainer = Cached<bool>(e, Ids.IsItemContainerPatternAvailable);
        if (spec.Has(ReadField.Expanded)) n.Expanded = Cached<int>(e, Ids.ExpandCollapseState) switch { 0 => false, 1 or 2 => true, _ => null };
        var rect = spec.Has(ReadField.Bounds) || spec.Has(ReadField.Offscreen) || spec.ContentUnread ? CachedRect(e) : null;
        if (spec.Has(ReadField.Bounds) && rect is { } r) n.Bounds = new Bounds(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        if (depth == 0 && window is null) window = rect;
        if (depth > 0 && role == Role.Window && Cached<int>(e, Ids.NativeWindowHandle) is { } hwnd and not 0
            && !User32.IsWindowVisible(hwnd))
            windowShown = false;
        // A window is not cut off by its owner: an owned window starts a clip of its own.
        if (role == Role.Window) clip = null;
        var offscreen = Visibility.IsOffscreen(rect, window, windowShown, clip);
        // Only a layout container inside the window passes its bounds down as a clip.
        var childClip = depth > 0 && Visibility.ClipsChildren(role) ? Visibility.Clip(clip, rect) : clip;
        if (spec.Has(ReadField.Offscreen))
        {
            n.Offscreen = offscreen;
            n.ReportedOffscreen = Cached<bool>(e, Ids.IsOffscreen);
        }

        if (spec.MaxDepth is { } max && depth >= max) return n;
        if (spec.ContentUnread && ReadSpec.IsRow(role) && offscreen == true)
        {
            // An off-screen row: its own fields only (fact win.uia.offscreen-win32-rows).
            n.ContentUnread = true;
            return n;
        }
        if (controlType == UiaRoles.Slider) return n; // its Track parts are not the app's UI
        if (CachedChildren(e) is not { } kids) return n;
        var length = Uia.Local("GetLength", kids.GetLength);
        for (var i = 0; i < length; i++)
        {
            if (spec.MaxNodes is { } maxNodes && count >= maxNodes)
            {
                truncated = true;
                break;
            }
            var index = i;
            var kid = Uia.Local("GetElement", () => kids.GetElement(index));
            if (Build(pid, kid, window, windowShown, childClip, spec, depth + 1, ref count, ref truncated) is { } child) n.Children.Add(child);
        }
        return n;
    }

    /// The cached children, or null when none were cached.
    [HandlesComFailures("no cached children is an answer, not a failure")]
    private static IUIAutomationElementArray? CachedChildren(IUIAutomationElement e)
    {
        try
        {
            return e.GetCachedChildren();
        }
        catch (Exception x) when (Uia.IsComFailure(x))
        {
            return null;
        }
    }

    /// A cached property, or null when the element does not support it (UIA answers with its
    /// ReservedNotSupportedValue, an IUnknown) or it was not cached.
    [HandlesComFailures("a property that was not cached or is not supported reads as null")]
    internal static object? CachedObject(IUIAutomationElement e, int property)
    {
        ComVariant v;
        try
        {
            v = e.GetCachedPropertyValue(property);
        }
        catch (Exception x) when (Uia.IsComFailure(x))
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
    [HandlesComFailures("bounds that were not cached read as null")]
    internal static UiaRect? CachedRect(IUIAutomationElement e)
    {
        try
        {
            return e.GetCachedBoundingRectangle();
        }
        catch (Exception x) when (Uia.IsComFailure(x))
        {
            return null;
        }
    }

    /// The element behind a node; a window node is resolved with one call.
    private UiaNodeId Node(NodeId node) => node switch
    {
        UiaNodeId u => u,
        WindowNodeId w => new UiaNodeId(w.Pid, Uia.Call("ElementFromHandle", () => _uia.ElementFromHandle(w.Handle)), 50032 /* Window */),
        _ => throw new ArgumentException("not a Windows node", nameof(node)),
    };

    // --- actions ---------------------------------------------------------------------------------

    public Delivered Invoke(NodeId n, SemanticOp op, Budget b) => op switch
    {
        ActivateOp => Activate(n, b),
        SetValueOp v => SetValue(n, v.Value, b),
        FocusOp => Focus(n, b),
        _ => throw new PlatformException(PlatformFailure.Unsupported, $"{op} is not a semantic operation of this adapter"),
    };

    /// Semantic routes only, in this order: Invoke, Toggle, SelectionItem.Select, ExpandCollapse.
    private Delivered Activate(NodeId node, Budget budget)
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
            try
            {
                Uia.Call("Invoke", () => Pattern<IUIAutomationInvokePattern>(e, Ids.InvokePattern).Invoke());
                return Delivered.Unprovable(Route.Invoke);
            }
            catch (PlatformException x) when (x.Failure == PlatformFailure.NotActionable && Has(Ids.IsSelectionItemPatternAvailable))
            {
                // A row of a read-only WPF DataGrid: Invoke means "begin edit" and fails; Select is
                // its activation (fact win.wpf.virtualized-rows).
            }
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
            return proof is null ? Delivered.Unprovable(Route.Toggle) : Delivered.Proven(Route.Toggle, proof);
        }
        if (Has(Ids.IsSelectionItemPatternAvailable))
        {
            Uia.Call("Select", () => Pattern<IUIAutomationSelectionItemPattern>(e, Ids.SelectionItemPattern).Select());
            return Delivered.Proven(Route.Select, new Proof(node, ProofField.Selected, "true"));
        }
        if (Has(Ids.IsExpandCollapsePatternAvailable))
        {
            var state = Cached<int>(e, Ids.ExpandCollapseState);
            if (state == 3) throw new PlatformException(PlatformFailure.NoSemanticRoute, "a leaf node: ExpandCollapse has nothing to do");
            var pattern = Pattern<IUIAutomationExpandCollapsePattern>(e, Ids.ExpandCollapsePattern);
            var expand = state == 0;
            Uia.Call(expand ? "Expand" : "Collapse", () => { if (expand) pattern.Expand(); else pattern.Collapse(); });
            return Delivered.Proven(Route.Expand, new Proof(node, ProofField.Expanded, expand ? "true" : "false"));
        }
        throw new PlatformException(PlatformFailure.NoSemanticRoute,
            $"control type {id.ControlType} has none of the Invoke, Toggle, SelectionItem or ExpandCollapse patterns",
            "this element has no semantic route; pointer input is not in this adapter yet");
    }

    /// A cache request for some properties of one element.
    private IUIAutomationCacheRequest Probe(params int[] properties)
    {
        return Uia.Local("CreateCacheRequest", () =>
        {
            var r = _uia.CreateCacheRequest();
            foreach (var p in properties) r.AddProperty(p);
            r.SetTreeScope(TreeScope.Element);
            return r;
        });
    }

    private Delivered SetValue(NodeId node, string value, Budget budget)
    {
        SetTimeouts(budget);
        var id = Node(node);
        _fillProbe ??= Probe(Ids.IsValuePatternAvailable, Ids.ValueIsReadOnly);
        var e = Uia.Call("BuildUpdatedCache", () => id.Element.BuildUpdatedCache(_fillProbe));
        if (Cached<bool>(e, Ids.IsValuePatternAvailable) != true)
            throw new PlatformException(PlatformFailure.NoSemanticRoute, $"control type {id.ControlType} has no Value pattern");
        if (Cached<bool>(e, Ids.ValueIsReadOnly) == true)
            throw new PlatformException(PlatformFailure.NotActionable, "the element's value is read-only");
        Uia.Call("SetValue", () => Pattern<IUIAutomationValuePattern>(e, Ids.ValuePattern).SetValue(value));
        return Delivered.Proven(Route.Value, new Proof(node, ProofField.Value, value));
    }

    /// UIA SetFocus, which brings the element's window to the front. Fact win.input.foreground-lock:
    /// when the user's last input went to another process, Windows keeps that one in front; a
    /// zero-length mouse move first makes this process the last to have sent input (the cursor stays
    /// where it is). Proven by the element's HasKeyboardFocus; the engine also checks the foreground.
    private Delivered Focus(NodeId node, Budget budget)
    {
        SetTimeouts(budget);
        var id = Node(node);
        ZeroMouseMove();
        Uia.Call("SetFocus", () => id.Element.SetFocus());
        return Delivered.Proven(Route.Focus, new Proof(node, ProofField.Focused, "true"));
    }

    private static unsafe void ZeroMouseMove()
    {
        var input = new User32.MOUSE_INPUT { Type = User32.INPUT_MOUSE, Mi = new User32.MOUSEINPUT { Flags = User32.MOUSEEVENTF_MOVE } };
        _ = User32.SendInput(1, &input, sizeof(User32.MOUSE_INPUT));
    }

    private static T Pattern<T>(IUIAutomationElement e, int patternId) where T : class
    {
        var iid = typeof(T).GUID;
        var p = Uia.Call("GetCurrentPatternAs", () => e.GetCurrentPatternAs(patternId, iid));
        if (p == 0) throw new PlatformException(PlatformFailure.NoSemanticRoute, $"pattern {patternId} is not available");
        return Ole32.Wrap<T>(p);
    }

    // --- virtualized items (fact win.wpf.virtualized-rows) -----------------------------------------

    /// ItemContainer.FindItemByProperty on Name, else AutomationId: one cross-process call that finds
    /// the item whether it is realized or not, without scrolling.
    public NodeId? Find(NodeId container, Selector item, Budget b)
    {
        ArgumentNullException.ThrowIfNull(item);
        SetTimeouts(b);
        var id = Node(container);
        var (property, value) = item.Name is { } name ? (Ids.Name, name)
            : item.TestId is { } testId ? (Ids.AutomationId, testId)
            : throw new ArgumentException("an item is found by name or testId", nameof(item));
        var pattern = Pattern<IUIAutomationItemContainerPattern>(id.Element, Ids.ItemContainerPattern);
        var v = ComVariant.Create(value);
        try
        {
            var found = Uia.Call("FindItemByProperty", () =>
            {
                try
                {
                    return pattern.FindItemByProperty(null, property, v);
                }
                catch (ArgumentException)
                {
                    // E_INVALIDARG: this container cannot look items up by this property (WPF's
                    // ItemsControl peers accept only some properties, custom peers fewer; cTrader's
                    // containers refuse AutomationId). Not an error: the item is not found here
                    // (fact win.wpf.virtualized-rows).
                    return null;
                }
            });
            return found is null ? null : new UiaNodeId(id.Pid, found, 0);
        }
        finally
        {
            v.Dispose();
        }
    }

    /// VirtualizedItem.Realize when the item has it, then ScrollItem.ScrollIntoView: into the tree and
    /// into view. Neither sets focus or activates the window.
    public void Realize(NodeId item, Budget b)
    {
        SetTimeouts(b);
        var id = Node(item);
        _itemProbe ??= Probe(Ids.IsVirtualizedItemPatternAvailable, Ids.IsScrollItemPatternAvailable);
        var e = Uia.Call("BuildUpdatedCache", () => id.Element.BuildUpdatedCache(_itemProbe));
        if (Cached<bool>(e, Ids.IsVirtualizedItemPatternAvailable) == true)
            Uia.Call("Realize", () => Pattern<IUIAutomationVirtualizedItemPattern>(e, Ids.VirtualizedItemPattern).Realize());
        if (Cached<bool>(e, Ids.IsScrollItemPatternAvailable) == true)
            Uia.Call("ScrollIntoView", () => Pattern<IUIAutomationScrollItemPattern>(e, Ids.ScrollItemPattern).ScrollIntoView());
    }

    /// Grid.RowCount: the rows of a grid without reading them. Lists do not say.
    public int? Count(NodeId container, Budget b)
    {
        SetTimeouts(b);
        var id = Node(container);
        _countProbe ??= Probe(Ids.GridRowCount);
        var e = Uia.Call("BuildUpdatedCache", () => id.Element.BuildUpdatedCache(_countProbe));
        return Cached<int>(e, Ids.GridRowCount);
    }

    // --- capture and foreground --------------------------------------------------------------

    public Png Window(int pid, Budget b)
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

    /// The foreground window holds the keyboard focus on Windows; keys from SendInput go to it.
    public FocusedWindow? FocusedWindow()
    {
        var hwnd = User32.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || User32.GetWindowThreadProcessId(hwnd, out var pid) == 0) return null;
        return new FocusedWindow((int)pid, new WindowNodeId((int)pid, hwnd));
    }

}
