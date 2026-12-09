using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Engine;

/// The imperative shell: reads through the platform port, asks <see cref="Decisions"/> what to do,
/// acts or sleeps through the clock, until the deadline. All waiting in the driver happens here.
public sealed class Automation : IAutomation
{
    private readonly IPlatform _platform;
    private readonly IProcesses _processes;
    private readonly IClock _clock;
    private readonly EngineOptions _options;
    private readonly AppRegistry _apps = new();
    private Epoch _epoch = Epoch.First;

    public Automation(IPlatform platform, IProcesses processes, IClock clock, EngineOptions? options = null)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _processes = processes ?? throw new ArgumentNullException(nameof(processes));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _options = options ?? EngineOptions.Default;
    }

    public HelloResult Hello() =>
        new(_options.Name, _options.Version, "dotnet", _platform.Conventions.Name, Capabilities.Of(_platform, _processes));

    /// Starts a new read generation for one call and releases the generations nobody holds: older
    /// than this call and than every app's latest snapshot refs.
    private Epoch Begin()
    {
        _epoch = _epoch.Next();
        var keep = _apps.OldestHeld() is { } held && held < _epoch ? held : _epoch;
        Ignore(() => _platform.Release(keep));
        return _epoch;
    }

    public LaunchResult Launch(string path, IReadOnlyList<string> args, int? timeoutMs)
    {
        var deadline = StartDeadline(timeoutMs);
        var epoch = Begin();
        return WaitForWindow(Call(() => _processes.Start(path, args)), path, timeoutMs, deadline, epoch);
    }

    public LaunchResult Activate(string appUserModelId, IReadOnlyList<string> args, int? timeoutMs)
    {
        // Rule 7: refused before any waiting when the platform has no packaged apps.
        var packaged = _processes.Packaged
            ?? throw new DriverException(ErrorKind.Unsupported, $"{_platform.Conventions.Name} cannot start apps by AUMID in this build",
                "use app.launch with the executable's path");
        if (string.IsNullOrWhiteSpace(appUserModelId)) throw new InvalidParamsException("aumid must not be empty");
        var deadline = StartDeadline(timeoutMs);
        var epoch = Begin();
        return WaitForWindow(Call(() => packaged.Activate(appUserModelId, args)), appUserModelId, timeoutMs, deadline, epoch);
    }

    /// Waits for the first window of a process this driver just started. The app is owned from here
    /// on; on any failure it is closed, since the caller never got an appId for it.
    private LaunchResult WaitForWindow(LaunchedProcess process, string what, int? timeoutMs, Deadline deadline, Epoch epoch)
    {
        var pid = process.Pid;
        var app = _apps.Add(pid, process);
        try
        {
            var lastBusy = false;
            while (true)
            {
                if (!_processes.IsRunning(process))
                {
                    // Never look for "the app it handed over to" by name: that may be the user's copy (rule 18).
                    throw new DriverException(ErrorKind.Platform, $"{what} (pid {pid}) exited before it showed a window",
                        "if it hands its launch over to a running or packaged instance, start that one with app.activate (AUMID), "
                        + "or drive the user's copy with app.attach");
                }
                try
                {
                    if (_platform.Roots(pid, epoch, deadline.Budget(_options.MinCallBudget)).Count > 0) return new LaunchResult(app.Id, pid);
                    lastBusy = false;
                }
                catch (PlatformException e) when (e.Failure is PlatformFailure.Busy or PlatformFailure.Gone)
                {
                    lastBusy = true;
                }
                catch (PlatformException e)
                {
                    throw Translate(e, app);
                }
                if (deadline.Passed)
                {
                    throw new DriverException(ErrorKind.Timeout,
                        $"{what} (pid {pid}) showed no window within {timeoutMs ?? (int)_options.DefaultTimeout.TotalMilliseconds} ms",
                        lastBusy ? "the app did not answer accessibility calls in time" : null)
                    {
                        Last = new Observation(0, [], lastBusy ? "app busy" : "no top-level window"),
                    };
                }
                deadline.SleepPoll(_options.PollInterval);
            }
        }
        catch
        {
            _apps.Remove(app.Id);
            Ignore(() => _processes.Kill(process));
            throw;
        }
    }

    public AttachResult Attach(int pid)
    {
        if (pid <= 0 || !_processes.IsRunning(pid))
            throw new DriverException(ErrorKind.AppNotFound, $"no running process with pid {pid}");
        return new AttachResult(_apps.Add(pid, process: null).Id);
    }

    public void Close(string appId, int? timeoutMs)
    {
        var app = _apps.Get(appId);
        if (!app.Owned)
            throw new DriverException(ErrorKind.NotOwned, $"{appId} was attached, not launched by this driver; it is never closed by the driver");
        var deadline = StartDeadline(timeoutMs);
        CloseGracefullyThenKill([app], deadline);
        _apps.Remove(appId);
    }

    public int Shutdown()
    {
        var owned = _apps.Owned();
        if (owned.Count == 0) return 0;
        CloseGracefullyThenKill(owned, Deadline.After(_clock, _options.ShutdownGrace));
        foreach (var a in owned) _apps.Remove(a.Id);
        return owned.Count;
    }

    private void CloseGracefullyThenKill(IReadOnlyList<AppEntry> apps, Deadline deadline)
    {
        // Only processes this driver started, by their handle (rule 18): never a pid or a name.
        var processes = apps.Select(a => a.Process ?? throw new InvalidOperationException($"{a.Id} is not owned")).ToList();
        foreach (var p in processes) Ignore(() => _processes.RequestClose(p));
        while (processes.Any(_processes.IsRunning) && !deadline.Passed) deadline.SleepPoll(_options.PollInterval);

        var survivors = processes.Where(_processes.IsRunning).ToList();
        if (survivors.Count == 0) return;
        foreach (var p in survivors) Ignore(() => _processes.Kill(p));
        var killWait = Deadline.After(_clock, _options.KillWait);
        while (survivors.Any(_processes.IsRunning) && !killWait.Passed) killWait.SleepPoll(_options.PollInterval);
    }

    public SnapshotResult Snapshot(string appId, int? depth = null, Prop props = Prop.All, int? maxNodes = null)
    {
        if (depth < 0) throw new InvalidParamsException("depth must be >= 0");
        if (maxNodes < 1) throw new InvalidParamsException("maxNodes must be >= 1");
        var app = _apps.Get(appId);
        var deadline = StartDeadline(null);
        var spec = new ReadSpec(ReadSpec.FromProps(props), depth is { } d ? Math.Max(0, d - 1) : null, maxNodes is { } m ? m - 1 : null)
        {
            ContentUnread = true,
        };
        var epoch = Begin();
        var raw = ReadRetryingBusy(app, spec, epoch, deadline);
        var built = SnapshotBuilder.Build(raw, props, depth, maxNodes, app.NextRef);
        app.Refs = built.Refs;
        app.RefsEpoch = epoch;
        return new SnapshotResult(built.Tree, built.NodeCount, deadline.Elapsed.TotalMilliseconds) { Truncated = built.Truncated };
    }

    public CountResult Count(string appId, Selector selector)
    {
        RequireSelector(selector);
        var app = _apps.Get(appId);
        var raw = ReadRetryingBusy(app, Decisions.LocatorSpec(selector, Decisions.Needs(selector)), Begin(), StartDeadline(null));
        return new CountResult(Decisions.FindAll(selector, raw).Count);
    }

    public ActionResult Click(string appId, Selector selector, int? timeoutMs) =>
        Act(appId, selector, timeoutMs, SemanticOp.Activate);

    public ActionResult Fill(string appId, Selector selector, string value, int? timeoutMs)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Act(appId, selector, timeoutMs, SemanticOp.SetValue(value));
    }

    public ActionResult ClickRef(string appId, string reference) =>
        ActOnRef(appId, reference, SemanticOp.Activate);

    public ActionResult FillRef(string appId, string reference, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return ActOnRef(appId, reference, SemanticOp.SetValue(value));
    }

    public ExpectResult Expect(string appId, Selector selector, Condition condition, string? expected, int? timeoutMs)
    {
        RequireSelector(selector);
        Decisions.ValidateExpect(condition, expected);
        var app = _apps.Get(appId);
        var deadline = StartDeadline(timeoutMs);
        var spec = Decisions.LocatorSpec(selector, Decisions.ExpectNeeds(selector, condition));
        Observation last;
        while (true)
        {
            try
            {
                var raw = ReadApp(app, spec, Begin(), deadline);
                switch (Decisions.DecideExpect(condition, expected, Decisions.FindAll(selector, raw)))
                {
                    case ExpectDecision.Pass:
                        return new ExpectResult(deadline.Elapsed.TotalMilliseconds);
                    case ExpectDecision.Strict s:
                        throw StrictError(selector, s.Candidates);
                    case ExpectDecision.Wait w:
                        last = w.Seen;
                        break;
                    default:
                        throw new InvalidOperationException("unknown decision");
                }
            }
            catch (PlatformException e) when (e.Failure is PlatformFailure.Busy or PlatformFailure.Gone)
            {
                last = new Observation(0, [], BusyReason(e));
            }
            catch (PlatformException e)
            {
                throw Translate(e, app);
            }
            if (deadline.Passed) throw TimeoutError($"expect {condition.ToString().ToLowerInvariant()} on {selector}", timeoutMs, last);
            deadline.SleepPoll(_options.PollInterval);
        }
    }

    public ScreenshotResult Screenshot(string appId)
    {
        var app = _apps.Get(appId);
        var deadline = StartDeadline(null);
        var capture = _platform.Capture
            ?? throw new DriverException(ErrorKind.Unsupported, $"{_platform.Conventions.Name} cannot capture windows in this build");
        var png = CallFor(app, () => capture.Window(app.Pid, deadline.Budget(_options.MinCallBudget)));
        return new ScreenshotResult(Convert.ToBase64String(png.Bytes), png.Width, png.Height);
    }

    public ForegroundResult Foreground()
    {
        var f = Call(_platform.Foreground);
        return new ForegroundResult(f.Pid, f.Title, f.CursorX, f.CursorY);
    }

    public StatsResult Stats()
    {
        var s = Call(_processes.Self);
        return new StatsResult(s.RssBytes, s.HandleCount);
    }

    // --- the wait loop of actions ---------------------------------------------------------------

    private ActionResult Act(string appId, Selector selector, int? timeoutMs, SemanticOp op)
    {
        RequireSelector(selector);
        var app = _apps.Get(appId);
        var deadline = StartDeadline(timeoutMs);
        var spec = Decisions.LocatorSpec(selector, Decisions.ActionNeeds(selector));
        Observation last;
        while (true)
        {
            try
            {
                // Every iteration reads afresh, in a new generation: no cache survives from one
                // iteration to the next.
                var epoch = Begin();
                var raw = ReadApp(app, spec, epoch, deadline);
                switch (Decisions.DecideAction(Decisions.FindAll(selector, raw)))
                {
                    case ActionDecision.Act a:
                        var delivered = _platform.Invoke(a.Target.Id, op, deadline.Budget(_options.MinCallBudget));
                        return new ActionResult(delivered.Route, CheckEffect(delivered, epoch, deadline));
                    case ActionDecision.Strict s:
                        throw StrictError(selector, s.Candidates);
                    case ActionDecision.Wait w:
                        last = w.Seen;
                        break;
                    default:
                        throw new InvalidOperationException("unknown decision");
                }
            }
            catch (PlatformException e) when (e.Failure is PlatformFailure.Busy or PlatformFailure.Gone)
            {
                // Busy app or an element that went away between read and act: read again.
                last = new Observation(0, [], BusyReason(e));
            }
            catch (PlatformException e)
            {
                throw Translate(e, app);
            }
            if (deadline.Passed) throw TimeoutError($"no single actionable match for {selector}", timeoutMs, last);
            deadline.SleepPoll(_options.PollInterval);
        }
    }

    private ActionResult ActOnRef(string appId, string reference, SemanticOp op)
    {
        var app = _apps.Get(appId);
        var node = app.Resolve(reference);
        var deadline = StartDeadline(null);
        var epoch = Begin();
        try
        {
            var delivered = _platform.Invoke(node, op, deadline.Budget(_options.MinCallBudget));
            return new ActionResult(delivered.Route, CheckEffect(delivered, epoch, deadline));
        }
        catch (PlatformException e) when (e.Failure == PlatformFailure.Gone)
        {
            throw new DriverException(ErrorKind.StaleRef, $"the element behind {reference} is gone", "take a new snapshot");
        }
        catch (PlatformException e)
        {
            throw Translate(e, app);
        }
    }

    /// Re-reads the proofs' targets until every proof holds or the effect window (min(1 s, what is
    /// left of the deadline)) ends. No proof: the effect stays unverified (never trust a return code).
    private Effect CheckEffect(Delivered delivered, Epoch epoch, Deadline deadline)
    {
        if (delivered.Proofs.Count == 0) return Effect.Unverified;
        var window = deadline.Remaining < _options.EffectWindow ? deadline.Remaining : _options.EffectWindow;
        var effectDeadline = Deadline.After(_clock, window);
        while (true)
        {
            try
            {
                if (delivered.Proofs.All(p =>
                        Decisions.ProofHolds(p, _platform.Read(p.Target, Decisions.ProofSpec(p) with { MaxDepth = 0 }, epoch, effectDeadline.Budget(_options.MinCallBudget)).Root)))
                    return Effect.Confirmed;
            }
            catch (PlatformException e) when (e.Failure is PlatformFailure.Busy or PlatformFailure.Gone)
            {
                // Not confirmed yet; the window decides.
            }
            if (effectDeadline.Passed) return Effect.Unverified;
            effectDeadline.SleepPoll(_options.PollInterval);
        }
    }

    // --- helpers ---------------------------------------------------------------------------------

    /// Every top-level window of the app, read one root at a time; `spec.MaxNodes` counts across
    /// windows. A window that closed between Roots and Read is left out.
    private RawTree ReadApp(AppEntry app, ReadSpec spec, Epoch epoch, Deadline deadline)
    {
        if (!IsRunning(app)) throw new PlatformException(PlatformFailure.AppNotFound, $"pid {app.Pid} is not running");
        var windows = new List<RawNode>();
        var left = spec.MaxNodes;
        var truncated = false;
        var roots = _platform.Roots(app.Pid, epoch, deadline.Budget(_options.MinCallBudget));
        for (var i = 0; i < roots.Count; i++)
        {
            var root = roots[i];
            ReadResult read;
            try
            {
                read = _platform.Read(root, spec with { MaxNodes = left }, epoch, deadline.Budget(_options.MinCallBudget));
            }
            catch (PlatformException e) when (e.Failure == PlatformFailure.Gone)
            {
                continue;
            }
            windows.Add(read.Root);
            if (left is { } l) left = l - CountNodes(read.Root);
            if (read.Truncated || left <= 0)
            {
                truncated = read.Truncated || i < roots.Count - 1;
                break;
            }
        }
        return new RawTree(_processes.Name(app.Pid), windows) { Truncated = truncated };
    }

    private static int CountNodes(RawNode n) => 1 + n.Children.Sum(CountNodes);

    private RawTree ReadRetryingBusy(AppEntry app, ReadSpec spec, Epoch epoch, Deadline deadline)
    {
        while (true)
        {
            try
            {
                return ReadApp(app, spec, epoch, deadline);
            }
            catch (PlatformException e) when (e.Failure is PlatformFailure.Busy or PlatformFailure.Gone)
            {
                if (deadline.Passed)
                    throw new DriverException(ErrorKind.Timeout, $"{app.Id} did not answer within the deadline: {e.Message}", e.Hint)
                    {
                        Last = new Observation(0, [], BusyReason(e)),
                    };
            }
            catch (PlatformException e)
            {
                throw Translate(e, app);
            }
            deadline.SleepPoll(_options.PollInterval);
        }
    }

    private Deadline StartDeadline(int? timeoutMs)
    {
        if (timeoutMs < 0) throw new InvalidParamsException("timeoutMs must be >= 0");
        return Deadline.After(_clock, timeoutMs is { } t ? TimeSpan.FromMilliseconds(t) : _options.DefaultTimeout);
    }

    private static void RequireSelector(Selector selector)
    {
        if (selector is null || selector.IsEmpty) throw new InvalidParamsException("selector needs at least one of role, name, testId, text");
    }

    private static DriverException StrictError(Selector selector, IReadOnlyList<Candidate> candidates) =>
        new(ErrorKind.Strict, $"{selector} matches more than one element", "narrow the selector, e.g. with testId")
        {
            Candidates = candidates.Select(c => new Candidate(c.Role, c.Name, c.TestId)).ToList(),
        };

    private DriverException TimeoutError(string what, int? timeoutMs, Observation last) =>
        new(ErrorKind.Timeout, $"{what}: timed out after {timeoutMs ?? (int)_options.DefaultTimeout.TotalMilliseconds} ms; last seen: {last.Reason}")
        {
            Last = last,
        };

    private static string BusyReason(PlatformException e) =>
        e.Failure == PlatformFailure.Busy ? "app busy: " + e.Message : "element went away: " + e.Message;

    private DriverException Translate(PlatformException e, AppEntry? app)
    {
        var kind = e.Failure switch
        {
            PlatformFailure.NoSemanticRoute => ErrorKind.NoSemanticRoute,
            PlatformFailure.NotActionable or PlatformFailure.OffScreen => ErrorKind.NotActionable,
            PlatformFailure.NoSuchOption => ErrorKind.NotFound,
            PlatformFailure.AppNotFound => ErrorKind.AppNotFound,
            PlatformFailure.Unsupported => ErrorKind.Unsupported,
            PlatformFailure.Gone => ErrorKind.StaleRef,
            PlatformFailure.Busy => ErrorKind.Timeout,
            _ => ErrorKind.Platform,
        };
        var message = e.Message;
        if (e.Failure == PlatformFailure.AlreadyRunning)
            return new DriverException(ErrorKind.NotOwned, e.Message,
                e.Hint ?? "the driver never takes an app the user opened: close it first, or drive it with app.attach");
        if (kind == ErrorKind.Platform && app is not null && !IsRunning(app))
        {
            kind = ErrorKind.AppNotFound;
            message = $"{app.Id} (pid {app.Pid}) is no longer running: {e.Message}";
        }
        return new DriverException(kind, message, e.Hint);
    }

    /// A launched app by its handle (a reused pid is not it); an attached one by its pid.
    private bool IsRunning(AppEntry app) => app.Process is { } p ? _processes.IsRunning(p) : _processes.IsRunning(app.Pid);

    private T Call<T>(Func<T> f)
    {
        try { return f(); }
        catch (PlatformException e) { throw Translate(e, null); }
    }

    private T CallFor<T>(AppEntry app, Func<T> f)
    {
        try { return f(); }
        catch (PlatformException e) { throw Translate(e, app); }
    }

    private static void Ignore(Action a)
    {
        try { a(); }
        catch (PlatformException) { /* best effort: the process may already be gone */ }
    }
}
