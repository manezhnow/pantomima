using Pantomima.Ports;

namespace Pantomima.Testkit;

/// An in-memory process table that behaves like the OS where rule 18 is concerned: the user has
/// apps open, pids are reused, single-instance packaged apps hand back their running copy, and launch
/// stubs hand their launch over and exit. It knows no more than the Windows adapter does (rule 20):
/// processes are told apart by identity (the adapter's handle) and start time, packaged activation of
/// a running app is refused as <see cref="PlatformFailure.AlreadyRunning"/>.
public sealed class FakeProcesses(IClock clock, bool packaged = true) : IProcesses, IPackagedApps
{
    private static readonly DateTimeOffset Boot = new(2026, 12, 9, 8, 0, 0, TimeSpan.Zero);

    private sealed class Proc(int pid, string name, string? aumid, DateTimeOffset startedAt)
    {
        public int Pid { get; } = pid;
        public string Name { get; } = name;
        public string? Aumid { get; } = aumid;
        public DateTimeOffset StartedAt { get; } = startedAt;
        public bool Exited { get; set; }
        public bool IgnoresClose { get; set; }
    }

    private sealed class Launched(Proc proc) : LaunchedProcess
    {
        public Proc Proc { get; } = proc;
        public override int Pid => Proc.Pid;
        public override DateTimeOffset StartedAt => Proc.StartedAt;
    }

    private sealed record Program(string Name, string? HandsOverTo);

    private readonly Dictionary<string, Program> _executables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _packages = new(StringComparer.Ordinal);
    private readonly List<Proc> _all = [];
    private readonly Stack<int> _freed = new();
    private int _nextPid = 4000;
    private long _ticks;

    /// Called when a process starts, with its pid, name and arguments (the scene opens a screen for it).
    public Action<int, string, IReadOnlyList<string>>? Started { get; set; }

    /// Reuse the most recently freed pid for the next process, as Windows often does.
    public bool ReusePids { get; set; }

    /// Pids of the processes running now.
    public IReadOnlyCollection<int> Running => _all.Where(p => !p.Exited).Select(p => p.Pid).ToList();

    public IPackagedApps? Packaged => packaged ? this : null;

    /// An executable at `path` that starts a process called `name`.
    public void AddExecutable(string path, string name) => _executables[path] = new Program(name, null);

    /// A launch stub (calc.exe on Windows 11): it starts, activates the packaged app and exits.
    public void AddStub(string path, string name, string handsOverTo) => _executables[path] = new Program(name, handsOverTo);

    /// A single-instance packaged app.
    public void AddPackage(string aumid, string name) => _packages[aumid] = name;

    /// The user opens an executable or a packaged app outside the driver; returns its pid.
    public int OpenAsUser(string pathOrAumid) =>
        _packages.TryGetValue(pathOrAumid, out var name)
            ? Spawn(name, pathOrAumid, []).Pid
            : Spawn(_executables[pathOrAumid].Name, null, []).Pid;

    /// The process exits by itself (a crash, the user closed it).
    public void Exit(int pid)
    {
        foreach (var p in _all.Where(p => p.Pid == pid && !p.Exited)) End(p);
    }

    /// The process ignores WM_CLOSE and SIGTERM: only a kill ends it.
    public void IgnoreClose(int pid)
    {
        foreach (var p in _all.Where(p => p.Pid == pid && !p.Exited)) p.IgnoresClose = true;
    }

    public string NameOf(int pid) => Live(pid)?.Name ?? throw new InvalidOperationException($"pid {pid} is not running");

    // --- IProcesses

    public LaunchedProcess Start(string path, IReadOnlyList<string> args)
    {
        if (!_executables.TryGetValue(path, out var program)) throw new PlatformException(PlatformFailure.AppNotFound, $"no such file: {path}");
        var proc = Spawn(program.Name, null, args);
        if (program.HandsOverTo is { } aumid)
        {
            if (RunningCopy(aumid) is null) Spawn(_packages[aumid], aumid, args);
            End(proc);
        }
        return new Launched(proc);
    }

    public bool IsRunning(LaunchedProcess process) => !Own(process).Exited;

    public bool IsRunning(int pid) => Live(pid) is not null;

    public string Name(int pid) => Live(pid)?.Name ?? throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");

    public void RequestClose(LaunchedProcess process)
    {
        var p = Own(process);
        if (!p.Exited && !p.IgnoresClose) End(p);
    }

    public void Kill(LaunchedProcess process)
    {
        var p = Own(process);
        if (!p.Exited) End(p);
    }

    public SelfStats Self() => new(0, null);

    // --- IPackagedApps

    public LaunchedProcess Activate(string appUserModelId, IReadOnlyList<string> args)
    {
        if (!_packages.TryGetValue(appUserModelId, out var name))
            throw new PlatformException(PlatformFailure.AppNotFound, $"no packaged app with AUMID {appUserModelId}");
        if (RunningCopy(appUserModelId) is { } running)
        {
            throw new PlatformException(PlatformFailure.AlreadyRunning,
                $"{appUserModelId} is already running (pid {running.Pid}, started before this launch)");
        }
        return new Launched(Spawn(name, appUserModelId, args));
    }

    // ---

    private Proc Own(LaunchedProcess process) =>
        process is Launched l && _all.Contains(l.Proc) ? l.Proc : throw new ArgumentException("not a process this table started", nameof(process));

    private Proc? Live(int pid) => _all.LastOrDefault(p => p.Pid == pid && !p.Exited);

    private Proc? RunningCopy(string aumid) => _all.FirstOrDefault(p => p.Aumid == aumid && !p.Exited);

    private Proc Spawn(string name, string? aumid, IReadOnlyList<string> args)
    {
        var pid = ++_nextPid;
        while (ReusePids && _freed.Count > 0)
        {
            var freed = _freed.Pop();
            if (Live(freed) is not null) continue;
            pid = freed;
            _nextPid--;
            break;
        }
        var proc = new Proc(pid, name, aumid, Boot + clock.Now + TimeSpan.FromTicks(++_ticks));
        _all.Add(proc);
        Started?.Invoke(pid, name, args);
        return proc;
    }

    private void End(Proc p)
    {
        p.Exited = true;
        _freed.Push(p.Pid);
    }
}
