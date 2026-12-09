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

/// An in-memory platform that simulates the scene's `form` and `rows` screens (no processes, no OS), so the
/// engine, the protocol and the contract suite run on any machine. Test-only: the release driver
/// never references it (rule 1). It is its own process table too.
public sealed class ScenePlatform(IClock clock, bool capture = true) : IPlatform, IProcesses, ICapture
{
    /// The launch path this platform recognizes; any other path is "app not found".
    public const string ScenePath = "pantomima-scene";

    private readonly Dictionary<int, SceneScreen> _apps = [];
    private int _nextPid = 4000;
    private int _front;

    public Conventions Conventions { get; } = new("fake", ModifierKey.Control, CoordinateUnits.PhysicalPixels);

    public ICapture? Capture => capture ? this : null;

    /// The oldest epoch the engine still holds, from its last Release call.
    public Epoch? ReleasedBelow { get; private set; }

    /// Pids of apps that are running now.
    public IReadOnlyCollection<int> Running => _apps.Keys;

    public int Start(string path, IReadOnlyList<string> args)
    {
        if (path != ScenePath) throw new PlatformException(PlatformFailure.AppNotFound, $"no such file: {path}");
        var pid = ++_nextPid;
        _apps[pid] = Screen(args) switch
        {
            "form" => new SceneForm(pid, clock),
            "rows" => new SceneRows(pid, clock),
            var other => throw new PlatformException(PlatformFailure.Other, $"the fake scene has no screen '{other}' (it has form and rows)"),
        };
        _front = pid;
        return pid;
    }

    /// `--screen <id>`, as the real scene takes it; form by default.
    private static string Screen(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count - 1; i++)
            if (args[i] == "--screen") return args[i + 1];
        return "form";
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
        var root = ToRaw(app.Pid, el, spec, 0, ref count, ref truncated);
        return new ReadResult(root) { Truncated = truncated };
    }

    public void Release(Epoch olderThan) => ReleasedBelow = olderThan;

    public Delivered Invoke(NodeId n, SemanticOp op, Budget b) => op switch
    {
        ActivateOp => Activate(n),
        SetValueOp v => SetValue(n, v.Value),
        _ => throw new PlatformException(PlatformFailure.Unsupported, $"{op} is not a semantic operation of this platform"),
    };

    private Delivered Activate(NodeId node)
    {
        var (screen, el) = Resolve(node);
        if (screen is not SceneForm app) throw new PlatformException(PlatformFailure.NoSemanticRoute, $"{el.Role.WireName()} \"{el.Name}\" has no Invoke pattern");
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
        var (screen, el) = Resolve(node);
        if (screen is not SceneForm app || el.Role != Role.Textbox) throw new PlatformException(PlatformFailure.NoSemanticRoute, $"{el.Role.WireName()} \"{el.Name}\" has no Value pattern");
        app.Text = value;
        return Delivered.Proven(Route.Value, new Proof(node, ProofField.Value, value));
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
    public ForegroundInfo Foreground() => new(_front, _apps.TryGetValue(_front, out var app) ? app.WindowTitle : "", 0, 0);

    private SceneScreen App(int pid) =>
        _apps.TryGetValue(pid, out var app) ? app : throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");

    private (SceneScreen App, SceneScreen.El El) Resolve(NodeId node)
    {
        var id = (SceneNodeId)node;
        if (!_apps.TryGetValue(id.Pid, out var app)) throw new PlatformException(PlatformFailure.Gone, "the app is gone");
        var el = app.Find(id.Key) ?? throw new PlatformException(PlatformFailure.Gone, $"element {id.Key} is gone");
        return (app, el);
    }

    private static RawNode ToRaw(int pid, SceneScreen.El e, ReadSpec spec, int depth, ref int count, ref bool truncated)
    {
        count++;
        var n = new RawNode { Id = new SceneNodeId(pid, e.Key), Role = e.Role };
        if (spec.Has(ReadField.Name)) n.Name = e.Name;
        if (spec.Has(ReadField.TestId)) n.TestId = e.TestId;
        if (spec.Has(ReadField.Value)) n.Value = e.Value;
        if (spec.Has(ReadField.Enabled)) n.Enabled = e.Enabled;
        if (spec.Has(ReadField.Checked)) n.Checked = e.Checked;
        if (spec.Has(ReadField.Bounds)) n.Bounds = e.Bounds;
        if (spec.Has(ReadField.Focused)) n.Focused = false;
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
            n.Children.Add(ToRaw(pid, c, spec, depth + 1, ref count, ref truncated));
        }
        return n;
    }
}
