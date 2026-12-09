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
/// never references it (rule 1).
public sealed class ScenePlatform(IClock clock) : IPlatform
{
    /// The launch path this platform recognizes; any other path is "app not found".
    public const string ScenePath = "pantomima-scene";

    private readonly Dictionary<int, SceneForm> _apps = [];
    private int _nextPid = 4000;
    private int _front;

    public string Name => "fake";

    public IReadOnlyList<string> Capabilities { get; } =
    [
        "hello", "app.launch", "app.attach", "app.close", "snapshot", "locator.count", "locator.click", "locator.fill",
        "locator.expect", "window.screenshot", "system.foreground", "driver.stats",
    ];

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

    public bool HasWindow(int pid, TimeSpan budget) => App(pid).HasWindow;

    public void RequestClose(int pid) => _apps.Remove(pid);

    public void Kill(int pid) => _apps.Remove(pid);

    public RawTree ReadTree(int pid, ReadSpec spec, TimeSpan budget)
    {
        var count = 0;
        var truncated = false;
        var window = ToRaw(pid, App(pid).Build(), spec, 0, ref count, ref truncated);
        return new RawTree("PantomimaScene", [window]) { Truncated = truncated };
    }

    public RawNode ReadNode(NodeId node, ReadSpec spec, TimeSpan budget)
    {
        var (app, el) = Resolve(node);
        var count = 0;
        var truncated = false;
        return ToRaw(app.Pid, el, spec with { MaxDepth = 0 }, 0, ref count, ref truncated);
    }

    public Delivered Click(NodeId node, TimeSpan budget)
    {
        var (app, el) = Resolve(node);
        if (!el.Enabled) throw new PlatformException(PlatformFailure.NotActionable, $"{el.Name} is disabled");
        switch (el.Role)
        {
            case Role.Button:
                if (el.Key == "save") app.Status = "Saved: " + app.Text;
                if (el.Key == "publish") app.Status = "Published";
                return new Delivered(Route.Invoke, null);
            case Role.Checkbox:
                app.WordWrap = !app.WordWrap;
                app.Status = app.WordWrap ? "Word wrap: on" : "Word wrap: off";
                return new Delivered(Route.Toggle, new Proof(node, ProofField.Checked, app.WordWrap ? "true" : "false"));
            default:
                throw new PlatformException(PlatformFailure.NoRoute, $"{el.Role.WireName()} \"{el.Name}\" has no Invoke or Toggle pattern");
        }
    }

    public Delivered Fill(NodeId node, string value, TimeSpan budget)
    {
        var (app, el) = Resolve(node);
        if (el.Role != Role.Textbox) throw new PlatformException(PlatformFailure.NoRoute, $"{el.Role.WireName()} \"{el.Name}\" has no Value pattern");
        app.Text = value;
        return new Delivered(Route.Value, new Proof(node, ProofField.Value, value));
    }

    public Png Screenshot(int pid, TimeSpan budget)
    {
        App(pid);
        const int w = 48, h = 36;
        var rgba = new byte[w * h * 4];
        for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        return new Png(PngEncoder.EncodeRgba(rgba, w, h), w, h);
    }

    /// No desktop here: the last launched app is "in front" and the cursor never moves.
    public ForegroundInfo Foreground() => new(_front, _apps.ContainsKey(_front) ? SceneForm.Title : "", 0, 0);

    public SelfStats Stats() => new(0, null);

    private SceneForm App(int pid) =>
        _apps.TryGetValue(pid, out var app) ? app : throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");

    private (SceneForm App, SceneForm.El El) Resolve(NodeId node)
    {
        var id = (SceneNodeId)node;
        if (!_apps.TryGetValue(id.Pid, out var app)) throw new PlatformException(PlatformFailure.Gone, "the app is gone");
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
