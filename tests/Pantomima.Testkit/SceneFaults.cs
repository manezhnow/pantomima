using System.Globalization;
using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Testkit;

/// Screen "faults" of the scene (fixtures/scene/scene.json), as far as the fake platform can show it:
/// the window over the target and the log of the input the window received. The overlay appears 500 ms
/// after show-overlay, as in the real scene, and covers overlay-target exactly.
internal sealed class SceneFaults(int pid, IClock clock, SceneOptions options) : SceneScreen(pid, clock)
{
    private static readonly TimeSpan OverlayDelay = TimeSpan.FromMilliseconds(500);
    private readonly List<string> _log = [];
    private TimeSpan? _overlayAt;
    private bool _overlayClosed;

    public string Status { get; private set; } = "Ready";

    public override string Title => "Pantomima Scene: faults";

    private bool OverlayShown => _overlayAt is { } at && Clock.Now >= at && !_overlayClosed;

    private static Bounds Row(int i) => new(116, 116 + i * 32, 200, 24);

    public override SceneEl Build()
    {
        var window = new SceneEl("window", Role.Window, Title, null) { Bounds = new Bounds(100, 100, 440, 560) };
        void Add(SceneEl e) => window.Children.Add(e);
        Add(new SceneEl("hang", Role.Button, "Hang", "hang") { Bounds = Row(0) });
        Add(new SceneEl("slow", Role.Button, "Slow", "slow") { Bounds = Row(1) });
        Add(new SceneEl("overlay-target", Role.Button, "Overlay target", "overlay-target") { Bounds = Row(2) });
        Add(new SceneEl("show-overlay", Role.Button, "Show overlay", "show-overlay") { Bounds = Row(3) });
        Add(new SceneEl("switch-layout", Role.Button, "Switch layout", "switch-layout") { Bounds = Row(4) });
        Add(new SceneEl("input-target", Role.Textbox, "Input target", "input-target") { Bounds = Row(5), Value = "" });
        var log = string.Join("\n", _log);
        Add(new SceneEl("input-log", Role.Textbox, "Input log", "input-log") { Bounds = new Bounds(116, 308, 400, 140), Value = log });
        Add(new SceneEl("clear-log", Role.Button, "Clear log", "clear-log") { Bounds = new Bounds(116, 456, 200, 24) });
        Add(new SceneEl("status", Role.Text, Status, "status") { Bounds = new Bounds(116, 488, 300, 20), Value = Status });
        foreach (var w in TopWindows(window)) window.Children.Add(w);
        return window;
    }

    /// The overlay is its own window; like UIA, the fake shows an owned window under its owner.
    protected override IEnumerable<SceneEl> TopWindows(SceneEl window)
    {
        if (!OverlayShown) yield break;
        var overlay = new SceneEl("overlay", Role.Window, "Pantomima Scene: overlay", null) { Bounds = Row(2) };
        overlay.Children.Add(new SceneEl("overlay-close", Role.Button, "Close overlay", "overlay-close") { Bounds = Row(2) });
        yield return overlay;
    }

    public override Delivered Activate(NodeId node, SceneEl el)
    {
        if (el.Role != Role.Button) return base.Activate(node, el);
        switch (el.Key)
        {
            case "hang":
                // WPF's Invoke posts the click; the handler then blocks the UI thread.
                HungUntil = Clock.Now + TimeSpan.FromMilliseconds(options.HangMs);
                Status = $"Hung for {options.HangMs} ms";
                break;
            case "overlay-target":
                Status = "Target pressed";
                break;
            case "show-overlay":
                _overlayAt = Clock.Now + OverlayDelay;
                _overlayClosed = false;
                Status = "Overlay shown";
                break;
            case "overlay-close":
                _overlayClosed = true;
                break;
            case "clear-log":
                _log.Clear();
                break;
            case "slow":
                Status = "Slow pressed";
                break;
        }
        return Delivered.Unprovable(Route.Invoke);
    }

    /// The window logs the click in points from its content's top left (here: the window's), then the
    /// element under the point gets it.
    public override void PointerClick(int x, int y, NodeId at)
    {
        var p = string.Create(CultureInfo.InvariantCulture, $"{x - 100},{y - 100}");
        if (!OverlayShown || At(x, y)?.Key is not ("overlay" or "overlay-close"))
        {
            _log.Add($"mouse-down left {p}");
            _log.Add($"mouse-up left {p}");
        }
        base.PointerClick(x, y, at);
    }
}
