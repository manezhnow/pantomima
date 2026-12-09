using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Testkit;

/// One running copy of a scene screen (fixtures/scene/scene.json) in the fake platform. The window
/// shows 100 ms after launch, as in the real scene; time comes from the engine's clock.
internal abstract class SceneScreen(int pid, IClock clock)
{
    private readonly TimeSpan _born = clock.Now;

    public int Pid { get; } = pid;
    public abstract string WindowTitle { get; }
    public bool HasWindow => Age >= TimeSpan.FromMilliseconds(100);
    protected TimeSpan Age => clock.Now - _born;

    /// The screen's window and everything in it, built afresh on every read.
    public abstract El Build();

    /// The element with this key, or null when it is not there now.
    public abstract El? Find(string key);

    /// One element of the simulated UI.
    internal sealed record El(string Key, Role Role, string? Name, string? TestId)
    {
        public string? Value { get; init; }
        public bool Enabled { get; init; } = true;
        public bool? Checked { get; init; }
        public Bounds Bounds { get; init; } = new(0, 0, 100, 24);
        public List<El> Children { get; } = [];
    }
}

/// The scene's `rows` screen: a table of 10 000 rows, row n named `Row {n:D5}`, and the status line,
/// for the perf budget of rule 11. Every row is in the tree, as in a list that does not virtualize:
/// the fake has no item lookup (rule 20), so this is the engine's worst case of a full read.
internal sealed class SceneRows(int pid, IClock clock) : SceneScreen(pid, clock)
{
    public const string Title = "Pantomima Scene: rows";
    public const int RowCount = 10_000;

    public override string WindowTitle => Title;

    /// The screen never changes, so it is built once per app, like a UI that is already laid out.
    private El? _window;

    public override El Build() => _window ??= Layout();

    private static El Layout()
    {
        var window = new El("window", Role.Window, Title, "") { Bounds = new Bounds(100, 100, 320, 480) };
        var table = new El("rows", Role.Table, "Rows", "rows") { Bounds = new Bounds(116, 116, 288, 420) };
        for (var n = 1; n <= RowCount; n++)
        {
            var name = RowName(n);
            // Rows past the visible area of the table have bounds below it, like a scrolled-out row.
            table.Children.Add(new El("row-" + n, Role.Row, name, null) { Value = name, Bounds = new Bounds(116, 140 + ((n - 1) * 20), 288, 20) });
        }
        window.Children.Add(table);
        window.Children.Add(new El("rows-status", Role.Text, $"{RowCount} rows", "rows-status") { Value = $"{RowCount} rows", Bounds = new Bounds(116, 544, 288, 20) });
        return window;
    }

    public override El? Find(string key)
    {
        if (key == "window") return Build();
        if (key == "rows") return Build().Children[0];
        if (key == "rows-status") return Build().Children[1];
        return key.StartsWith("row-", StringComparison.Ordinal) && int.TryParse(key.AsSpan(4), out var n) && n is >= 1 and <= RowCount
            ? new El(key, Role.Row, RowName(n), null) { Value = RowName(n) }
            : null;
    }

    public static string RowName(int n) => $"Row {n:D5}";
}
