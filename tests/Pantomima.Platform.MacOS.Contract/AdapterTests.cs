using System.Diagnostics;
using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Testkit;

namespace Pantomima.Platform.MacOS.Contract;

/// The adapter in process on the AppKit scene: what the wire cannot show (AX messages per read, handles
/// released per epoch, every port call total over every node). macOS only, category e2e.
[TestFixture]
[Category("e2e")]
[NonParallelizable]
public sealed class AdapterTests
{
    private MacPlatform _platform = null!;
    private Process? _scene;

    [OneTimeSetUp]
    public void RequireMacOS() => E2E.Require();

    [SetUp]
    public void Start() => _platform = new MacPlatform();

    [TearDown]
    public void Stop()
    {
        if (_scene is { HasExited: false }) _scene.Kill();
        _scene?.Dispose();
        _scene = null;
        _platform.Dispose();
    }

    private static readonly Budget Budget = Budget.FromMilliseconds(5000);

    private static readonly ReadSpec All = new(ReadField.Name | ReadField.TestId | ReadField.Value | ReadField.Enabled | ReadField.Checked
                                               | ReadField.Bounds | ReadField.Focused | ReadField.Offscreen | ReadField.Selected | ReadField.Expanded);

    /// Starts one screen of the scene and returns its window, once AX shows it.
    private NodeId Window(string screen, ref Epoch epoch)
    {
        var psi = new ProcessStartInfo(E2E.SceneExecutable) { UseShellExecute = false };
        psi.ArgumentList.Add("--screen");
        psi.ArgumentList.Add(screen);
        // The slow button delays every AX read of it by --slow-ms (1 s by default); a whole-window read
        // here is about totality, not about slowness (rule 21 has its own contract test).
        psi.ArgumentList.Add("--slow-ms");
        psi.ArgumentList.Add("20");
        _scene = Process.Start(psi)!;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(20))
        {
            epoch = epoch.Next();
            try
            {
                if (_platform.Roots(_scene.Id, epoch, Budget) is [var w, ..]) return w;
            }
            catch (PlatformException e) when (e.Failure is PlatformFailure.Busy or PlatformFailure.Gone)
            {
                // still starting
            }
            Thread.Sleep(100);
        }
        Assert.Fail($"the scene's {screen} screen showed no window in 20 s");
        return null!;
    }

    private static IEnumerable<RawNode> Nodes(RawNode n) => new[] { n }.Concat(n.Children.SelectMany(Nodes));

    [Test]
    [Fact("mac.ax.name-chain")]
    [Fact("mac.appkit.nsbutton-title-from-cell")]
    public void Names_come_from_the_title_the_description_and_the_value_of_static_text()
    {
        var epoch = Epoch.First;
        var window = Window("form", ref epoch);
        var nodes = Nodes(_platform.Read(window, All, epoch, Budget).Root).ToList();
        string? Name(string testId) => nodes.Single(n => n.TestId == testId).Name;
        Assert.Multiple(() =>
        {
            Assert.That(Name("save"), Is.EqualTo("Save"), "AXTitle");
            Assert.That(Name("editor"), Is.EqualTo("Text editor"), "AXDescription (accessibilityLabel)");
            Assert.That(Name("status"), Is.EqualTo("Ready"), "AXValue of a static text");
            Assert.That(nodes.Count(n => n.Role == Role.Button), Is.EqualTo(3), "the title bar's buttons are left out");
        });
    }

    [Test]
    [Fact("mac.ax.batch-attributes")]
    public void A_read_takes_one_AX_message_per_element()
    {
        var epoch = Epoch.First;
        var window = Window("form", ref epoch);
        var before = Ax.Calls;
        var root = _platform.Read(window, All, epoch, Budget).Root;
        var calls = Ax.Calls - before;
        var nodes = Nodes(root).Count();
        TestContext.Out.WriteLine($"{nodes} nodes, {calls} AX calls");
        // One to set the messaging timeout, one per element, and one per title bar button read and left out.
        Assert.That(calls, Is.InRange(nodes + 1, nodes + 1 + 5));
    }

    [Test]
    public void Release_frees_the_elements_of_older_reads()
    {
        var epoch = Epoch.First;
        var window = Window("form", ref epoch);
        var root = _platform.Read(window, All, epoch, Budget).Root;
        var save = Nodes(root).Single(n => n.TestId == "save").Id;
        Assert.That(_platform.Held, Is.GreaterThan(1));
        _platform.Release(epoch.Next());
        Assert.That(_platform.Held, Is.Zero);
        var e = Assert.Throws<PlatformException>(() => _platform.Read(save, All, epoch.Next(), Budget));
        Assert.That(e!.Failure, Is.EqualTo(PlatformFailure.Gone));
    }

    /// Rule 4 on a real tree, as PortTotalityTests on Windows: every non-mutating port call on every
    /// node of every scene screen ends in a result or a PlatformException, never another exception.
    [TestCase("form")]
    [TestCase("faults")]
    [TestCase("rows")]
    public void Every_port_call_on_every_node_is_total(string screen)
    {
        var epoch = Epoch.First;
        var window = Window(screen, ref epoch);
        var root = _platform.Read(window, All with { MaxNodes = 400 }, epoch, Budget).Root;
        var leaks = new List<string>();
        foreach (var node in Nodes(root))
        {
            void Try(string what, Action call)
            {
                try
                {
                    call();
                }
                catch (PlatformException)
                {
                    // a port failure is an answer
                }
                catch (Exception e)
                {
                    leaks.Add($"{what} on {node.Id}: {e.GetType().Name}: {e.Message}");
                }
            }
            Try("Read", () => _platform.Read(node.Id, All with { MaxDepth = 0 }, epoch, Budget));
            Try("Probe selected", () => _platform.Probe(node.Id, ProbeQuery.SelectedItems, Budget));
            Try("Probe text", () => _platform.Probe(node.Id, ProbeQuery.Text, Budget));
        }
        Try2("Foreground", () => _platform.Foreground());
        Try2("FocusedWindow", () => _platform.FocusedWindow());
        Try2("Window", () => _platform.Window(_scene!.Id, Budget));
        Assert.That(leaks, Is.Empty);

        void Try2(string what, Action call)
        {
            try
            {
                call();
            }
            catch (PlatformException)
            {
            }
            catch (Exception e)
            {
                leaks.Add($"{what}: {e.GetType().Name}: {e.Message}");
            }
        }
    }

    /// A table's read holds its header and the rows on screen only; every row is counted from AXRows and an
    /// off-screen row is found by name in ranges of AXRows. Prints the timings.
    [Test]
    [Fact("mac.ax.offscreen-rows")]
    [Fact("mac.ax.no-row-virtualization")]
    public void Rows_are_counted_and_found_without_reading_every_row()
    {
        var epoch = Epoch.First;
        var window = Window("rows", ref epoch);
        var spec = All.With(ReadField.ItemContainer);
        var watch = Stopwatch.StartNew();
        var root = _platform.Read(window, spec, epoch, Budget).Root;
        var readMs = watch.Elapsed.TotalMilliseconds;
        var table = Nodes(root).Single(n => n.TestId == "rows");
        var rows = Nodes(table).Count(n => n.Role is Role.Row or Role.Listitem);
        Assert.That(table.ItemContainer, Is.True);
        Assert.That(rows, Is.InRange(1, 100), "only the rows on screen are read");
        Assert.That(Nodes(table).Where(n => n.Role is Role.Row or Role.Listitem).All(n => n.Offscreen == false), Is.True);

        // The slowest of n calls (with n = 20, the p95).
        double Slowest(int n, Func<object?> call, out object? last)
        {
            var samples = new List<double>();
            last = null;
            for (var i = 0; i < n; i++)
            {
                var w = Stopwatch.StartNew();
                last = call();
                samples.Add(w.Elapsed.TotalMilliseconds);
            }
            samples.Sort();
            return samples[^1];
        }
        var countMs = Slowest(20, () => _platform.Count(table.Id, Budget), out var count);
        // Find walks the rows in order: its time grows with the row's index. Measured at two depths, the
        // slope is the cost of one off-screen row (AppKit makes its cell view for AX).
        var long_ = Budget.FromMilliseconds(120_000);
        var near = Slowest(3, () => _platform.Find(table.Id, new Selector { Name = "Row 00300" }, long_), out var foundNear);
        var far = Slowest(3, () => _platform.Find(table.Id, new Selector { Name = "Row 01500" }, long_), out var found);
        var perRow = (far - near) / 1200;
        TestContext.Out.WriteLine($"rows: read {readMs:0} ms ({rows} rows on screen), count p95 of 20 {countMs:0.0} ms, find Row 00300 slowest of 3 {near:0} ms, "
            + $"find Row 01500 slowest of 3 {far:0} ms, {perRow:0.00} ms a row, so about {perRow * 10000 / 1000:0.0} s for all 10 000 rows");
        Assert.Multiple(() =>
        {
            Assert.That(count, Is.EqualTo(10000));
            Assert.That(foundNear, Is.Not.Null);
            Assert.That(found, Is.Not.Null);
        });
        // A missing row within a short budget: Busy at the deadline, not a wrong "no such row".
        var e = Assert.Throws<PlatformException>(() => _platform.Find(table.Id, new Selector { Name = "Row 99999" }, Budget.FromMilliseconds(1000)));
        Assert.That(e!.Failure, Is.EqualTo(PlatformFailure.Busy));
    }

    /// Fact mac.role.listitem, both sides of a one-column table: without a header its rows are list items,
    /// with the header "Row" they stay rows; a row found off screen has the same role as in the tree.
    [TestCase("list", "list", Role.Listitem)]
    [TestCase("rows", "rows", Role.Row)]
    [Fact("mac.role.listitem")]
    public void A_one_column_table_without_a_header_is_a_list(string screen, string testId, Role expected)
    {
        var epoch = Epoch.First;
        var window = Window(screen, ref epoch);
        var table = Nodes(_platform.Read(window, All.With(ReadField.ItemContainer), epoch, Budget).Root).Single(n => n.TestId == testId);
        var items = table.Children.Where(n => n.Role is Role.Row or Role.Listitem).ToList();
        Assert.That(items, Is.Not.Empty);
        Assert.That(items.Select(n => n.Role).Distinct(), Is.EqualTo(new[] { expected }));
        Assert.That(items[0].Name, Is.EqualTo("Row 00001"));

        // A row below the screen: the list's last, the rows table's hundredth (Find walks the rows in order).
        var below = Math.Min(_platform.Count(table.Id, Budget)!.Value, 100);
        var found = _platform.Find(table.Id, new Selector { Name = $"Row {below:D5}" }, Budget);
        Assert.That(found, Is.Not.Null);
        Assert.That(_platform.Read(found!, All, epoch, Budget).Root.Role, Is.EqualTo(expected), "a re-read keeps the role the table gave");
    }

    /// Fact mac.role.listitem: a direct child of an AXList is a list item, whatever its own AX role.
    [Test]
    [Fact("mac.role.listitem")]
    public void Children_of_an_ax_list_are_list_items()
    {
        var epoch = Epoch.First;
        var window = Window("effects", ref epoch);
        var picker = Nodes(_platform.Read(window, All, epoch, Budget).Root).Single(n => n.TestId == "picker");
        Assert.That(picker.Role, Is.EqualTo(Role.List));
        Assert.That(picker.Children.Select(n => (n.TestId, n.Role, n.Name)),
            Is.EqualTo(new[] { ("pick-alpha", Role.Listitem, "Alpha"), ("pick-beta", Role.Listitem, "Beta") }));
    }

    /// Without Screen Recording the OS gives an empty image, not an error: the adapter refuses with
    /// PermissionDenied instead. With it, the image is the window's.
    [Test]
    [Fact("mac.tcc.screen-recording")]
    [Fact("mac.capture.window-image")]
    public void Screenshot_is_the_window_or_PermissionDenied_without_Screen_Recording()
    {
        var epoch = Epoch.First;
        _ = Window("form", ref epoch);
        var missing = _platform.MissingPermissions().Select(m => m.Permission).ToList();
        TestContext.Out.WriteLine($"missing permissions: {string.Join(", ", missing)}");
        Assert.That(missing, Does.Not.Contain("accessibility"), "the e2e runner reads AX, so it has Accessibility");
        if (missing.Contains("screenRecording"))
        {
            var e = Assert.Throws<PlatformException>(() => _platform.Window(_scene!.Id, Budget));
            Assert.That(e!.Failure, Is.EqualTo(PlatformFailure.PermissionDenied));
            Assert.That(e.Hint, Does.Contain("Screen"));
        }
        else
        {
            var png = _platform.Window(_scene!.Id, Budget);
            Assert.That((png.Width, png.Height), Is.Not.EqualTo((0, 0)));
            Assert.That(png.Bytes.Take(4), Is.EqualTo(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
        }
    }

    [Test]
    public void Hello_lists_what_the_driver_lacks()
    {
        using var s = E2E.Session();
        var hello = s.Call("hello");
        var listed = hello.TryGetProperty("missingPermissions", out var m)
            ? m.EnumerateArray().Select(p => p.GetProperty("permission").GetString()).ToList()
            : [];
        Assert.That(listed, Is.EquivalentTo(_platform.MissingPermissions().Select(p => p.Permission)));
    }
}
