using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Testkit;

/// Element handle of the scene platform: the app's pid and the element's key.
internal sealed class SceneNodeId(int pid, string key) : NodeId
{
    public int Pid { get; } = pid;
    public string Key { get; } = key;
    public override string Describe() => $"{Pid}:{Key}";
}

/// An in-memory platform that simulates the scene's screens (no processes, no OS), so the engine, the
/// protocol and the contract suite run on any machine. Test-only: the release driver never references
/// it (rule 1). Its processes are a <see cref="FakeProcesses"/> table: every process of the scene
/// (launched, activated or opened by the "user") shows a screen. It does what the real adapters do and
/// no more (rule 20): it filters reads like a UIA CacheRequest TreeFilter and leaves off-screen rows unread.
public sealed class ScenePlatform : IPlatform, ICapture, IKeyboard, IItemLookup, IPointerInput
{
    /// The launch path of the scene; any other path is "app not found".
    public const string ScenePath = "pantomima-scene";

    /// The scene as a packaged app (app.activate).
    public const string SceneAumid = "Pantomima.Scene_test!App";

    /// A launch stub that hands over to the packaged scene and exits (calc.exe on Windows 11).
    public const string StubPath = "pantomima-scene-stub";

    public const string ProcessName = "PantomimaScene";

    private readonly IClock _clock;
    private readonly bool _capture;
    private readonly bool _keyboard;
    private readonly Dictionary<int, SceneScreen> _apps = [];
    private int _front;

    public ScenePlatform(IClock clock, bool capture = true, bool keyboard = true, bool packaged = true)
    {
        _keyboard = keyboard;
        _clock = clock;
        _capture = capture;
        Processes = new FakeProcesses(clock, packaged);
        Processes.AddExecutable(ScenePath, ProcessName);
        Processes.AddPackage(SceneAumid, ProcessName);
        Processes.AddStub(StubPath, "PantomimaSceneStub", SceneAumid);
        Processes.Started = (pid, name, args) =>
        {
            if (name != ProcessName) return;
            _apps[pid] = SceneScreen.Open(pid, clock, args);
            _front = pid;
        };
    }

    public FakeProcesses Processes { get; }

    public Conventions Conventions { get; } = new("fake", ModifierKey.Control, CoordinateUnits.PhysicalPixels);

    public ICapture? Capture => _capture ? this : null;

    /// Declared by the Windows adapter too (rule 20): focus moves the window to the front, keys reach
    /// only the front window, and the form's editor knows Control+A, Backspace and typed text, as a WPF
    /// TextBox does. No layouts: a fake layout would prove nothing about rule 17.
    public IKeyboard? Keyboard => _keyboard ? this : null;

    public IItemLookup? Items => this;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720", Justification = "the port's name for pointer input (ADR 0006)")]
    public IPointerInput? Pointer => this;

    /// The app the last hit test was about: the fake has no desktop, so a click goes to it.
    private int _pointerApp;

    /// The oldest epoch the engine still holds, from its last Release call.
    public Epoch? ReleasedBelow { get; private set; }

    /// Nodes the last Read returned, the root included.
    public int LastReadNodes { get; private set; }

    public IReadOnlyList<NodeId> Roots(int pid, Epoch e, Budget b) =>
        App(pid).HasWindow ? [new SceneNodeId(pid, "window")] : [];

    public ReadResult Read(NodeId at, ReadSpec spec, Epoch e, Budget b)
    {
        var (app, el) = Resolve(at);
        Answer(app, b);
        var count = 0;
        var truncated = false;
        var focused = _front == app.Pid ? app.Focused : null;
        var root = Node(app.Pid, el, focused, spec);
        Fill(root, app.Pid, el, focused, spec, 0, ref count, ref truncated);
        LastReadNodes = count + 1;
        return new ReadResult(root) { Truncated = truncated };
    }

    public void Release(Epoch olderThan) => ReleasedBelow = olderThan;

    /// What UIA shows: a combobox's selection is its option, a text box's TextPattern its text.
    public Observed Probe(NodeId n, ProbeQuery q, Budget b)
    {
        var (app, el) = Resolve(n);
        Answer(app, b);
        return (q, el.Role) switch
        {
            (ProbeQuery.SelectedItems, Role.Combobox) when el.Value is { } v => new Observed([v]),
            (ProbeQuery.Text, Role.Textbox) => new Observed([el.Value ?? ""]),
            _ => Observed.None,
        };
    }

    public Delivered Invoke(NodeId n, SemanticOp op, Budget b)
    {
        var (app, el) = Resolve(n);
        Answer(app, b);
        return op switch
        {
            ActivateOp => app.Activate(n, el),
            SetValueOp v => app.SetValue(n, el, v.Value),
            FocusOp => FocusOn(app, n, el),
            _ => throw new PlatformException(PlatformFailure.Unsupported, $"{op} is not a semantic operation of this platform"),
        };
    }

    private Delivered FocusOn(SceneScreen app, NodeId n, SceneEl el)
    {
        var delivered = app.Focus(n, el);
        _front = app.Pid;
        return delivered;
    }

    public FocusedWindow? FocusedWindow() =>
        _apps.TryGetValue(_front, out var app) && app.HasWindow ? new FocusedWindow(_front, new SceneNodeId(_front, "window")) : null;

    public void Press(NodeId window, Chord chord, Budget b) => Front(window).Press(chord);

    public void Type(NodeId window, string text, Budget b) => Front(window).Type(text);

    /// The app behind `window`, which must be the front window: keys never reach a background one.
    private SceneScreen Front(NodeId window)
    {
        var id = (SceneNodeId)window;
        if (id.Pid != _front || !_apps.TryGetValue(id.Pid, out var app))
            throw new PlatformException(PlatformFailure.NotFocused, $"window of pid {id.Pid} does not have the keyboard focus");
        return app;
    }

    // --- IPointerInput

    public Hit HitTest(NodeId target, int x, int y, Budget b)
    {
        var (app, el) = Resolve(target);
        Answer(app, b);
        _pointerApp = app.Pid;
        if (app.At(x, y) is not { } top) return new Hit(HitKind.Nothing);
        if (top.Key == el.Key) return new Hit(HitKind.Target);
        bool Holds(SceneEl e) => e.Key == top.Key || e.Children.Any(Holds);
        return el.Children.Any(Holds) ? new Hit(HitKind.Inside) : new Hit(HitKind.Other, $"{top.Role.WireName()} \"{top.Name}\" (pid {app.Pid})");
    }

    /// One app per desktop here: nothing to raise above.
    public void Raise(NodeId target, Budget b) => Resolve(target);

    public void Click(int x, int y, Budget b)
    {
        if (!_apps.TryGetValue(_pointerApp, out var app)) throw new PlatformException(PlatformFailure.Other, "no app under the pointer");
        _front = app.Pid;
        app.PointerClick(x, y, new SceneNodeId(app.Pid, "window"));
    }

    // --- IItemLookup

    public NodeId? Find(NodeId container, Selector item, Budget b)
    {
        var (app, el) = Resolve(container);
        Answer(app, b);
        return app.FindItem(el.Key, item) is { } key ? new SceneNodeId(app.Pid, key) : null;
    }

    /// An item node may name a row that is not realized, so it is resolved by its app only.
    public void Realize(NodeId item, Budget b)
    {
        var id = (SceneNodeId)item;
        if (!_apps.TryGetValue(id.Pid, out var app)) throw new PlatformException(PlatformFailure.Gone, "the app is gone");
        app.RealizeItem(id.Key);
    }

    public int? Count(NodeId container, Budget b)
    {
        var (app, el) = Resolve(container);
        Answer(app, b);
        return app.ItemCount(el.Key);
    }

    public Png Window(int pid, Budget b)
    {
        App(pid);
        const int w = 48, h = 36;
        var rgba = new byte[w * h * 4];
        for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        return new Png(PngEncoder.EncodeRgba(rgba, w, h), w, h);
    }

    /// No desktop here: the last launched app is "in front" and the cursor never moves.
    public ForegroundInfo Foreground() => new(_front, Processes.IsRunning(_front) && _apps.TryGetValue(_front, out var a) ? a.Title : "", 0, 0);

    /// Like UIA with its transaction timeout set from the budget: a call into a hung app waits at
    /// most the budget and then fails as Busy (rule 21).
    private void Answer(SceneScreen app, Budget b)
    {
        if (!app.Hung) return;
        var left = app.HungUntil - _clock.Now;
        var wait = left < b.Remaining ? left : b.Remaining;
        if (wait > TimeSpan.Zero) _clock.Sleep(wait);
        if (app.Hung) throw new PlatformException(PlatformFailure.Busy, "UIA_E_TIMEOUT: the app's UI thread did not answer within the budget");
    }

    private SceneScreen App(int pid) =>
        Processes.IsRunning(pid) && _apps.TryGetValue(pid, out var app) ? app : throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");

    private (SceneScreen App, SceneEl El) Resolve(NodeId node)
    {
        var id = (SceneNodeId)node;
        if (!Processes.IsRunning(id.Pid) || !_apps.TryGetValue(id.Pid, out var app)) throw new PlatformException(PlatformFailure.Gone, "the app is gone");
        var el = app.Find(id.Key) ?? throw new PlatformException(PlatformFailure.Gone, $"element {id.Key} is gone");
        return (app, el);
    }

    private static RawNode Node(int pid, SceneEl e, string? focused, ReadSpec spec)
    {
        var n = new RawNode { Id = new SceneNodeId(pid, e.Key), Role = e.Role };
        if (spec.Has(ReadField.Name)) n.Name = e.Name;
        if (spec.Has(ReadField.TestId)) n.TestId = e.TestId;
        if (spec.Has(ReadField.Value)) n.Value = e.Value;
        if (spec.Has(ReadField.Enabled)) n.Enabled = e.Enabled;
        if (spec.Has(ReadField.Checked)) n.Checked = e.Checked;
        if (spec.Has(ReadField.Bounds)) n.Bounds = e.Bounds;
        if (spec.Has(ReadField.Focused)) n.Focused = e.Key == focused;
        if (spec.Has(ReadField.Offscreen)) n.Offscreen = e.Offscreen;
        if (spec.Has(ReadField.Selected)) n.Selected = e.Selected;
        if (spec.Has(ReadField.ItemContainer)) n.ItemContainer = e.ItemContainer;
        return n;
    }

    /// Like a UIA TreeFilter: an element the filter drops is left out, and its matching descendants
    /// come up to the nearest kept ancestor.
    private static bool Kept(SceneEl e, ReadSpec spec) =>
        spec.Filter is not { } f
        || (spec.Has(ReadField.ItemContainer) && e.ItemContainer)
        || ((f.Role is not { } r || e.Role == r)
            && (f.Name is not { } name || e.Name == name)
            && (f.TestId is not { } id || e.TestId == id));

    private static bool Unread(SceneEl e, ReadSpec spec) => spec.ContentUnread && ReadSpec.IsRow(e.Role) && e.Offscreen;

    private static void Fill(RawNode into, int pid, SceneEl e, string? focused, ReadSpec spec, int depth, ref int count, ref bool truncated)
    {
        if (spec.MaxDepth is { } d && depth >= d) return;
        if (depth == 0 && Unread(e, spec))
        {
            into.ContentUnread = true;
            return;
        }
        foreach (var c in e.Children)
        {
            var kept = Kept(c, spec);
            if (!kept)
            {
                if (!Unread(c, spec)) Fill(into, pid, c, focused, spec, depth, ref count, ref truncated);
                continue;
            }
            if (spec.MaxNodes is { } max && count >= max)
            {
                truncated = true;
                return;
            }
            count++;
            var n = Node(pid, c, focused, spec);
            into.Children.Add(n);
            if (Unread(c, spec)) n.ContentUnread = true;
            else Fill(n, pid, c, focused, spec, depth + 1, ref count, ref truncated);
        }
    }
}
