using System.Collections.Concurrent;
using System.Diagnostics;
using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Platform.Fake;

/// Element handle of the fake platform: the app's pid and the element's key.
internal sealed class FakeNodeId(int pid, string key) : NodeId
{
    public int Pid { get; } = pid;
    public string Key { get; } = key;
    public override string Describe() => $"{Pid}:{Key}";
}

/// Simulates the WPF fixture over real child processes (the `path` given to launch is started for
/// real, so pids, close and kill behave like the OS ones). Reports platform "windows", because the
/// simulated UI is the Windows fixture's.
public sealed class FakePlatform : IPlatform
{
    private readonly ConcurrentDictionary<int, FakeFixtureApp> _apps = new();
    private readonly ConcurrentDictionary<int, Process> _children = new();
    private int _lastLaunched;

    public string Name => "windows";

    public IReadOnlyList<string> Capabilities { get; } =
    [
        "hello", "app.launch", "app.attach", "app.close", "snapshot", "locator.count", "locator.click", "locator.fill",
        "locator.expect", "window.screenshot", "system.foreground", "driver.stats",
    ];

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
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = Process.Start(psi) ?? throw new PlatformException(PlatformFailure.Other, $"could not start {path}");
        _children[p.Id] = p;
        _apps[p.Id] = new FakeFixtureApp(p.Id);
        _lastLaunched = p.Id;
        return p.Id;
    }

    public bool IsRunning(int pid)
    {
        if (_children.TryGetValue(pid, out var child)) return !child.HasExited;
        try
        {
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
    }

    public bool HasWindow(int pid, TimeSpan budget) => App(pid).HasWindow;

    public void RequestClose(int pid)
    {
        // The simulated app closes as soon as it is asked.
        Kill(pid);
    }

    public void Kill(int pid)
    {
        try
        {
            if (_children.TryGetValue(pid, out var child)) child.Kill();
            else
            {
                using var p = Process.GetProcessById(pid);
                p.Kill();
            }
        }
        catch (ArgumentException) { /* already gone */ }
        catch (InvalidOperationException) { /* already gone */ }
        _apps.TryRemove(pid, out _);
    }

    public RawTree ReadTree(int pid, ReadSpec spec, TimeSpan budget)
    {
        var app = App(pid);
        var count = 0;
        var truncated = false;
        var window = ToRaw(pid, app.Build(), spec, 0, ref count, ref truncated);
        return new RawTree("PantomimaWpfTestApp", [window]) { Truncated = truncated };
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
                var before = app.WordWrap;
                app.WordWrap = !before;
                return new Delivered(Route.Toggle, new Proof(node, ProofField.Checked, before ? "false" : "true"));
            case Role.Tabitem:
                app.SelectedTab = el.Name!;
                return new Delivered(Route.Select, new Proof(node, ProofField.Selected, "true"));
            default:
                throw new PlatformException(PlatformFailure.NoRoute, $"{el.Role.WireName()} \"{el.Name}\" has no Invoke, Toggle, SelectionItem or ExpandCollapse pattern");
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
        const int w = 160, h = 120;
        var rgba = new byte[w * h * 4];
        // Noise, so the PNG does not compress to almost nothing.
        var seed = (uint)pid | 1;
        for (var i = 0; i < rgba.Length; i += 4)
        {
            seed ^= seed << 13;
            seed ^= seed >> 17;
            seed ^= seed << 5;
            rgba[i] = (byte)seed;
            rgba[i + 1] = (byte)(seed >> 8);
            rgba[i + 2] = (byte)(seed >> 16);
            rgba[i + 3] = 255;
        }
        return new Png(PngEncoder.EncodeRgba(rgba, w, h), w, h);
    }

    /// The simulation has no real desktop: the last launched app is "in front", and the cursor
    /// never moves (nothing here moves it).
    public ForegroundInfo Foreground() => new(_lastLaunched, "Pantomima Test App", 0, 0);

    public SelfStats Stats() => new(Environment.WorkingSet, null);

    private FakeFixtureApp App(int pid)
    {
        if (_apps.TryGetValue(pid, out var app)) return app;
        if (!IsRunning(pid)) throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");
        // An attached process: simulate the fixture for it too.
        return _apps.GetOrAdd(pid, p => new FakeFixtureApp(p));
    }

    private (FakeFixtureApp App, FakeFixtureApp.El El) Resolve(NodeId node)
    {
        var id = (FakeNodeId)node;
        if (!_apps.TryGetValue(id.Pid, out var app)) throw new PlatformException(PlatformFailure.Gone, "the app is gone");
        var el = app.Find(id.Key) ?? throw new PlatformException(PlatformFailure.Gone, $"element {id.Key} is gone");
        return (app, el);
    }

    private static RawNode ToRaw(int pid, FakeFixtureApp.El e, ReadSpec spec, int depth, ref int count, ref bool truncated)
    {
        count++;
        var n = new RawNode { Id = new FakeNodeId(pid, e.Key), Role = e.Role };
        if (spec.Has(ReadField.Name)) n.Name = e.Name;
        if (spec.Has(ReadField.TestId)) n.TestId = e.TestId;
        if (spec.Has(ReadField.Value)) n.Value = e.Role == Role.Text ? e.Name : e.Value;
        if (spec.Has(ReadField.Enabled)) n.Enabled = e.Enabled;
        if (spec.Has(ReadField.Checked)) n.Checked = e.Checked;
        if (spec.Has(ReadField.Bounds)) n.Bounds = e.Bounds;
        if (spec.Has(ReadField.Focused)) n.Focused = false;
        if (spec.Has(ReadField.Offscreen)) n.Offscreen = e.Offscreen;
        if (spec.Has(ReadField.Selected)) n.Selected = e.Selected;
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
