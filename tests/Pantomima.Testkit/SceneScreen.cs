using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Testkit;

/// One element of a simulated screen, built afresh on every read.
internal sealed record SceneEl(string Key, Role Role, string? Name, string? TestId)
{
    public string? Value { get; init; }
    public bool Enabled { get; init; } = true;
    public bool? Checked { get; init; }
    public Bounds Bounds { get; init; } = new(0, 0, 100, 24);

    /// Outside the visible area of its window or list, as the adapters report it.
    public bool Offscreen { get; init; }

    public bool? Selected { get; init; }

    /// A virtualizing list or grid (UIA ItemContainer).
    public bool ItemContainer { get; init; }

    public List<SceneEl> Children { get; } = [];
}

/// The scene's launch options (fixtures/scene/README.md) that the fake honours, plus two of its own
/// for rule 14: `--effect-delay-ms n` applies every effect of the form screen n ms late, and
/// `--noop-effects` never applies them (the "success without effect" of fact win.uia.invoke-silent-noop).
internal sealed record SceneOptions(string Screen, int HangMs, int EffectDelayMs, bool NoopEffects)
{
    public static SceneOptions Parse(IReadOnlyList<string> args)
    {
        string? Value(string name)
        {
            for (var i = 0; i < args.Count - 1; i++)
                if (args[i] == name) return args[i + 1];
            return null;
        }
        int Int(string name, int fallback) =>
            Value(name) is { } v ? int.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : fallback;
        return new SceneOptions(Value("--screen") ?? "form", Int("--hang-ms", 5000), Int("--effect-delay-ms", 0), args.Contains("--noop-effects"));
    }
}

/// One simulated copy of a screen of the scene (fixtures/scene/scene.json). The window shows 100 ms
/// after launch, as in the real scene. Time comes from the clock the engine uses, so a fake clock
/// makes it deterministic.
internal abstract class SceneScreen(int pid, IClock clock)
{
    private readonly TimeSpan _born = clock.Now;

    public int Pid { get; } = pid;

    protected IClock Clock { get; } = clock;

    protected TimeSpan Age => Clock.Now - _born;

    public bool HasWindow => Age >= TimeSpan.FromMilliseconds(100);

    /// Until when the app's UI thread is blocked (the hang button): accessibility calls get no answer.
    public TimeSpan HungUntil { get; protected set; }

    public bool Hung => Clock.Now < HungUntil;

    public abstract string Title { get; }

    public abstract SceneEl Build();

    /// The element with this key in the current UI, or null when it is not there (any more).
    public virtual SceneEl? Find(string key)
    {
        var stack = new Stack<SceneEl>();
        stack.Push(Build());
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (e.Key == key) return e;
            foreach (var c in e.Children) stack.Push(c);
        }
        return null;
    }

    public virtual Delivered Activate(NodeId node, SceneEl el) =>
        throw new PlatformException(PlatformFailure.NoSemanticRoute, $"{el.Role.WireName()} \"{el.Name}\" has no Invoke or Toggle pattern");

    public virtual Delivered SetValue(NodeId node, SceneEl el, string value) =>
        throw new PlatformException(PlatformFailure.NoSemanticRoute, $"{el.Role.WireName()} \"{el.Name}\" has no Value pattern");

    /// The key of the element with the keyboard focus inside this window, if any.
    public string? Focused { get; private set; }

    public virtual Delivered Focus(NodeId node, SceneEl el)
    {
        if (el.Role is Role.Text or Role.Window) throw new PlatformException(PlatformFailure.NotActionable, $"{el.Role.WireName()} \"{el.Name}\" cannot take the focus");
        if (!el.Enabled) throw new PlatformException(PlatformFailure.NotActionable, $"{el.Name} is disabled");
        Focused = el.Key;
        return Delivered.Proven(Route.Focus, new Proof(node, ProofField.Focused, "true"));
    }

    /// Keys that reached this window (it is in front); a screen without text input ignores them.
    public virtual void Press(Chord chord)
    {
    }

    public virtual void Type(string text)
    {
    }

    /// The topmost element at a point: the deepest one whose bounds hold it, in a window that is on
    /// top there (an overlay before the window under it). Null outside every window.
    public SceneEl? At(int x, int y)
    {
        SceneEl? Deepest(SceneEl e)
        {
            if (!Holds(e.Bounds, x, y)) return null;
            for (var i = e.Children.Count - 1; i >= 0; i--)
                if (Deepest(e.Children[i]) is { } hit) return hit;
            return e;
        }
        var window = Build();
        foreach (var top in TopWindows(window))
            if (Deepest(top) is { } hit) return hit;
        return Deepest(window);
    }

    /// Windows of this app that float over the main one (an overlay), topmost first.
    protected virtual IEnumerable<SceneEl> TopWindows(SceneEl window) => [];

    private static bool Holds(Bounds b, int x, int y) => !b.IsEmpty && x >= b.X && x < b.X + b.W && y >= b.Y && y < b.Y + b.H;

    /// What a real left click at (x, y) does: the element there gets it, if the app would act on it.
    public virtual void PointerClick(int x, int y, NodeId at)
    {
        if (At(x, y) is { Enabled: true, Role: Role.Button or Role.Checkbox } e) Activate(at, e);
    }

    /// The key of a container's item by name, else testId, realized or not; null when none.
    public virtual string? FindItem(string container, Selector item) => null;

    /// Brings an item found by <see cref="FindItem"/> into the tree and into view.
    public virtual void RealizeItem(string item) =>
        throw new PlatformException(PlatformFailure.Unsupported, "not a virtualized item");

    public virtual int? ItemCount(string container) => null;

    /// Builds the screen named by `--screen` (default form).
    public static SceneScreen Open(int pid, IClock clock, IReadOnlyList<string> args)
    {
        var o = SceneOptions.Parse(args);
        return o.Screen switch
        {
            "form" => new SceneForm(pid, clock, o),
            "rows" => new SceneRows(pid, clock),
            "faults" => new SceneFaults(pid, clock, o),
            "effects" => new SceneEffects(pid, clock),
            _ => throw new PlatformException(PlatformFailure.Other, $"the scene has no screen {o.Screen}"),
        };
    }
}

/// Screen "rows": a virtualized table of 10 000 rows with one column. As on WPF, only the rows around
/// the visible ones are realized (in the tree); the rows past the bottom of the list are realized but
/// off screen.
internal sealed class SceneRows(int pid, IClock clock) : SceneScreen(pid, clock)
{
    public const int RowCount = 10000;
    public const int VisibleRows = 20;

    /// Realized rows past the visible ones (WPF's virtualization cache).
    public const int BufferRows = 6;

    private const int RowHeight = 20;

    /// The first visible row, 0-based.
    public int Top { get; set; }

    /// The selected row, 0-based, or -1.
    public int SelectedRow { get; set; } = -1;

    public override string Title => "Pantomima Scene: rows";

    public static string CellText(int index) => $"Row {index + 1:D5}";

    public override SceneEl Build()
    {
        var window = new SceneEl("window", Role.Window, Title, null) { Bounds = new Bounds(100, 100, 320, 480) };
        var table = new SceneEl("rows", Role.Table, "Rows", "rows") { Bounds = new Bounds(116, 116, 288, 420), ItemContainer = true };
        var last = Math.Min(RowCount, Top + VisibleRows + BufferRows);
        for (var i = Top; i < last; i++)
        {
            var slot = i - Top;
            var offscreen = slot >= VisibleRows;
            var bounds = new Bounds(117, 136 + slot * RowHeight, 286, RowHeight);
            var row = new SceneEl($"row:{i}", Role.Row, CellText(i), null) { Bounds = bounds, Offscreen = offscreen, Selected = i == SelectedRow };
            row.Children.Add(new SceneEl($"cell:{i}", Role.Cell, CellText(i), null) { Bounds = bounds, Offscreen = offscreen });
            table.Children.Add(row);
        }
        window.Children.Add(table);
        window.Children.Add(new SceneEl("rows-status", Role.Text, $"{RowCount} rows", "rows-status")
        {
            Value = $"{RowCount} rows",
            Bounds = new Bounds(116, 544, 200, 20),
        });
        return window;
    }

    /// A row's route is SelectionItem.Select (a read-only grid's Invoke fails on WPF).
    public override Delivered Activate(NodeId node, SceneEl el)
    {
        if (el.Role != Role.Row) return base.Activate(node, el);
        SelectedRow = int.Parse(el.Key.AsSpan(4), System.Globalization.CultureInfo.InvariantCulture);
        return Delivered.Proven(Route.Select, new Proof(node, ProofField.Selected, "true"));
    }

    /// Like WPF's FindItemByProperty: the row whose name (its cell text) matches; rows have no testId.
    public override string? FindItem(string container, Selector item)
    {
        if (container != "rows" || item.Name is not { } name || !name.StartsWith("Row ", StringComparison.Ordinal)) return null;
        return int.TryParse(name.AsSpan(4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
               && n >= 1 && n <= RowCount && CellText(n - 1) == name
            ? $"item:{n - 1}"
            : null;
    }

    /// Realize scrolls the row to the top of the view, as DataGrid.ScrollIntoView does for a row below it.
    public override void RealizeItem(string item)
    {
        if (!item.StartsWith("item:", StringComparison.Ordinal)) throw new PlatformException(PlatformFailure.Gone, $"{item} is not an item");
        var index = int.Parse(item.AsSpan(5), System.Globalization.CultureInfo.InvariantCulture);
        if (index >= Top && index < Top + VisibleRows) return;
        Top = Math.Clamp(index, 0, RowCount - VisibleRows);
    }

    public override int? ItemCount(string container) => container == "rows" ? RowCount : null;
}
