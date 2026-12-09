using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Platform.Windows.Contract;

/// The port lets only PlatformException out (ADR 0006), on apps that are not ours too. Every call
/// that does not change the app runs on every node of every screen of the scene and of stock Windows
/// apps: a read of the node, both probes, a hit test at its center, and item lookups in containers.
/// Semantic actions run on every node of the scene's form screen. Any other exception fails the test
/// with the call and the node, so a provider answer the scene never gives (cTrader's E_INVALIDARG
/// from ItemContainer, PR 104) cannot hide behind green fixtures.
[TestFixture]
[Category("e2e")]
[NonParallelizable]
public sealed class PortTotalityTests
{
    private static readonly Budget Budget = new(TimeSpan.FromSeconds(5));
    private static readonly ReadSpec Everything = new(
        ReadField.Name | ReadField.TestId | ReadField.Value | ReadField.Enabled | ReadField.Checked | ReadField.Bounds
        | ReadField.Focused | ReadField.Offscreen | ReadField.Selected | ReadField.Expanded | ReadField.ItemContainer);

    private readonly WindowsProcesses _processes = new();
    private readonly List<LaunchedProcess> _started = [];
    private readonly List<string> _leaks = [];
    private int _calls;
    private Epoch _epoch = Epoch.First;

    [TearDown]
    public void TearDown()
    {
        foreach (var p in _started) _processes.Kill(p);
        _started.Clear();
    }

    [TestCase("form")]
    [TestCase("rows")]
    [TestCase("faults")]
    public void Every_non_mutating_call_on_every_scene_node_fails_only_as_a_port_failure(string screen) =>
        Sweep(E2E.Scene, ["--screen", screen], act: screen == "form");

    /// Character Map: a classic Win32 app on every Windows image (comctl32 controls, a custom grid),
    /// with providers the scene does not have. Notepad is not used: on newer images it is a Store
    /// stub (fact win.store.launch-stub).
    [Test]
    public void Every_non_mutating_call_on_a_stock_app_fails_only_as_a_port_failure()
    {
        _ = E2E.Scene; // ignored off e2e, like the rest of the suite
        var path = Path.Combine(Environment.SystemDirectory, "charmap.exe");
        Assert.That(File.Exists(path), Is.True, $"{path} is missing from this image");
        Sweep(path, [], act: false);
    }

    private void Sweep(string path, IReadOnlyList<string> args, bool act)
    {
        var platform = new WindowsPlatform(_processes);
        var app = _processes.Start(path, args);
        _started.Add(app);
        var roots = WaitForRoots(platform, app.Pid);

        var nodes = new List<RawNode>();
        foreach (var root in roots)
            if (Try($"Read(root {root})", () => platform.Read(root, Everything, _epoch, Budget)) is { } read)
                nodes.AddRange(Flatten(read.Root));
        Assert.That(nodes, Is.Not.Empty, $"{path} showed no readable node");

        foreach (var n in nodes)
        {
            var at = $"{n.Role.WireName()} \"{n.Name}\" ({n.Id})";
            Try($"Read {at}", () => platform.Read(n.Id, Everything with { MaxDepth = 0 }, _epoch, Budget));
            Try($"Probe SelectedItems {at}", () => platform.Probe(n.Id, ProbeQuery.SelectedItems, Budget));
            Try($"Probe Text {at}", () => platform.Probe(n.Id, ProbeQuery.Text, Budget));
            if (platform.Pointer is { } pointer && n.Bounds is { IsEmpty: false } b)
                Try($"HitTest {at}", () => pointer.HitTest(n.Id, (int)(b.X + b.W / 2), (int)(b.Y + b.H / 2), Budget));
            if (platform.Items is { } items && n.ItemContainer == true)
            {
                Try($"Items.Count {at}", () => items.Count(n.Id, Budget));
                Try($"Items.Find testId {at}", () => items.Find(n.Id, new Selector(null, null, "pantomima-no-such-item", null), Budget));
                Try($"Items.Find name {at}", () => items.Find(n.Id, new Selector(null, "Pantomima no such item", null, null), Budget));
            }
            if (act)
            {
                Try($"Invoke Activate {at}", () => platform.Invoke(n.Id, SemanticOp.Activate, Budget));
                Try($"Invoke SetValue {at}", () => platform.Invoke(n.Id, SemanticOp.SetValue("totality"), Budget));
            }
        }
        _epoch = _epoch.Next();
        Try("Release", () => { platform.Release(_epoch); return 0; });
        Try("FocusedWindow", platform.FocusedWindow);
        Try("Foreground", platform.Foreground);

        TestContext.Out.WriteLine($"{Path.GetFileName(path)} {string.Join(' ', args)}: {nodes.Count} nodes, {_calls} port calls");
        Assert.That(_leaks, Is.Empty, "the port let a non-PlatformException out");
    }

    private IReadOnlyList<NodeId> WaitForRoots(WindowsPlatform platform, int pid)
    {
        for (var i = 0; i < 100; i++)
        {
            _epoch = _epoch.Next();
            if (Try("Roots", () => platform.Roots(pid, _epoch, Budget)) is { Count: > 0 } roots) return roots;
            Thread.Sleep(100);
        }
        Assert.Fail($"pid {pid} showed no window in 10 s");
        return [];
    }

    private T? Try<T>(string what, Func<T> call)
    {
        _calls++;
        try
        {
            return call();
        }
        catch (PlatformException)
        {
            return default;
        }
#pragma warning disable CA1031 // collecting every leak is the point of this test
        catch (Exception e)
#pragma warning restore CA1031
        {
            _leaks.Add($"{what}: {e.GetType().FullName}: {e.Message}");
            return default;
        }
    }

    private static IEnumerable<RawNode> Flatten(RawNode n) => n.Children.SelectMany(Flatten).Prepend(n);
}
