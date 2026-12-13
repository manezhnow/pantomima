using System.Globalization;
using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Engine;

/// An app the driver knows: launched (owned, closed by the driver) or attached (never closed).
internal sealed class AppEntry(string id, int pid, LaunchedProcess? process)
{
    public string Id { get; } = id;
    public int Pid { get; } = pid;
    /// The process this driver started (rule 18), recognised by handle and start time; null when attached.
    public LaunchedProcess? Process { get; } = process;

    public bool Owned => Process is not null;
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
}
