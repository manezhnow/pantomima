using System.Globalization;
using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Engine;

/// An app the driver knows: launched (owned, closed by the driver) or attached (never closed).
internal sealed class AppEntry(string id, int pid, LaunchedProcess? process)
{
    private int _refCounter;

    public string Id { get; } = id;
    public int Pid { get; } = pid;
    /// The process this driver started (rule 18), recognised by handle and start time; null when attached.
    public LaunchedProcess? Process { get; } = process;

    public bool Owned => Process is not null;

    /// Refs of the latest snapshot. Replaced as a whole by the next one.
    public Dictionary<string, NodeId> Refs { get; set; } = new(StringComparer.Ordinal);

    /// The read generation the refs come from: the adapter keeps its handles until no app holds it.
    public Epoch RefsEpoch { get; set; } = Epoch.First;

    /// Refs keep counting across snapshots ("e1".."e40", then "e41".."e80"), so a ref from an
    /// older snapshot is recognisably stale instead of silently naming another element.
    public string NextRef() => "e" + (++_refCounter).ToString(CultureInfo.InvariantCulture);

    public NodeId Resolve(string reference)
    {
        if (Refs.TryGetValue(reference, out var id)) return id;
        if (reference.Length > 1 && reference[0] == 'e'
            && int.TryParse(reference.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            && n >= 1 && n <= _refCounter)
        {
            throw new DriverException(ErrorKind.StaleRef, $"ref {reference} is from an older snapshot of {Id}",
                "take a new snapshot and use its refs");
        }
        throw new DriverException(ErrorKind.NotFound, $"ref {reference} was never issued for {Id}",
            "refs come from the snapshot tool of the same app");
    }
}

internal sealed class AppRegistry
{
    private readonly Dictionary<string, AppEntry> _apps = new(StringComparer.Ordinal);
    private int _next;

    public AppEntry Add(int pid, LaunchedProcess? process)
    {
        var id = "app-" + (++_next).ToString(CultureInfo.InvariantCulture);
        var app = new AppEntry(id, pid, process);
        _apps[id] = app;
        return app;
    }

    public AppEntry Get(string appId) =>
        _apps.TryGetValue(appId, out var app)
            ? app
            : throw new DriverException(ErrorKind.AppNotFound, $"no app with id \"{appId}\"", "use the appId from app.launch or app.attach");

    public void Remove(string appId) => _apps.Remove(appId);

    public IReadOnlyList<AppEntry> Owned() => _apps.Values.Where(a => a.Owned).ToList();

    /// The oldest read generation an app's refs still hold, or null when no app holds refs.
    public Epoch? OldestHeld() => _apps.Values.Where(a => a.Refs.Count > 0).Select(a => (Epoch?)a.RefsEpoch).Min();
}
