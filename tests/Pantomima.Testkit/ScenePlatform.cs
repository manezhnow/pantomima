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

/// An in-memory platform that simulates the scene's `form` screen (no OS), so the engine, the
/// protocol and the contract suite run on any machine. Test-only: the release driver never references
/// it (rule 1). Its processes are a <see cref="FakeProcesses"/> table: every process of the scene
/// (launched, activated or opened by the "user") shows the form.
public sealed class ScenePlatform : IPlatform, ICapture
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
    private readonly Dictionary<int, SceneForm> _apps = [];
    private int _front;

    public ScenePlatform(IClock clock, bool capture = true, bool packaged = true)
    {
        _clock = clock;
        _capture = capture;
        Processes = new FakeProcesses(clock, packaged);
        Processes.AddExecutable(ScenePath, ProcessName);
        Processes.AddPackage(SceneAumid, ProcessName);
        Processes.AddStub(StubPath, "PantomimaSceneStub", SceneAumid);
        Processes.Started = (pid, name) =>
        {
            if (name != ProcessName) return;
            _apps[pid] = new SceneForm(pid, _clock);
            _front = pid;
        };
    }

    public FakeProcesses Processes { get; }

    public Conventions Conventions { get; } = new("fake", ModifierKey.Control, CoordinateUnits.PhysicalPixels);

    public ICapture? Capture => _capture ? this : null;

    /// The oldest epoch the engine still holds, from its last Release call.
    public Epoch? ReleasedBelow { get; private set; }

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

    public Png Window(int pid, Budget b)
    {
        App(pid);
        const int w = 48, h = 36;
        var rgba = new byte[w * h * 4];
        for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        return new Png(PngEncoder.EncodeRgba(rgba, w, h), w, h);
    }

    /// No desktop here: the last launched app is "in front" and the cursor never moves.
    public ForegroundInfo Foreground() => new(_front, Processes.IsRunning(_front) ? SceneForm.Title : "", 0, 0);

    private SceneForm App(int pid) =>
        Processes.IsRunning(pid) && _apps.TryGetValue(pid, out var app) ? app : throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");

    private (SceneForm App, SceneForm.El El) Resolve(NodeId node)
    {
        var id = (SceneNodeId)node;
        if (!Processes.IsRunning(id.Pid) || !_apps.TryGetValue(id.Pid, out var app))
            throw new PlatformException(PlatformFailure.Gone, "the app is gone");
        var el = app.Find(id.Key) ?? throw new PlatformException(PlatformFailure.Gone, $"element {id.Key} is gone");
        return (app, el);
    }

    private static RawNode ToRaw(int pid, SceneForm.El e, ReadSpec spec, int depth, ref int count, ref bool truncated)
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
