using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Pantomima.Model;
using Pantomima.Platform.Windows.Native;
using Pantomima.Ports;
using Pantomima.Testkit;
using Button = System.Windows.Controls.Button;

namespace Pantomima.Platform.Windows.Contract;

/// Facts of docs/platform-facts/windows.md that the adapter shows below the engine (rule 10).
[TestFixture]
[NonParallelizable]
public sealed class AdapterFactTests
{
    private static readonly Budget Budget = new(TimeSpan.FromSeconds(5));
    private readonly WindowsProcesses _processes = new();
    private readonly List<LaunchedProcess> _started = [];

    [TearDown]
    public void TearDown()
    {
        foreach (var p in _started) _processes.Kill(p);
        _started.Clear();
    }

    // --- unit facts: no scene needed -------------------------------------------------------------

    [Test]
    [Fact("win.uia.document-role")]
    public void Document_reads_as_a_textbox()
    {
        Assert.That(UiaRoles.Map(50030), Is.EqualTo(Role.Textbox), "Notepad's text area is UIA Document");
        Assert.That(UiaRoles.Map(50004), Is.EqualTo(Role.Textbox), "Edit");
    }

    [TestCase(unchecked((int)0x80040201), PlatformFailure.Gone)] // UIA_E_ELEMENTNOTAVAILABLE
    [TestCase(unchecked((int)0x80010108), PlatformFailure.Gone)] // RPC_E_DISCONNECTED
    [TestCase(unchecked((int)0x800706BA), PlatformFailure.Gone)] // RPC_S_SERVER_UNAVAILABLE
    [TestCase(unchecked((int)0x8000FFFF), PlatformFailure.Gone)] // E_UNEXPECTED after the process exits (Store Notepad)
    [TestCase(unchecked((int)0x800401FD), PlatformFailure.Gone)] // CO_E_OBJNOTCONNECTED
    [TestCase(unchecked((int)0x80040200), PlatformFailure.NotActionable)] // UIA_E_ELEMENTNOTENABLED: disabled, not gone
    [TestCase(unchecked((int)0x80131505), PlatformFailure.Busy)] // UIA_E_TIMEOUT: the app is busy, not "no element"
    [Fact("win.uia.error-codes")]
    public void Uia_error_codes_map_to_port_failures(int hresult, PlatformFailure expected) =>
        Assert.That(Uia.Translate("call", new COMException("x", hresult)).Failure, Is.EqualTo(expected));

    [Test]
    [Fact("win.uia.property-cost")]
    [Fact("win.wpf.collapsed-stale-bounds")]
    public void Reads_cache_only_the_properties_the_spec_asks_for()
    {
        var everything = Enum.GetValues<ReadField>().Aggregate(ReadField.None, (a, f) => a | f);
        Assert.Multiple(() =>
        {
            foreach (var fields in new[] { ReadField.None, ReadField.Name, ReadField.Name | ReadField.TestId, everything })
            {
                var props = WindowsPlatform.Properties(fields);
                Assert.That(props, Does.Not.Contain(Ids.LocalizedControlType), $"{fields}: LocalizedControlType is never read");
                Assert.That(props.Contains(Ids.HasKeyboardFocus), Is.EqualTo(fields.HasFlag(ReadField.Focused)), $"{fields}: HasKeyboardFocus only for Focused");
            }
            Assert.That(WindowsPlatform.Properties(ReadField.None), Is.EqualTo(new[] { Ids.ControlType }), "a roles-only read caches the control type alone");
            Assert.That(WindowsPlatform.Properties(ReadField.Name | ReadField.TestId), Has.Count.EqualTo(3));
            // win.wpf.collapsed-stale-bounds: UIA's IsOffscreen comes with Offscreen (a tie-break), and only with it.
            // win.wpf.hidden-owned-window: the window handle comes with bounds, so a hidden owned window is offscreen.
            Assert.That(WindowsPlatform.Properties(ReadField.Offscreen), Is.EquivalentTo(new[] { Ids.ControlType, Ids.BoundingRectangle, Ids.IsOffscreen, Ids.NativeWindowHandle }));
            Assert.That(WindowsPlatform.Properties(ReadField.Bounds), Does.Not.Contain(Ids.IsOffscreen));
        });
    }

    // --- on the WPF scene ------------------------------------------------------------------------

    /// One read of a window is one cross-process call however big its subtree: the rows screen (a
    /// DataGrid with all its realized rows, cells and template parts) and an element read alike.
    [Test]
    [Category("e2e")]
    [Fact("win.uia.cache-request")]
    public void A_read_of_a_whole_window_is_one_uia_call()
    {
        var platform = new WindowsPlatform(_processes);
        var pid = Launch(platform, "rows");
        var window = platform.Roots(pid, Epoch.First, Budget)[0];
        _ = platform.Read(window, new ReadSpec(ReadField.Name), Epoch.First, Budget); // warm: the provider builds its peers

        var before = Uia.Calls;
        var root = platform.Read(window, new ReadSpec(ReadField.Name | ReadField.TestId | ReadField.Bounds), Epoch.First, Budget).Root;
        var calls = Uia.Calls - before;
        var nodes = Flatten(root).Count();
        TestContext.Out.WriteLine($"rows window: {nodes} nodes in {calls} UIA call(s)");
        Assert.That(nodes, Is.GreaterThan(50), "the read brought the grid's rows");
        Assert.That(calls, Is.EqualTo(1), "one ElementFromHandleBuildCache for the whole window");

        var row = Flatten(root).First(n => n.Role == Role.Row);
        before = Uia.Calls;
        var subtree = platform.Read(row.Id, new ReadSpec(ReadField.Name), Epoch.First, Budget).Root;
        Assert.That(Uia.Calls - before, Is.EqualTo(1), "one BuildUpdatedCache for an element's subtree");
        Assert.That(subtree.Name, Is.EqualTo(row.Name));
    }

    /// A DataGrid's realized row below the visible area says IsOffscreen = true; rows inside it say
    /// false. (Spike N's reading, "IsOffscreen is !IsVisible", did not hold for DataGrid.)
    [Test]
    [Category("e2e")]
    [Fact("win.wpf.isoffscreen")]
    public void Wpf_datagrid_rows_below_the_viewport_are_offscreen()
    {
        var platform = new WindowsPlatform(_processes);
        var pid = Launch(platform, "rows");
        var hwnd = TopLevel.VisibleUnownedWindows(pid)[0];
        var uia = platform.Client;
        var request = uia.CreateCacheRequest();
        foreach (var p in new[] { Ids.ControlType, Ids.Name, Ids.BoundingRectangle, Ids.IsOffscreen }) request.AddProperty(p);
        request.SetTreeScope(TreeScope.Subtree);
        request.SetTreeFilter(platform.RawView);

        List<(int Type, string? Name, UiaRect? Rect, bool? Offscreen)> elements = [];
        for (var i = 0; i < 50 && !elements.Any(e => e.Type == 50029); i++)
        {
            elements = All(uia.ElementFromHandleBuildCache(hwnd, request)).ToList();
            if (!elements.Any(e => e.Type == 50029)) Thread.Sleep(100);
        }
        var grid = elements.First(e => e.Type == 50028).Rect!.Value;
        var rows = elements.Where(e => e.Type == 50029).ToList();
        foreach (var r in rows) TestContext.Out.WriteLine($"{r.Name}: {Describe(r.Rect)} offscreen={r.Offscreen}");
        TestContext.Out.WriteLine($"grid: {Describe(grid)}");

        Assert.That(rows, Is.Not.Empty, "the grid realized rows");
        var inside = rows.Where(r => r.Rect is { } b && b.Bottom > b.Top && b.Bottom <= grid.Bottom).ToList();
        var below = rows.Where(r => r.Rect is { } b && b.Bottom > b.Top && b.Top >= grid.Bottom).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(inside, Is.Not.Empty, "rows inside the grid's visible area");
            Assert.That(inside.Select(r => r.Offscreen), Has.All.EqualTo(false), "rows inside the visible area are on screen");
            Assert.That(below, Is.Not.Empty, "a realized row below the visible area");
            Assert.That(below.Select(r => r.Offscreen), Has.All.EqualTo(true), "a realized row below the visible area is offscreen");
        });
    }

    /// WPF names a window after its content when the content has a name (a button with text), and
    /// after its Title only when it has none; the border makes no difference. In this process, so the
    /// scene needs no extra screen.
    [Test]
    [Category("e2e")]
    [Fact("win.wpf.borderless-window-name")]
    public void A_wpf_window_is_named_after_its_content()
    {
        var platform = new WindowsPlatform(_processes);
        Assert.Multiple(() =>
        {
            Assert.That(WindowName(platform, WindowStyle.None, button: true), Is.EqualTo("Close overlay"), "borderless, a button inside: the button's name");
            Assert.That(WindowName(platform, WindowStyle.SingleBorderWindow, button: true), Is.EqualTo("Close overlay"), "with a border, a button inside: still the button's name");
            Assert.That(WindowName(platform, WindowStyle.SingleBorderWindow, button: false), Is.EqualTo("Pantomima borderless probe"), "a nameless panel inside: the title");
        });
    }

    private static string? WindowName(WindowsPlatform platform, WindowStyle style, bool button)
    {
        nint hwnd = 0;
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            var w = new Window
            {
                Title = "Pantomima borderless probe",
                WindowStyle = style,
                Width = 240,
                Height = 120,
                ShowActivated = false,
                Content = button ? new Button { Content = "Close overlay" } : new System.Windows.Controls.StackPanel(),
            };
            w.Show();
            hwnd = new WindowInteropHelper(w).Handle;
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.That(ready.Wait(TimeSpan.FromSeconds(10)), Is.True, "the probe window did not show");
        try
        {
            return platform.Read(new WindowNodeId(Environment.ProcessId, hwnd), new ReadSpec(ReadField.Name, MaxDepth: 0), Epoch.First, Budget).Root.Name;
        }
        finally
        {
            dispatcher!.InvokeShutdown();
            thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    // --- helpers ---------------------------------------------------------------------------------

    private int Launch(WindowsPlatform platform, string screen)
    {
        var launched = _processes.Start(E2E.Scene, ["--screen", screen]);
        _started.Add(launched);
        var pid = launched.Pid;
        bool HasWindow() => platform.Roots(pid, Epoch.First, Budget).Count > 0;
        for (var i = 0; i < 100 && !HasWindow(); i++) Thread.Sleep(100);
        Assert.That(HasWindow(), Is.True, "the scene showed no window in 10 s");
        return pid;
    }

    private static IEnumerable<(int Type, string? Name, UiaRect? Rect, bool? Offscreen)> All(IUIAutomationElement e)
    {
        yield return (WindowsPlatform.CachedObject(e, Ids.ControlType) as int? ?? 0, WindowsPlatform.CachedObject(e, Ids.Name) as string,
            WindowsPlatform.CachedRect(e), WindowsPlatform.CachedObject(e, Ids.IsOffscreen) as bool?);
        IUIAutomationElementArray? kids;
        try
        {
            kids = e.GetCachedChildren();
        }
        catch (COMException)
        {
            kids = null;
        }
        if (kids is null) yield break;
        for (var i = 0; i < kids.GetLength(); i++)
            foreach (var x in All(kids.GetElement(i))) yield return x;
    }

    private static string Describe(UiaRect? r) => r is { } b ? $"({b.Left},{b.Top})-({b.Right},{b.Bottom})" : "no rect";

    private static IEnumerable<RawNode> Flatten(RawNode n) => n.Children.SelectMany(Flatten).Prepend(n);
}
