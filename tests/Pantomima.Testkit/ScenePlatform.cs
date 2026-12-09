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

/// An in-memory platform that simulates the scene's `form` screen (no processes, no OS), so the
/// engine, the protocol and the contract suite run on any machine. Test-only: the release driver
/// never references it (rule 1). It is its own process table too.
public sealed class ScenePlatform(IClock clock, bool capture = true, bool keyboard = true) : IPlatform, IProcesses, ICapture, IKeyboard
{
    /// The launch path this platform recognizes; any other path is "app not found".
    public const string ScenePath = "pantomima-scene";

    private readonly Dictionary<int, SceneForm> _apps = [];
    private int _nextPid = 4000;
    private int _front;

    public Conventions Conventions { get; } = new("fake", ModifierKey.Control, CoordinateUnits.PhysicalPixels);

    public ICapture? Capture => capture ? this : null;

    /// Declared by the Windows adapter too (rule 20): focus moves the window to the front, keys reach
    /// only the front window, and the editor knows Control+A, Backspace and typed text, as a WPF
    /// TextBox does. No layouts: a fake layout would prove nothing about rule 17.
    public IKeyboard? Keyboard => keyboard ? this : null;

    /// The oldest epoch the engine still holds, from its last Release call.
    public Epoch? ReleasedBelow { get; private set; }

    /// Pids of apps that are running now.
    public IReadOnlyCollection<int> Running => _apps.Keys;

    public int Start(string path, IReadOnlyList<string> args)
    {
        if (path != ScenePath) throw new PlatformException(PlatformFailure.AppNotFound, $"no such file: {path}");
        var pid = ++_nextPid;
        _apps[pid] = new SceneForm(pid, clock);
        _front = pid;
        return pid;
    }

    public bool IsRunning(int pid) => _apps.ContainsKey(pid);

    public string Name(int pid) => _apps.ContainsKey(pid) ? "PantomimaScene" : throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");

    public void RequestClose(int pid) => _apps.Remove(pid);

    public void Kill(int pid) => _apps.Remove(pid);

    public SelfStats Self() => new(0, null);

    public IReadOnlyList<NodeId> Roots(int pid, Epoch e, Budget b) =>
        App(pid).HasWindow ? [new SceneNodeId(pid, "window")] : [];

    public ReadResult Read(NodeId at, ReadSpec spec, Epoch e, Budget b)
    {
        var (app, el) = Resolve(at);
        var count = 0;
        var truncated = false;
        var focused = _front == app.Pid ? app.Focused : null;
        var root = ToRaw(app.Pid, el, focused, spec, 0, ref count, ref truncated);
        return new ReadResult(root) { Truncated = truncated };
    }

    public void Release(Epoch olderThan) => ReleasedBelow = olderThan;

    public Delivered Invoke(NodeId n, SemanticOp op, Budget b) => op switch
    {
        ActivateOp => Activate(n),
        SetValueOp v => SetValue(n, v.Value),
        FocusOp => Focus(n),
        _ => throw new PlatformException(PlatformFailure.Unsupported, $"{op} is not a semantic operation of this platform"),
    };

    private Delivered Activate(NodeId node)
    {
        var (app, el) = Resolve(node);
        if (!el.Enabled) throw new PlatformException(PlatformFailure.NotActionable, $"{el.Name} is disabled");
        switch (el.Role)
        {
            case Role.Button:
                if (el.Key == "save") app.Status = "Saved: " + app.Text;
                if (el.Key == "publish") app.Status = "Published";
                return Delivered.Unprovable(Route.Invoke);
            case Role.Checkbox:
                app.WordWrap = !app.WordWrap;
                app.Status = app.WordWrap ? "Word wrap: on" : "Word wrap: off";
                return Delivered.Proven(Route.Toggle, new Proof(node, ProofField.Checked, app.WordWrap ? "true" : "false"));
            default:
                throw new PlatformException(PlatformFailure.NoSemanticRoute, $"{el.Role.WireName()} \"{el.Name}\" has no Invoke or Toggle pattern");
        }
    }

    private Delivered SetValue(NodeId node, string value)
    {
        var (app, el) = Resolve(node);
        if (el.Role != Role.Textbox) throw new PlatformException(PlatformFailure.NoSemanticRoute, $"{el.Role.WireName()} \"{el.Name}\" has no Value pattern");
        app.Text = value;
        return Delivered.Proven(Route.Value, new Proof(node, ProofField.Value, value));
    }

    private Delivered Focus(NodeId node)
    {
        var (app, el) = Resolve(node);
        if (el.Role is Role.Text or Role.Window) throw new PlatformException(PlatformFailure.NotActionable, $"{el.Role.WireName()} \"{el.Name}\" cannot take the focus");
        if (!el.Enabled) throw new PlatformException(PlatformFailure.NotActionable, $"{el.Name} is disabled");
        _front = app.Pid;
        if (app.Focused != el.Key) app.EditorAllSelected = false;
        app.Focused = el.Key;
        return Delivered.Proven(Route.Focus, new Proof(node, ProofField.Focused, "true"));
    }

    public FocusedWindow? FocusedWindow() =>
        _apps.TryGetValue(_front, out var app) && app.HasWindow ? new FocusedWindow(_front, new SceneNodeId(_front, "window")) : null;

    public void Press(NodeId window, Chord chord, Budget b)
    {
        var app = Front(window);
        if (app.Focused != "editor") return;
        switch (chord)
        {
            case { Modifiers: KeyModifiers.Control, Key: Key.A }:
                app.EditorAllSelected = app.Text.Length > 0;
                break;
            case { Modifiers: KeyModifiers.None, Key: Key.Backspace }:
                app.Text = app.EditorAllSelected || app.Text.Length == 0 ? "" : app.Text[..^1];
                app.EditorAllSelected = false;
                break;
            case { Key: Key.ArrowLeft or Key.ArrowRight or Key.Home or Key.End }:
                app.EditorAllSelected = false;
                break;
        }
    }

    public void Type(NodeId window, string text, Budget b)
    {
        var app = Front(window);
        if (app.Focused != "editor") return;
        app.Text = app.EditorAllSelected ? text : app.Text + text;
        app.EditorAllSelected = false;
    }

    /// The app behind `window`, which must be the front window: keys never reach a background one.
    private SceneForm Front(NodeId window)
    {
        var id = (SceneNodeId)window;
        if (id.Pid != _front || !_apps.TryGetValue(id.Pid, out var app))
            throw new PlatformException(PlatformFailure.NotFocused, $"window of pid {id.Pid} does not have the keyboard focus");
        return app;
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
    public ForegroundInfo Foreground() => new(_front, _apps.ContainsKey(_front) ? SceneForm.Title : "", 0, 0);

    private SceneForm App(int pid) =>
        _apps.TryGetValue(pid, out var app) ? app : throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");

    private (SceneForm App, SceneForm.El El) Resolve(NodeId node)
    {
        var id = (SceneNodeId)node;
        if (!_apps.TryGetValue(id.Pid, out var app)) throw new PlatformException(PlatformFailure.Gone, "the app is gone");
        var el = app.Find(id.Key) ?? throw new PlatformException(PlatformFailure.Gone, $"element {id.Key} is gone");
        return (app, el);
    }

    private static RawNode ToRaw(int pid, SceneForm.El e, string? focused, ReadSpec spec, int depth, ref int count, ref bool truncated)
    {
        count++;
        var n = new RawNode { Id = new SceneNodeId(pid, e.Key), Role = e.Role };
        if (spec.Has(ReadField.Name)) n.Name = e.Name;
        if (spec.Has(ReadField.TestId)) n.TestId = e.TestId;
        if (spec.Has(ReadField.Value)) n.Value = e.Value;
        if (spec.Has(ReadField.Enabled)) n.Enabled = e.Enabled;
        if (spec.Has(ReadField.Checked)) n.Checked = e.Checked;
        if (spec.Has(ReadField.Bounds)) n.Bounds = e.Bounds;
        if (spec.Has(ReadField.Focused)) n.Focused = e.Key == focused;
        if (spec.Has(ReadField.Offscreen)) n.Offscreen = false;
        if (spec.Has(ReadField.Selected)) n.Selected = null;
        if (spec.MaxDepth is { } d && depth >= d) return n;
        foreach (var c in e.Children)
        {
            if (spec.MaxNodes is { } max && count >= max)
            {
                truncated = true;
                break;
            }
            n.Children.Add(ToRaw(pid, c, focused, spec, depth + 1, ref count, ref truncated));
        }
        return n;
    }
}
