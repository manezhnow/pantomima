using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Pantomima.Platform.Windows.Native;
using Pantomima.Testkit;

namespace Pantomima.Platform.Windows.Contract;

/// Facts of docs/platform-facts (rule 10) that show through the published driver and the scene.
[TestFixture]
[Category("e2e")]
[NonParallelizable]
public sealed class DriverFactTests
{
    private DriverSession _s = null!;

    [SetUp]
    public void Open() => _s = new ProcessSession(E2E.Driver);

    [TearDown]
    public void Close() => _s.Dispose();

    private (string App, int Pid) Launch(string screen)
    {
        var r = _s.Call("app.launch", $$$"""{"path":{{{JsonSerializer.Serialize(E2E.Scene)}}},"args":["--screen","{{{screen}}}"]}""");
        return (r.GetProperty("appId").GetString()!, r.GetProperty("pid").GetInt32());
    }

    /// Fact win.input.dpi: the published driver declares per-monitor-v2 in its manifest, so the
    /// process is in physical pixels before any code runs; and a thread that is not (here: one set
    /// to unaware, as a host could) is switched before the adapter reads bounds or moves the cursor.
    [Test]
    [Fact("win.input.dpi")]
    public void The_driver_is_per_monitor_v2_dpi_aware_on_every_thread()
    {
        var bytes = File.ReadAllBytes(E2E.Driver);
        Assert.That(System.Text.Encoding.UTF8.GetString(bytes), Does.Contain("PerMonitorV2"), "the driver's manifest declares PerMonitorV2");
        var after = false;
        var thread = new Thread(() =>
        {
            User32.SetThreadDpiAwarenessContext(User32.DPI_AWARENESS_CONTEXT_UNAWARE);
            WindowsPlatform.EnsurePhysicalPixels();
            after = User32.AreDpiAwarenessContextsEqual(User32.GetThreadDpiAwarenessContext(), User32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        });
        thread.Start();
        thread.Join();
        Assert.That(after, Is.True, "an unaware thread is per-monitor-v2 after EnsurePhysicalPixels");
    }

    /// The driver under test is a native binary (no CLI header): NativeAOT builds and links on this
    /// runner with the toolchain workarounds of the facts, and the whole e2e suite (UIA through
    /// source-generated COM) runs on that binary. Built-in COM would fail here at the first
    /// CUIAutomation8; ArchTests forbid [ComImport] in every ring.
    [Test]
    [Fact("win.dotnet.aot-toolchain")]
    [Fact("win.dotnet.builtin-com-not-aot")]
    public void The_driver_is_a_NativeAOT_binary_that_reads_uia()
    {
        using (var pe = new PEReader(File.OpenRead(E2E.Driver)))
            Assert.That(pe.PEHeaders.CorHeader, Is.Null, $"{E2E.Driver} has a CLI header: it is a managed apphost build, not NativeAOT");
        var (app, _) = Launch("form");
        var count = _s.Call("locator.count", $$$"""{"appId":"{{{app}}}","selector":{"testId":"save"}}""").GetProperty("count").GetInt32();
        Assert.That(count, Is.EqualTo(1), "UIA through [GeneratedComInterface] works in the AOT driver");
    }

    /// PrintWindow(PW_RENDERFULLCONTENT) captures a window that another window covers: the capture
    /// of the covered scene matches its capture before it was covered.
    [Test]
    [Fact("win.capture.printwindow")]
    public void A_covered_window_is_captured_as_if_uncovered()
    {
        var (driven, drivenPid) = Launch("form");
        Thread.Sleep(1500); // Publish turns on after 800 ms: the form is in its final look
        var before = Screenshot(driven);

        _ = Launch("form"); // the cover copy: same size, centred on the same screen
        var drivenHwnd = TopLevel.VisibleUnownedWindows(drivenPid)[0];
        var covered = false;
        for (var i = 0; i < 50 && !covered; i++)
        {
            covered = IsCovered(drivenHwnd);
            if (!covered) Thread.Sleep(100);
        }
        Assert.That(covered, Is.True, "the cover copy is above the driven scene and overlaps it");

        var after = Screenshot(driven);
        Assert.That((after.W, after.H), Is.EqualTo((before.W, before.H)));
        Assert.That(Spread(after), Is.GreaterThan(16), "the capture has content (not one flat colour)");
        // The client area only: the title bar's colour follows activation, the caret blinks.
        var differ = Differing(before, after, top: 48, margin: 12);
        TestContext.Out.WriteLine($"covered capture: {differ:P2} of client pixels differ");
        Assert.That(differ, Is.LessThan(0.03), "the covered window was captured as itself, not as what covers it");
    }

    /// Scene parity through the driver (phase 1 onwards): every element of scene.json is in the live tree
    /// of the WPF scene, with its role and name, and no other test id is.
    [TestCase("form")]
    [TestCase("rows")]
    [TestCase("faults")]
    [Fact("common.fixtures.scene-parity")]
    public void The_wpf_scene_shows_what_scene_json_says(string screen)
    {
        var expected = Spec(screen);
        var (app, _) = Launch(screen);
        Dictionary<string, (string Role, string? Name)> seen = [];
        for (var i = 0; i < 50; i++)
        {
            seen = [];
            Collect(_s.Call("snapshot", $$$"""{"appId":"{{{app}}}","props":["name","testId"]}""").GetProperty("tree"), seen);
            if (expected.Keys.All(seen.ContainsKey)) break;
            Thread.Sleep(100);
        }
        Assert.Multiple(() =>
        {
            foreach (var (id, (role, name)) in expected)
            {
                Assert.That(seen.ContainsKey(id), Is.True, $"{screen}: testId {id} is missing");
                if (!seen.TryGetValue(id, out var got)) continue;
                Assert.That(got.Role, Is.EqualTo(role), $"{screen}: role of {id}");
                Assert.That(got.Name, Is.EqualTo(name), $"{screen}: name of {id}");
            }
            // WPF control templates name their parts (PART_ContentHost, VerticalScrollBar, ...) and the raw view
            // shows them: they are WPF's, not the scene's. Scene test ids are lower-case kebab.
            Assert.That(seen.Keys.Except(expected.Keys).Where(SceneStyle), Is.Empty, $"{screen}: test ids the spec does not have");
        });
    }

    /// The fault injections the waiting and refusal rules need are in the scene: each fault's elements
    /// are there, and the hang really blocks the UI thread (a read during it is slow or busy).
    [Test]
    [Fact("common.fixtures.fault-injection")]
    public void The_faults_screen_hangs_on_demand()
    {
        var (app, _) = Launch("faults");
        foreach (var id in new[] { "hang", "slow", "overlay-target", "show-overlay", "switch-layout", "input-target", "input-log", "clear-log" })
            Assert.That(_s.Call("locator.count", $$$"""{"appId":"{{{app}}}","selector":{"testId":"{{{id}}}"}}""").GetProperty("count").GetInt32(), Is.EqualTo(1), id);
        var t = System.Diagnostics.Stopwatch.StartNew();
        _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"hang"},"timeoutMs":15000}""");
        // --hang-ms defaults to 5000: the status says so once the UI thread is back.
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":"Hung for 5000 ms","timeoutMs":15000}""");
        TestContext.Out.WriteLine($"click on hang until the status is back: {t.ElapsedMilliseconds} ms");
        Assert.That(t.ElapsedMilliseconds, Is.GreaterThan(4000), "the hang blocked the UI thread for its 5 s");
    }

    // --- helpers ---------------------------------------------------------------------------------

    private static Dictionary<string, (string Role, string? Name)> Spec(string screen)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(Budgets.GatesFile)!).Parent!.Parent!.FullName;
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "fixtures", "scene", "scene.json")));
        var s = doc.RootElement.GetProperty("screens").EnumerateArray().Single(x => x.GetProperty("id").GetString() == screen);
        return s.GetProperty("elements").EnumerateArray().ToDictionary(
            e => e.GetProperty("testid").GetString()!,
            e => (e.GetProperty("role").GetString()!, e.TryGetProperty("name", out var n) ? n.GetString() : null));
    }

    private static bool SceneStyle(string id) => id.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    private static void Collect(JsonElement node, Dictionary<string, (string Role, string? Name)> into)
    {
        if (node.TryGetProperty("testId", out var t) && t.GetString() is { Length: > 0 } id)
            into[id] = (node.GetProperty("role").GetString()!, node.TryGetProperty("name", out var n) ? n.GetString() : null);
        if (node.TryGetProperty("children", out var kids))
            foreach (var k in kids.EnumerateArray()) Collect(k, into);
    }

    /// Another top-level window above `hwnd` in z-order that overlaps most of it.
    private static bool IsCovered(nint hwnd)
    {
        if (!User32.GetWindowRect(hwnd, out var me)) return false;
        for (var w = User32.GetWindow(hwnd, 3 /* GW_HWNDPREV */); w != 0; w = User32.GetWindow(w, 3))
        {
            if (!User32.IsWindowVisible(w) || !User32.GetWindowRect(w, out var r)) continue;
            var ix = Math.Min(me.Right, r.Right) - Math.Max(me.Left, r.Left);
            var iy = Math.Min(me.Bottom, r.Bottom) - Math.Max(me.Top, r.Top);
            if (ix > 0 && iy > 0 && (long)ix * iy * 2 > (long)(me.Right - me.Left) * (me.Bottom - me.Top)) return true;
        }
        return false;
    }

    private (byte[] Rgba, int W, int H) Screenshot(string app)
    {
        var r = _s.Call("window.screenshot", $$$"""{"appId":"{{{app}}}"}""");
        return DecodePng(Convert.FromBase64String(r.GetProperty("pngBase64").GetString()!));
    }

    /// The driver's PNGs: 8-bit RGBA, filter type 0 on every line (Pantomima.Ports.PngEncoder).
    private static (byte[] Rgba, int W, int H) DecodePng(byte[] png)
    {
        int w = 0, h = 0;
        using var idat = new MemoryStream();
        for (var at = 8; at < png.Length;)
        {
            var len = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            var type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);
            var data = png.AsSpan(at + 8, len);
            if (type == "IHDR")
            {
                w = BinaryPrimitives.ReadInt32BigEndian(data);
                h = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                Assert.That((data[8], data[9]), Is.EqualTo(((byte)8, (byte)6)), "8-bit RGBA");
            }
            if (type == "IDAT") idat.Write(data);
            at += 12 + len;
        }
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        var raw = new byte[h * ((w * 4) + 1)];
        z.ReadExactly(raw);
        var rgba = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            Assert.That(raw[y * ((w * 4) + 1)], Is.Zero, "filter type 0");
            Array.Copy(raw, (y * ((w * 4) + 1)) + 1, rgba, y * w * 4, w * 4);
        }
        return (rgba, w, h);
    }

    private static int Spread((byte[] Rgba, int W, int H) img)
    {
        int min = 255, max = 0;
        for (var i = 0; i < img.Rgba.Length; i += 4)
        {
            var v = (img.Rgba[i] + img.Rgba[i + 1] + img.Rgba[i + 2]) / 3;
            min = Math.Min(min, v);
            max = Math.Max(max, v);
        }
        return max - min;
    }

    private static double Differing((byte[] Rgba, int W, int H) a, (byte[] Rgba, int W, int H) b, int top, int margin)
    {
        long total = 0, differ = 0;
        for (var y = top; y < a.H - margin; y++)
        {
            for (var x = margin; x < a.W - margin; x++)
            {
                var i = ((y * a.W) + x) * 4;
                total++;
                if (Math.Abs(a.Rgba[i] - b.Rgba[i]) + Math.Abs(a.Rgba[i + 1] - b.Rgba[i + 1]) + Math.Abs(a.Rgba[i + 2] - b.Rgba[i + 2]) > 24) differ++;
            }
        }
        return total == 0 ? 1 : (double)differ / total;
    }
}
