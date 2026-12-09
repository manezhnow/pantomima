#!/usr/bin/env dotnet
// Read-only UIA3 probe (COM IUIAutomation, not the managed UIA2 client).
//
//   dotnet run scripts/probes/uia-dump.cs -- <command> [options]
//
// Commands
//   windows    --process cTrader                      top-level windows of the process
//   dump       --process cTrader --out probes/x.json  dump a subtree (raw view, control view marked per node)
//              [--root-aid ID | --root-name NAME] [--window-title TEXT] [--max-depth 200] [--max-nodes 200000]
//              [--timeout 120]
//   find       --process cTrader [--within-aid PARENT] [--aid ID] [--name NAME] [--name-contains TEXT] [--class TEXT] [--max 50]
//   invoke     same selectors as find (--index N picks the Nth match, --raw searches the raw view): Invoke, else SelectionItem.Select, else Toggle
//   select     SelectionItem.Select on the first match
//   expand     ExpandCollapse.Expand on the first match
//   collapse   ExpandCollapse.Collapse on the first match
//   scrollinto ScrollItem.ScrollIntoView on the first match
//   toggle | legacy (LegacyIAccessible.DoDefaultAction) | click (real mouse click at the centre: last resort)
//   shot       --process cTrader --out x.png [--window-title TEXT]   PrintWindow of the main window (no focus change)
//
// Every action prints the foreground window before and after, so focus theft is visible.
#:package Interop.UIAutomationClient@10.19041.0
#:property TargetFramework=net10.0-windows
#:property UseWindowsForms=true
#:property PublishAot=false
#:property Nullable=enable
#:property NoWarn=CA1416;IL2026;IL3050

using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Interop.UIAutomationClient;

var argv = args.ToList();
if (argv.Count == 0) { Console.Error.WriteLine("usage: see header of uia-dump.cs"); return 2; }
var command = argv[0];
string? Opt(string name) { var i = argv.IndexOf("--" + name); return i >= 0 && i + 1 < argv.Count ? argv[i + 1] : null; }
int OptInt(string name, int fallback) => int.TryParse(Opt(name), out var v) ? v : fallback;

Native.SetProcessDpiAwarenessContext(-4); // per-monitor v2: rectangles in physical pixels
var uia = new CUIAutomation8();
// Dumps go to a public repository: URL query strings (auth tokens), and 6-10 digit numbers (account and
// instance ids) are masked unless --no-redact is given.
var redact = !argv.Contains("--no-redact");
var processName = Opt("process") ?? "cTrader";
var processIds = Process.GetProcessesByName(processName).Select(p => p.Id).ToHashSet();
if (processIds.Count == 0) { Console.Error.WriteLine($"no process {processName}"); return 3; }

List<IUIAutomationElement> TopWindows()
{
    var desktop = uia.GetRootElement();
    var all = desktop.FindAll(TreeScope.TreeScope_Children, uia.CreateTrueCondition());
    var list = new List<IUIAutomationElement>();
    for (var i = 0; i < all.Length; i++)
    {
        var e = all.GetElement(i);
        if (processIds.Contains(e.CurrentProcessId)) list.Add(e);
    }
    return list;
}

IUIAutomationElement MainWindow()
{
    var title = Opt("window-title");
    var windows = TopWindows();
    var match = windows.FirstOrDefault(w => title is null ? (w.CurrentName ?? "").StartsWith("cTrader", StringComparison.Ordinal) : (w.CurrentName ?? "").Contains(title, StringComparison.Ordinal))
                ?? windows.FirstOrDefault();
    return match ?? throw new InvalidOperationException("no top-level window");
}

string Foreground()
{
    var h = Native.GetForegroundWindow();
    var sb = new StringBuilder(256);
    Native.GetWindowText(h, sb, sb.Capacity);
    Native.GetWindowThreadProcessId(h, out var pid);
    return $"0x{h:X} pid={pid} '{sb}'";
}

IUIAutomationCondition Selector()
{
    var parts = new List<IUIAutomationCondition>();
    if (Opt("aid") is { } aid) parts.Add(uia.CreatePropertyCondition(UIA_PropertyIds.UIA_AutomationIdPropertyId, aid));
    if (Opt("name") is { } name) parts.Add(uia.CreatePropertyCondition(UIA_PropertyIds.UIA_NamePropertyId, name));
    if (Opt("class") is { } cls) parts.Add(uia.CreatePropertyCondition(UIA_PropertyIds.UIA_ClassNamePropertyId, cls));
    if (parts.Count == 0) return uia.CreateTrueCondition();
    var c = parts[0];
    for (var i = 1; i < parts.Count; i++) c = uia.CreateAndCondition(c, parts[i]);
    return c;
}

List<IUIAutomationElement> Find(int max)
{
    var root = MainWindow();
    if (Opt("within-aid") is { } within)
        root = root.FindFirst(TreeScope.TreeScope_Subtree, uia.CreatePropertyCondition(UIA_PropertyIds.UIA_AutomationIdPropertyId, within)) ?? throw new InvalidOperationException("within-aid not found");
    var contains = Opt("name-contains");
    // FindAll applies the control view; --raw searches the raw view (elements with IsControlElement=false).
    var rawRequest = uia.CreateCacheRequest();
    rawRequest.TreeFilter = uia.RawViewCondition;
    var found = argv.Contains("--raw") ? root.FindAllBuildCache(TreeScope.TreeScope_Subtree, Selector(), rawRequest) : root.FindAll(TreeScope.TreeScope_Subtree, Selector());
    var list = new List<IUIAutomationElement>();
    for (var i = 0; i < found.Length && list.Count < max; i++)
    {
        var e = found.GetElement(i);
        if (argv.Contains("--visible")) { var rr = e.CurrentBoundingRectangle; if (rr.right <= rr.left || rr.bottom <= rr.top) continue; }
        if (contains is null || (e.CurrentName ?? "").Contains(contains, StringComparison.OrdinalIgnoreCase)) list.Add(e);
    }
    // popups and other top-level windows of the process
    if (list.Count == 0)
        foreach (var w in TopWindows())
        {
            var more = w.FindAll(TreeScope.TreeScope_Subtree, Selector());
            for (var i = 0; i < more.Length && list.Count < max; i++)
            {
                var e = more.GetElement(i);
                if (contains is null || (e.CurrentName ?? "").Contains(contains, StringComparison.OrdinalIgnoreCase)) list.Add(e);
            }
        }
    return list;
}

string Describe(IUIAutomationElement e)
{
    var r = e.CurrentBoundingRectangle;
    return Redact($"{e.CurrentLocalizedControlType} name='{e.CurrentName}' aid='{e.CurrentAutomationId}' class='{e.CurrentClassName}' fw='{e.CurrentFrameworkId}' rect=[{r.left},{r.top},{r.right},{r.bottom}] offscreen={e.CurrentIsOffscreen} enabled={e.CurrentIsEnabled}")!;
}

switch (command)
{
    case "windows":
        foreach (var w in TopWindows()) Console.WriteLine(Describe(w) + $" hwnd=0x{w.CurrentNativeWindowHandle:X}");
        return 0;

    case "find":
        {
            var sw = Stopwatch.StartNew();
            var matches = Find(OptInt("max", 50));
            foreach (var e in matches) Console.WriteLine(Describe(e) + " patterns=" + string.Join(",", Patterns(e)));
            Console.WriteLine($"# {matches.Count} match(es) in {sw.ElapsedMilliseconds} ms");
            return matches.Count > 0 ? 0 : 1;
        }

    case "click":
        {
            // Last resort: a real mouse click at the centre of the element (moves the cursor; needs the window in front).
            var target = Find(OptInt("index", 0) + 1).ElementAtOrDefault(OptInt("index", 0));
            if (target is null) { Console.Error.WriteLine("no match"); return 1; }
            Console.WriteLine("target: " + Describe(target));
            Console.WriteLine("foreground before: " + Foreground());
            var r = target.CurrentBoundingRectangle;
            int x = (r.left + r.right) / 2 + OptInt("dx", 0), y = (r.top + r.bottom) / 2 + OptInt("dy", 0);
            Native.SetCursorPos(x, y);
            Thread.Sleep(80);
            Native.mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
            Native.mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
            Thread.Sleep(OptInt("settle-ms", 800));
            Console.WriteLine($"used: mouse click at {x},{y}");
            Console.WriteLine("foreground after: " + Foreground());
            return 0;
        }

    case "invoke" or "select" or "expand" or "collapse" or "scrollinto" or "toggle" or "legacy":
        {
            var target = Find(OptInt("index", 0) + 1).ElementAtOrDefault(OptInt("index", 0));
            if (target is null) { Console.Error.WriteLine("no match"); return 1; }
            Console.WriteLine("target: " + Describe(target));
            Console.WriteLine("foreground before: " + Foreground());
            var used = Act(command, target);
            Thread.Sleep(OptInt("settle-ms", 800));
            Console.WriteLine("used: " + used);
            Console.WriteLine("foreground after: " + Foreground());
            return used.StartsWith("none", StringComparison.Ordinal) ? 1 : 0;
        }

    case "virt":
        {
            // Virtualization check on a list: realized children vs ItemContainer enumeration; realize and scroll to the last item, then back to the top.
            var list = Find(OptInt("index", 0) + 1).ElementAtOrDefault(OptInt("index", 0));
            if (list is null) { Console.Error.WriteLine("no match"); return 1; }
            Console.WriteLine("list: " + Describe(list));
            var realized = list.FindAll(TreeScope.TreeScope_Children, uia.CreateTrueCondition()).Length;
            var container = (IUIAutomationItemContainerPattern)list.GetCurrentPattern(UIA_PatternIds.UIA_ItemContainerPatternId);
            var sw = Stopwatch.StartNew();
            var all = new List<IUIAutomationElement>();
            IUIAutomationElement? item = null;
            while ((item = container.FindItemByProperty(item, 0, null)) is not null && all.Count < 5000) all.Add(item);
            Console.WriteLine($"children in tree (control view): {realized}; ItemContainer items: {all.Count} in {sw.ElapsedMilliseconds} ms");
            var virtualizedCount = all.Count(e => { try { return e.GetCurrentPattern(UIA_PatternIds.UIA_VirtualizedItemPatternId) is not null && (e.CurrentBoundingRectangle.right == 0); } catch (COMException) { return false; } });
            Console.WriteLine($"items with empty rect (not realized): {virtualizedCount}");
            var last = all.LastOrDefault();
            if (last is not null)
            {
                if (last.GetCurrentPattern(UIA_PatternIds.UIA_VirtualizedItemPatternId) is IUIAutomationVirtualizedItemPattern v) { v.Realize(); Console.WriteLine("Realize() called on last"); }
                if (last.GetCurrentPattern(UIA_PatternIds.UIA_ScrollItemPatternId) is IUIAutomationScrollItemPattern s) { s.ScrollIntoView(); Console.WriteLine("ScrollIntoView() called on last"); }
                Thread.Sleep(1000);
                Console.WriteLine("last after: " + Describe(last));
                var raw = uia.CreateCacheRequest(); raw.TreeFilter = uia.RawViewCondition;
                var names = last.FindAllBuildCache(TreeScope.TreeScope_Descendants, uia.CreatePropertyCondition(UIA_PropertyIds.UIA_ClassNamePropertyId, "TextBlock"), raw);
                for (var i = 0; i < names.Length; i++) Console.WriteLine("  text: " + Redact(names.GetElement(i).CurrentName));
            }
            if (list.GetCurrentPattern(UIA_PatternIds.UIA_ScrollPatternId) is IUIAutomationScrollPattern sp) { sp.SetScrollPercent(-1, 0); Console.WriteLine("scrolled back to top"); }
            return 0;
        }

    case "shot":
        {
            var hwnd = (IntPtr)MainWindow().CurrentNativeWindowHandle;
            Shot(hwnd, Opt("out") ?? "shot.png");
            Console.WriteLine("saved " + Opt("out"));
            return 0;
        }

    case "dump":
        return Dump();

    default:
        Console.Error.WriteLine("unknown command " + command);
        return 2;
}

string Act(string verb, IUIAutomationElement e)
{
    object? P(int id) { try { return e.GetCurrentPattern(id); } catch (COMException) { return null; } }
    switch (verb)
    {
        case "invoke":
            if (P(UIA_PatternIds.UIA_InvokePatternId) is IUIAutomationInvokePattern inv) { inv.Invoke(); return "Invoke"; }
            if (P(UIA_PatternIds.UIA_SelectionItemPatternId) is IUIAutomationSelectionItemPattern sel) { sel.Select(); return "SelectionItem.Select"; }
            if (P(UIA_PatternIds.UIA_TogglePatternId) is IUIAutomationTogglePattern tog) { tog.Toggle(); return "Toggle"; }
            return "none (no Invoke/SelectionItem/Toggle)";
        case "toggle":
            if (P(UIA_PatternIds.UIA_TogglePatternId) is IUIAutomationTogglePattern tg) { tg.Toggle(); return "Toggle"; }
            return "none (no Toggle)";
        case "legacy":
            if (P(UIA_PatternIds.UIA_LegacyIAccessiblePatternId) is IUIAutomationLegacyIAccessiblePattern la) { la.DoDefaultAction(); return "LegacyIAccessible.DoDefaultAction"; }
            return "none (no LegacyIAccessible)";
        case "select":
            if (P(UIA_PatternIds.UIA_SelectionItemPatternId) is IUIAutomationSelectionItemPattern s) { s.Select(); return "SelectionItem.Select"; }
            return "none (no SelectionItem)";
        case "expand":
            if (P(UIA_PatternIds.UIA_ExpandCollapsePatternId) is IUIAutomationExpandCollapsePattern x) { x.Expand(); return "ExpandCollapse.Expand"; }
            return "none (no ExpandCollapse)";
        case "collapse":
            if (P(UIA_PatternIds.UIA_ExpandCollapsePatternId) is IUIAutomationExpandCollapsePattern c) { c.Collapse(); return "ExpandCollapse.Collapse"; }
            return "none (no ExpandCollapse)";
        case "scrollinto":
            if (P(UIA_PatternIds.UIA_ScrollItemPatternId) is IUIAutomationScrollItemPattern si) { si.ScrollIntoView(); return "ScrollItem.ScrollIntoView"; }
            return "none (no ScrollItem)";
    }
    return "none";
}

IEnumerable<string> Patterns(IUIAutomationElement e)
{
    foreach (var (name, prop) in PatternProps)
    {
        object v;
        try { v = e.GetCurrentPropertyValue(prop); } catch (COMException) { continue; }
        if (v is true) yield return name;
    }
}

int Dump()
{
    var outPath = Opt("out") ?? throw new ArgumentException("--out required");
    var maxDepth = OptInt("max-depth", 200);
    var maxNodes = OptInt("max-nodes", 200_000);
    var timeout = TimeSpan.FromSeconds(OptInt("timeout", 120));
    var sw = Stopwatch.StartNew();
    var fgBefore = Foreground();

    IUIAutomationElement root;
    if (Opt("root-aid") is not null || Opt("root-name") is not null)
    {
        var c = Opt("root-aid") is { } a ? uia.CreatePropertyCondition(UIA_PropertyIds.UIA_AutomationIdPropertyId, a)
                                         : uia.CreatePropertyCondition(UIA_PropertyIds.UIA_NamePropertyId, Opt("root-name"));
        root = MainWindow().FindFirst(TreeScope.TreeScope_Subtree, c) ?? throw new InvalidOperationException("root not found");
    }
    else root = MainWindow();

    // Control view first: collect runtime ids so each raw node can say whether the control view has it.
    var controlIds = new HashSet<string>();
    var controlCount = Walk(uia.ControlViewWalker, root, 0, maxDepth, maxNodes, sw, timeout, null, controlIds, out var controlTruncated);
    var controlMs = sw.ElapsedMilliseconds;

    var rawIds = new HashSet<string>();
    var rawRoot = new Dictionary<string, object?>();
    var rawCount = Walk(uia.RawViewWalker, root, 0, maxDepth, maxNodes, sw, timeout, rawRoot, rawIds, out var rawTruncated);
    MarkControl(rawRoot, controlIds);

    var onlyInControl = controlIds.Except(rawIds).Count();
    var meta = new Dictionary<string, object?>
    {
        ["tool"] = "scripts/probes/uia-dump.cs (UIA3 COM CUIAutomation8)",
        ["takenAtUtc"] = DateTime.UtcNow.ToString("o"),
        ["root"] = Redact(Describe(root)),
        ["redacted"] = redact,
        ["rawNodes"] = rawCount,
        ["controlNodes"] = controlCount,
        ["rawOnlyNodes"] = rawIds.Except(controlIds).Count(),
        ["controlOnlyNodes"] = onlyInControl,
        ["rawTruncated"] = rawTruncated,
        ["controlTruncated"] = controlTruncated,
        ["maxDepth"] = maxDepth,
        ["controlWalkMs"] = controlMs,
        ["totalMs"] = sw.ElapsedMilliseconds,
        ["foregroundBefore"] = fgBefore,
        ["foregroundAfter"] = Foreground(),
    };
    var doc = new Dictionary<string, object?> { ["meta"] = meta, ["tree"] = rawRoot };
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
    File.WriteAllText(outPath, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
    var text = new StringBuilder();
    foreach (var kv in meta) text.AppendLine($"# {kv.Key}: {kv.Value}");
    Text(rawRoot, text);
    File.WriteAllText(Path.ChangeExtension(outPath, ".txt"), text.ToString());
    Console.WriteLine(JsonSerializer.Serialize(meta));
    return 0;
}

int Walk(IUIAutomationTreeWalker walker, IUIAutomationElement e, int depth, int maxDepth, int maxNodes, Stopwatch sw, TimeSpan timeout,
         Dictionary<string, object?>? node, HashSet<string> ids, out bool truncated)
{
    truncated = false;
    var count = 1;
    var id = RuntimeId(e);
    ids.Add(id);
    if (node is not null) Fill(node, e, depth, id);
    if (depth >= maxDepth) { truncated = true; if (node is not null) node["truncated"] = "depth"; return count; }
    var children = node is null ? null : new List<object?>();
    IUIAutomationElement? child;
    try { child = walker.GetFirstChildElement(e); } catch (COMException ex) { if (node is not null) node["childError"] = ex.Message; child = null; }
    while (child is not null)
    {
        if (ids.Count >= maxNodes || sw.Elapsed > timeout) { truncated = true; if (node is not null) node["truncated"] = ids.Count >= maxNodes ? "nodes" : "time"; break; }
        var childNode = node is null ? null : new Dictionary<string, object?>();
        count += Walk(walker, child, depth + 1, maxDepth, maxNodes, sw, timeout, childNode, ids, out var t);
        truncated |= t;
        children?.Add(childNode);
        try { child = walker.GetNextSiblingElement(child); } catch (COMException ex) { if (node is not null) node["siblingError"] = ex.Message; child = null; }
    }
    if (children is { Count: > 0 }) node!["children"] = children;
    return count;
}

void Fill(Dictionary<string, object?> n, IUIAutomationElement e, int depth, string id)
{
    T? Try<T>(Func<T> f) { try { return f(); } catch (COMException) { return default; } catch (InvalidCastException) { return default; } }
    n["depth"] = depth;
    n["runtimeId"] = id;
    n["controlType"] = Try(() => ControlTypeName(e.CurrentControlType));
    n["localizedControlType"] = Try(() => e.CurrentLocalizedControlType);
    n["name"] = Redact(Try(() => e.CurrentName));
    n["automationId"] = Redact(Try(() => e.CurrentAutomationId));
    n["className"] = Try(() => e.CurrentClassName);
    n["frameworkId"] = Try(() => e.CurrentFrameworkId);
    var r = Try(() => e.CurrentBoundingRectangle);
    n["rect"] = new[] { r.left, r.top, r.right - r.left, r.bottom - r.top };
    n["isOffscreen"] = Try(() => e.CurrentIsOffscreen != 0);
    n["isEnabled"] = Try(() => e.CurrentIsEnabled != 0);
    n["hasKeyboardFocus"] = Try(() => e.CurrentHasKeyboardFocus != 0);
    var hwnd = Try(() => e.CurrentNativeWindowHandle);
    if (hwnd != IntPtr.Zero) n["hwnd"] = $"0x{hwnd:X}";
    var patterns = Patterns(e).ToList();
    n["patterns"] = patterns;
    object? V(int prop) { try { var v = e.GetCurrentPropertyValue(prop); return v is null || v == DBNull.Value ? null : v is string s ? Redact(s) : v; } catch (COMException) { return null; } }
    if (patterns.Contains("Value")) { n["value"] = V(UIA_PropertyIds.UIA_ValueValuePropertyId); n["valueReadOnly"] = V(UIA_PropertyIds.UIA_ValueIsReadOnlyPropertyId); }
    if (patterns.Contains("RangeValue")) n["range"] = new[] { V(UIA_PropertyIds.UIA_RangeValueValuePropertyId), V(UIA_PropertyIds.UIA_RangeValueMinimumPropertyId), V(UIA_PropertyIds.UIA_RangeValueMaximumPropertyId) };
    if (patterns.Contains("Toggle")) n["toggleState"] = V(UIA_PropertyIds.UIA_ToggleToggleStatePropertyId);
    if (patterns.Contains("ExpandCollapse")) n["expandState"] = V(UIA_PropertyIds.UIA_ExpandCollapseExpandCollapseStatePropertyId);
    if (patterns.Contains("SelectionItem")) n["isSelected"] = V(UIA_PropertyIds.UIA_SelectionItemIsSelectedPropertyId);
    if (patterns.Contains("Grid")) n["grid"] = new[] { V(UIA_PropertyIds.UIA_GridRowCountPropertyId), V(UIA_PropertyIds.UIA_GridColumnCountPropertyId) };
    if (patterns.Contains("Scroll")) n["scroll"] = new { v = V(UIA_PropertyIds.UIA_ScrollVerticalScrollPercentPropertyId), vView = V(UIA_PropertyIds.UIA_ScrollVerticalViewSizePropertyId), h = V(UIA_PropertyIds.UIA_ScrollHorizontalScrollPercentPropertyId) };
    if (patterns.Contains("LegacyIAccessible"))
        n["legacy"] = new { name = V(UIA_PropertyIds.UIA_LegacyIAccessibleNamePropertyId), value = V(UIA_PropertyIds.UIA_LegacyIAccessibleValuePropertyId), defaultAction = V(UIA_PropertyIds.UIA_LegacyIAccessibleDefaultActionPropertyId), role = V(UIA_PropertyIds.UIA_LegacyIAccessibleRolePropertyId) };
    if (patterns.Contains("Text"))
        n["text"] = Try(() =>
        {
            var tp = (IUIAutomationTextPattern)e.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId);
            var s = tp.DocumentRange.GetText(2000);
            return Redact(s);
        });
}

void MarkControl(Dictionary<string, object?> n, HashSet<string> controlIds)
{
    if (n.TryGetValue("runtimeId", out var id) && id is string s && !controlIds.Contains(s)) n["rawOnly"] = true;
    if (n.TryGetValue("children", out var ch) && ch is List<object?> list)
        foreach (var c in list) if (c is Dictionary<string, object?> d) MarkControl(d, controlIds);
}

void Text(Dictionary<string, object?> n, StringBuilder sb)
{
    var depth = n["depth"] is int d ? d : 0;
    var parts = new List<string> { $"{n["controlType"]}" };
    if (n["name"] is string name && name.Length > 0) parts.Add($"\"{Trunc(name)}\"");
    if (n["automationId"] is string aid && aid.Length > 0) parts.Add($"#{aid}");
    if (n["className"] is string cls && cls.Length > 0) parts.Add($".{cls}");
    if (n.TryGetValue("value", out var v) && v is string vs && vs.Length > 0) parts.Add($"value=\"{Trunc(vs)}\"");
    if (n.TryGetValue("text", out var t) && t is string ts && ts.Length > 0) parts.Add($"text=\"{Trunc(ts)}\"");
    if (n.TryGetValue("isSelected", out var sel) && sel is true) parts.Add("selected");
    if (n.TryGetValue("expandState", out var ex) && ex is not null) parts.Add($"expand={ex}");
    if (n.TryGetValue("toggleState", out var tg) && tg is not null) parts.Add($"toggle={tg}");
    if (n["isOffscreen"] is true) parts.Add("offscreen");
    if (n["isEnabled"] is false) parts.Add("disabled");
    if (n.TryGetValue("rawOnly", out var ro) && ro is true) parts.Add("[raw-only]");
    if (n["patterns"] is List<string> ps && ps.Count > 0) parts.Add("{" + string.Join(",", ps.Where(p => p != "LegacyIAccessible")) + "}");
    if (n.TryGetValue("truncated", out var tr)) parts.Add($"TRUNCATED:{tr}");
    sb.Append(' ', depth * 2).AppendLine(string.Join(" ", parts));
    if (n.TryGetValue("children", out var ch) && ch is List<object?> list)
        foreach (var c in list) if (c is Dictionary<string, object?> dd) Text(dd, sb);
}

string? Redact(string? s)
{
    if (!redact || s is null) return s;
    s = System.Text.RegularExpressions.Regex.Replace(s, @"(https?://[^\s?'""]+)\?[^\s'""]*", "$1?<query redacted>");
    s = System.Text.RegularExpressions.Regex.Replace(s, @"[\w.+-]+@[\w-]+(\.[\w-]+)+", "<email>");
    s = System.Text.RegularExpressions.Regex.Replace(s, @"(?i)\b(authToken|token|password|session\w*)=[^&\s'""]+", "$1=<redacted>");
    s = System.Text.RegularExpressions.Regex.Replace(s, @"(?<![\d.,])\d{6,10}(?![\d.,])", m => new string('#', m.Length));
    return s;
}

static string Trunc(string s) { s = s.Replace("\r", " ").Replace("\n", "âŽ"); return s.Length > 120 ? s[..120] + "â€¦" : s; }

string RuntimeId(IUIAutomationElement e)
{
    try { var a = (int[])e.GetRuntimeId(); return string.Join(".", a); } catch { return Guid.NewGuid().ToString("N"); }
}

static string ControlTypeName(int id) => id switch
{
    50000 => "Button", 50001 => "Calendar", 50002 => "CheckBox", 50003 => "ComboBox", 50004 => "Edit", 50005 => "Hyperlink",
    50006 => "Image", 50007 => "ListItem", 50008 => "List", 50009 => "Menu", 50010 => "MenuBar", 50011 => "MenuItem",
    50012 => "ProgressBar", 50013 => "RadioButton", 50014 => "ScrollBar", 50015 => "Slider", 50016 => "Spinner",
    50017 => "StatusBar", 50018 => "Tab", 50019 => "TabItem", 50020 => "Text", 50021 => "ToolBar", 50022 => "ToolTip",
    50023 => "Tree", 50024 => "TreeItem", 50025 => "Custom", 50026 => "Group", 50027 => "Thumb", 50028 => "DataGrid",
    50029 => "DataItem", 50030 => "Document", 50031 => "SplitButton", 50032 => "Window", 50033 => "Pane", 50034 => "Header",
    50035 => "HeaderItem", 50036 => "Table", 50037 => "TitleBar", 50038 => "Separator", 50039 => "SemanticZoom", 50040 => "AppBar",
    _ => id.ToString(System.Globalization.CultureInfo.InvariantCulture),
};

void Shot(IntPtr hwnd, string path)
{
    Native.GetWindowRect(hwnd, out var r);
    var w = r.Right - r.Left; var h = r.Bottom - r.Top;
    using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(bmp))
    {
        var hdc = g.GetHdc();
        Native.PrintWindow(hwnd, hdc, 2); // PW_RENDERFULLCONTENT
        g.ReleaseHdc(hdc);
    }
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
    bmp.Save(path, ImageFormat.Png);
}

partial class Program
{
    static readonly (string Name, int Prop)[] PatternProps =
    [
        ("Invoke", UIA_PropertyIds.UIA_IsInvokePatternAvailablePropertyId),
        ("SelectionItem", UIA_PropertyIds.UIA_IsSelectionItemPatternAvailablePropertyId),
        ("Selection", UIA_PropertyIds.UIA_IsSelectionPatternAvailablePropertyId),
        ("ExpandCollapse", UIA_PropertyIds.UIA_IsExpandCollapsePatternAvailablePropertyId),
        ("Toggle", UIA_PropertyIds.UIA_IsTogglePatternAvailablePropertyId),
        ("Value", UIA_PropertyIds.UIA_IsValuePatternAvailablePropertyId),
        ("RangeValue", UIA_PropertyIds.UIA_IsRangeValuePatternAvailablePropertyId),
        ("Text", UIA_PropertyIds.UIA_IsTextPatternAvailablePropertyId),
        ("Scroll", UIA_PropertyIds.UIA_IsScrollPatternAvailablePropertyId),
        ("ScrollItem", UIA_PropertyIds.UIA_IsScrollItemPatternAvailablePropertyId),
        ("Grid", UIA_PropertyIds.UIA_IsGridPatternAvailablePropertyId),
        ("GridItem", UIA_PropertyIds.UIA_IsGridItemPatternAvailablePropertyId),
        ("Table", UIA_PropertyIds.UIA_IsTablePatternAvailablePropertyId),
        ("TableItem", UIA_PropertyIds.UIA_IsTableItemPatternAvailablePropertyId),
        ("ItemContainer", UIA_PropertyIds.UIA_IsItemContainerPatternAvailablePropertyId),
        ("VirtualizedItem", UIA_PropertyIds.UIA_IsVirtualizedItemPatternAvailablePropertyId),
        ("Window", UIA_PropertyIds.UIA_IsWindowPatternAvailablePropertyId),
        ("LegacyIAccessible", UIA_PropertyIds.UIA_IsLegacyIAccessiblePatternAvailablePropertyId),
    ];
}

static class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
}
