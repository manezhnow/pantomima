using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Automation;

// uia-dump --app <exe> --screen <id> --out <file.json> [--probe]
// Starts a scene implementation on one screen, records every element with a test id (AutomationId) and,
// with --probe on the faults screen, checks that each fault really happens. check.py compares the file with scene.json.
var opts = Args.Parse(args);
var dump = new JsonObject { ["platform"] = "uia", ["screen"] = opts.Screen, ["app"] = opts.App };
using var app = Process.Start(new ProcessStartInfo(opts.App)
{
    ArgumentList = { "--screen", opts.Screen, "--hang-ms", Probes.HangMs.ToString(), "--slow-ms", Probes.SlowMs.ToString(), "--overlay-delay-ms", "300" },
    UseShellExecute = false,
}) ?? throw new InvalidOperationException("could not start " + opts.App);

var exit = 0;
try
{
    var window = Uia.WaitForWindow(app.Id, "Pantomima Scene: " + opts.Screen, TimeSpan.FromSeconds(60))
        ?? throw new TimeoutException($"no window 'Pantomima Scene: {opts.Screen}' from process {app.Id} in 60 s");
    // Publish turns on 800 ms after launch.
    Thread.Sleep(1500);
    dump["window"] = new JsonObject { ["name"] = window.Current.Name, ["controlType"] = window.Current.ControlType.Id };
    dump["elements"] = Uia.Elements(window);
    if (opts.Probe) dump["probes"] = new Probes(app.Id, window).Run();
}
catch (Exception e)
{
    dump["error"] = e.ToString();
    Console.Error.WriteLine(e);
    exit = 1;
}
finally
{
    if (!app.HasExited) app.Kill(entireProcessTree: true);
}

System.IO.File.WriteAllText(opts.Out, dump.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"wrote {opts.Out}");
return exit;

sealed record Args(string App, string Screen, string Out, bool Probe)
{
    public static Args Parse(string[] args)
    {
        string? app = null, screen = null, output = null;
        var probe = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--app": app = args[++i]; break;
                case "--screen": screen = args[++i]; break;
                case "--out": output = args[++i]; break;
                case "--probe": probe = true; break;
                default: throw new ArgumentException("unknown argument " + args[i]);
            }
        }
        return new Args(app ?? throw new ArgumentException("--app is required"), screen ?? "form", output ?? throw new ArgumentException("--out is required"), probe);
    }
}

static class Uia
{
    public static AutomationElement? WaitForWindow(int pid, string name, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        do
        {
            // WPF puts an owned window (a dialog, the overlay) under its owner in the UIA tree, not under the desktop.
            var byPid = new PropertyCondition(AutomationElement.ProcessIdProperty, pid);
            var byName = new PropertyCondition(AutomationElement.NameProperty, name);
            var found = AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(byPid, byName));
            foreach (AutomationElement top in AutomationElement.RootElement.FindAll(TreeScope.Children, byPid))
                found ??= top.FindFirst(TreeScope.Children, new AndCondition(byName, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window)));
            if (found is not null) return found;
            if (timeout > TimeSpan.Zero) Thread.Sleep(200);
        } while (sw.Elapsed < timeout);
        return null;
    }

    public static AutomationElement Find(AutomationElement root, string testId) =>
        root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, testId))
        ?? throw new InvalidOperationException($"no element with test id {testId}");

    /// Every element with a test id under the window, read in one cached request.
    public static JsonArray Elements(AutomationElement window)
    {
        var cache = new CacheRequest();
        foreach (var p in new[] { AutomationElement.AutomationIdProperty, AutomationElement.ControlTypeProperty, AutomationElement.NameProperty, AutomationElement.IsEnabledProperty, AutomationElement.ClassNameProperty, AutomationElement.FrameworkIdProperty })
            cache.Add(p);
        AutomationElementCollection all;
        using (cache.Activate())
            all = window.FindAll(TreeScope.Descendants, Condition.TrueCondition);

        var result = new JsonArray();
        foreach (AutomationElement e in all)
        {
            var id = (string)e.GetCachedPropertyValue(AutomationElement.AutomationIdProperty);
            if (string.IsNullOrEmpty(id)) continue;
            var type = (ControlType)e.GetCachedPropertyValue(AutomationElement.ControlTypeProperty);
            var item = new JsonObject
            {
                ["testid"] = id,
                ["controlType"] = type.Id,
                ["native"] = type.ProgrammaticName,
                ["name"] = (string)e.GetCachedPropertyValue(AutomationElement.NameProperty),
                ["enabled"] = (bool)e.GetCachedPropertyValue(AutomationElement.IsEnabledProperty),
                ["className"] = (string)e.GetCachedPropertyValue(AutomationElement.ClassNameProperty),
                ["framework"] = (string)e.GetCachedPropertyValue(AutomationElement.FrameworkIdProperty),
            };
            if (type == ControlType.DataGrid || type == ControlType.Table) item["table"] = Table(e);
            result.Add(item);
        }
        return result;
    }

    /// Row count from the Grid pattern, and the first cell of the first and last rows. GetItem makes a
    /// virtualized row real, so the last row is read the way a test would reach it.
    private static JsonObject Table(AutomationElement table)
    {
        var t = new JsonObject();
        try
        {
            var grid = (GridPattern)table.GetCurrentPattern(GridPattern.Pattern);
            var rows = grid.Current.RowCount;
            t["count"] = rows;
            t["firstCell"] = grid.GetItem(0, 0).Current.Name;
            t["lastCell"] = grid.GetItem(rows - 1, 0).Current.Name;
            var row = TreeWalker.ControlViewWalker.GetFirstChild(table);
            while (row is not null && row.Current.ControlType != ControlType.DataItem) row = TreeWalker.ControlViewWalker.GetNextSibling(row);
            if (row is not null)
            {
                t["rowControlType"] = row.Current.ControlType.Id;
                t["rowNative"] = row.Current.ControlType.ProgrammaticName;
            }
        }
        catch (Exception e)
        {
            t["error"] = e.Message;
        }
        return t;
    }

    public static void Invoke(AutomationElement e) => ((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    public static string Value(AutomationElement e) => ((ValuePattern)e.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;

    public static string WaitForName(AutomationElement e, Func<string, bool> done, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        var name = e.Current.Name;
        while (!done(name) && sw.Elapsed < timeout)
        {
            Thread.Sleep(100);
            name = e.Current.Name;
        }
        return name;
    }
}

/// Checks that each fault of the faults screen happens, as seen from outside the app.
sealed class Probes(int pid, AutomationElement window)
{
    public const int HangMs = 3000;
    public const int SlowMs = 1500;
    private readonly JsonObject _results = [];

    public JsonObject Run()
    {
        Probe("slow", Slow);
        Probe("input", () => Input("a"));
        Probe("layout", Layout);
        Probe("input-after-layout", () => Input("ф"));
        Probe("overlay", Overlay);
        Probe("hang", Hang);
        return _results;
    }

    private void Probe(string name, Func<(bool Ok, string Detail)> probe)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var (ok, detail) = probe();
            _results[name] = new JsonObject { ["ok"] = ok, ["detail"] = detail, ["ms"] = sw.ElapsedMilliseconds };
        }
        catch (Exception e)
        {
            _results[name] = new JsonObject { ["ok"] = false, ["detail"] = e.GetType().Name + ": " + e.Message, ["ms"] = sw.ElapsedMilliseconds };
        }
    }

    private (bool, string) Slow()
    {
        var slow = Uia.Find(window, "slow");
        var sw = Stopwatch.StartNew();
        var name = slow.Current.Name;
        var ms = sw.ElapsedMilliseconds;
        return (ms >= SlowMs * 8 / 10 && name == "Slow", $"reading the name took {ms} ms (--slow-ms {SlowMs}), name '{name}'");
    }

    /// Types A into input-target with SendInput and looks for it in input-log.
    private (bool, string) Input(string text)
    {
        Uia.Invoke(Uia.Find(window, "clear-log"));
        Uia.Find(window, "input-target").SetFocus();
        Thread.Sleep(300);
        Native.Key(0x41);
        Thread.Sleep(700);
        var log = Uia.Value(Uia.Find(window, "input-log"));
        var lines = log.Split('\n');
        var ok = lines.Contains("key-down vk:0x41") && lines.Contains("key-up vk:0x41") && lines.Contains("text " + text);
        return (ok, $"pressed A, wanted 'text {text}'; log: {log.Replace("\n", " | ")}");
    }

    private (bool, string) Layout()
    {
        Uia.Invoke(Uia.Find(window, "switch-layout"));
        var status = Uia.WaitForName(Uia.Find(window, "status"), s => s.StartsWith("Layout", StringComparison.Ordinal), TimeSpan.FromSeconds(5));
        return (status.StartsWith("Layout: ", StringComparison.Ordinal), $"status '{status}'");
    }

    private (bool, string) Overlay()
    {
        var target = Uia.Find(window, "overlay-target");
        var t = target.Current.BoundingRectangle;
        Uia.Invoke(Uia.Find(window, "show-overlay"));
        var overlay = Uia.WaitForWindow(pid, "Pantomima Scene: overlay", TimeSpan.FromSeconds(5));
        if (overlay is null)
        {
            var status = Uia.Find(window, "status").Current.Name;
            var byPid = new PropertyCondition(AutomationElement.ProcessIdProperty, pid);
            var seen = new List<string>();
            foreach (AutomationElement top in AutomationElement.RootElement.FindAll(TreeScope.Children, byPid))
            {
                seen.Add($"'{top.Current.Name}' ({top.Current.ControlType.ProgrammaticName})");
                foreach (AutomationElement w in top.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window)))
                    seen.Add($"'{top.Current.Name}' > '{w.Current.Name}'");
            }
            return (false, $"no overlay window in 5 s; status '{status}'; windows of the app: {string.Join(", ", seen)}");
        }
        var o = overlay.Current.BoundingRectangle;
        var center = new System.Windows.Point(t.X + t.Width / 2, t.Y + t.Height / 2);
        var covers = o.Contains(center);
        var close = Uia.Find(overlay, "overlay-close");
        Uia.Invoke(close);
        Thread.Sleep(500);
        var gone = Uia.WaitForWindow(pid, "Pantomima Scene: overlay", TimeSpan.Zero) is null;
        return (covers && gone, $"target {t}, overlay {o}, covers the target's center: {covers}, closed by overlay-close: {gone}");
    }

    /// Hang blocks the UI thread; a read during it waits (or times out) instead of answering at once.
    private (bool, string) Hang()
    {
        var status = Uia.Find(window, "status");
        Uia.Invoke(Uia.Find(window, "hang"));
        Thread.Sleep(100);
        var sw = Stopwatch.StartNew();
        string read;
        try
        {
            read = status.Current.Name;
        }
        catch (Exception e)
        {
            read = e.GetType().Name;
        }
        var blocked = sw.ElapsedMilliseconds;
        var after = Uia.WaitForName(status, s => s.StartsWith("Hung", StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        return (blocked >= HangMs / 2 && after == $"Hung for {HangMs} ms", $"a read during the hang took {blocked} ms ({read}); status after: '{after}'");
    }
}

static partial class Native
{
    public static void Key(ushort vk)
    {
        var inputs = new[]
        {
            new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk } },
            new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk, dwFlags = 2 } },
        };
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) != inputs.Length)
            throw new InvalidOperationException("SendInput failed: " + Marshal.GetLastPInvokeError());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    // INPUT is a union of MOUSEINPUT, KEYBDINPUT and HARDWAREINPUT; MOUSEINPUT is the largest, so pad to it.
    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
        [FieldOffset(8)] private MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint SendInput(uint count, [In] INPUT[] inputs, int size);
}
