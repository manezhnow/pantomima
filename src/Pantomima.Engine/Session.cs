using System.Globalization;
using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Engine;

/// One client of the engine: a JSON-RPC connection or an MCP session (ADR 0006, "Входной порт и
/// сессии"). Apps belong to the driver and every session sees them all; snapshot refs belong to the
/// session that took the snapshot, so two clients never resolve or invalidate each other's refs.
/// Open with <see cref="IAutomation.OpenSession"/>, close with <see cref="IAutomation.CloseSession"/>.
public sealed class Session
{
    private readonly Dictionary<string, RefTable> _refs = new(StringComparer.Ordinal);

    internal Session(string id) => Id = id;

    /// For logs: "s1", "s2", ...
    public string Id { get; }

    internal RefTable RefsOf(string appId)
    {
        if (!_refs.TryGetValue(appId, out var table)) _refs[appId] = table = new RefTable();
        return table;
    }

    internal void Forget(string appId) => _refs.Remove(appId);

    /// The oldest read generation this session's refs hold, or null when it holds none.
    internal Epoch? OldestHeld() => _refs.Values.Where(t => t.Refs.Count > 0).Select(t => (Epoch?)t.Epoch).Min();

    public override string ToString() => Id;
}

/// The refs of one app's latest snapshot in one session.
internal sealed class RefTable
{
    private int _counter;

    /// Refs of the latest snapshot. Replaced as a whole by the next one.
    public Dictionary<string, NodeId> Refs { get; private set; } = new(StringComparer.Ordinal);

    /// The read generation the refs come from: the adapter keeps its handles until no session holds it.
    public Epoch Epoch { get; private set; } = Epoch.First;

    /// Refs keep counting across snapshots ("e1".."e40", then "e41".."e80"), so a ref from an
    /// older snapshot is recognisably stale instead of silently naming another element.
    public string NextRef() => "e" + (++_counter).ToString(CultureInfo.InvariantCulture);

    public void Replace(Dictionary<string, NodeId> refs, Epoch epoch)
    {
        Refs = refs;
        Epoch = epoch;
    }

    public NodeId Resolve(string appId, string reference)
    {
        if (Refs.TryGetValue(reference, out var id)) return id;
        if (reference.Length > 1 && reference[0] == 'e'
            && int.TryParse(reference.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            && n >= 1 && n <= _counter)
        {
            throw new DriverException(ErrorKind.StaleRef, $"ref {reference} is from an older snapshot of {appId}",
                "take a new snapshot and use its refs");
        }
        throw new DriverException(ErrorKind.NotFound, $"ref {reference} was never issued for {appId} in this session",
            "refs come from the snapshot tool of the same app, in the same connection");
    }
}
