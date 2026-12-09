using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Engine;

/// The imperative shell: reads through the platform port, asks <see cref="Decisions"/> what to do,
/// acts or sleeps through the clock, until the deadline. All waiting in the driver happens here.
public sealed class Automation : IAutomation
{
    private readonly IPlatform _platform;
    private readonly IClock _clock;
    private readonly EngineOptions _options;
    private readonly AppRegistry _apps = new();

    public Automation(IPlatform platform, IClock clock, EngineOptions? options = null)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _options = options ?? EngineOptions.Default;
    }

    public HelloResult Hello() { System.Threading.Thread.Sleep(1); return HelloCore(); }

    private HelloResult HelloCore() =>
        new(_options.Name, _options.Version, "dotnet", _platform.Name, _platform.Capabilities);

    public LaunchResult Launch(string path, IReadOnlyList<string> args, int? timeoutMs)
    {
        var deadline = StartDeadline(timeoutMs);
        var pid = Call(() => _platform.Start(path, args));
        var app = _apps.Add(pid, owned: true);
        try
        {
            var lastBusy = false;
            while (true)
            {
                if (!_platform.IsRunning(pid))
                    throw new DriverException(ErrorKind.Platform, $"{path} exited before it showed a window");
                try
                {
                    if (_platform.HasWindow(pid, deadline.Budget(_options.MinCallBudget))) return new LaunchResult(app.Id, pid);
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
                        $"{path} (pid {pid}) showed no window within {timeoutMs ?? (int)_options.DefaultTimeout.TotalMilliseconds} ms",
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
            // The caller never got an appId for it: do not leave it running.
            _apps.Remove(app.Id);
            Ignore(() => _platform.Kill(pid));
            throw;
        }
    }

    public AttachResult Attach(int pid)
    {
        if (pid <= 0 || !_platform.IsRunning(pid))
            throw new DriverException(ErrorKind.AppNotFound, $"no running process with pid {pid}");
        return new AttachResult(_apps.Add(pid, owned: false).Id);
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

    public void Shutdown()
    {
        var owned = _apps.Owned();
        if (owned.Count == 0) return;
        CloseGracefullyThenKill(owned, Deadline.After(_clock, _options.ShutdownGrace));
        foreach (var a in owned) _apps.Remove(a.Id);
    }

    private void CloseGracefullyThenKill(IReadOnlyList<AppEntry> apps, Deadline deadline)
    {
        foreach (var a in apps) Ignore(() => _platform.RequestClose(a.Pid));
        while (apps.Any(a => _platform.IsRunning(a.Pid)) && !deadline.Passed) deadline.SleepPoll(_options.PollInterval);

        var survivors = apps.Where(a => _platform.IsRunning(a.Pid)).ToList();
        if (survivors.Count == 0) return;
        foreach (var a in survivors) Ignore(() => _platform.Kill(a.Pid));
        var killWait = Deadline.After(_clock, _options.KillWait);
        while (survivors.Any(a => _platform.IsRunning(a.Pid)) && !killWait.Passed) killWait.SleepPoll(_options.PollInterval);
    }

    public SnapshotResult Snapshot(string appId, int? depth = null, Prop props = Prop.All, int? maxNodes = null)
    {
        if (depth < 0) throw new InvalidParamsException("depth must be >= 0");
        if (maxNodes < 1) throw new InvalidParamsException("maxNodes must be >= 1");
        var app = _apps.Get(appId);
        var deadline = StartDeadline(null);
        var spec = new ReadSpec(ReadSpec.FromProps(props), depth is { } d ? Math.Max(0, d - 1) : null, maxNodes is { } m ? m - 1 : null);
        var raw = ReadRetryingBusy(app, spec, deadline);
        var built = SnapshotBuilder.Build(raw, props, depth, maxNodes, app.NextRef);
        app.Refs = built.Refs;
        return new SnapshotResult(built.Tree, built.NodeCount, deadline.Elapsed.TotalMilliseconds) { Truncated = built.Truncated };
    }

    public CountResult Count(string appId, Selector selector)
    {
        RequireSelector(selector);
        var app = _apps.Get(appId);
        var raw = ReadRetryingBusy(app, new ReadSpec(Decisions.Needs(selector)), StartDeadline(null));
        return new CountResult(Decisions.FindAll(selector, raw).Count);
    }

    public ActionResult Click(string appId, Selector selector, int? timeoutMs) =>
        Act(appId, selector, timeoutMs, (node, budget) => _platform.Click(node, budget));

    public ActionResult Fill(string appId, Selector selector, string value, int? timeoutMs)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Act(appId, selector, timeoutMs, (node, budget) => _platform.Fill(node, value, budget));
    }

    public ActionResult ClickRef(string appId, string reference) =>
        ActOnRef(appId, reference, (node, budget) => _platform.Click(node, budget));

    public ActionResult FillRef(string appId, string reference, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return ActOnRef(appId, reference, (node, budget) => _platform.Fill(node, value, budget));
    }

    public ExpectResult Expect(string appId, Selector selector, Condition condition, string? expected, int? timeoutMs)
    {
        RequireSelector(selector);
        Decisions.ValidateExpect(condition, expected);
        var app = _apps.Get(appId);
        var deadline = StartDeadline(timeoutMs);
        var spec = new ReadSpec(Decisions.ExpectNeeds(selector, condition));
        Observation last;
        while (true)
        {
            try
            {
                var raw = _platform.ReadTree(app.Pid, spec, deadline.Budget(_options.MinCallBudget));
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
        var png = CallFor(app, () => _platform.Screenshot(app.Pid, deadline.Budget(_options.MinCallBudget)));
        return new ScreenshotResult(Convert.ToBase64String(png.Bytes), png.Width, png.Height);
    }

    public ForegroundResult Foreground()
    {
        var f = Call(_platform.Foreground);
        return new ForegroundResult(f.Pid, f.Title, f.CursorX, f.CursorY);
    }

    public StatsResult Stats()
    {
        var s = Call(_platform.Stats);
        return new StatsResult(s.RssBytes, s.HandleCount);
    }

    // --- the wait loop of actions ---------------------------------------------------------------

    private ActionResult Act(string appId, Selector selector, int? timeoutMs, Func<NodeId, TimeSpan, Delivered> deliver)
    {
        RequireSelector(selector);
        var app = _apps.Get(appId);
        var deadline = StartDeadline(timeoutMs);
        var spec = new ReadSpec(Decisions.ActionNeeds(selector));
        Observation last;
        while (true)
        {
            try
            {
                // Every iteration reads afresh: no cache survives from one iteration to the next.
                var raw = _platform.ReadTree(app.Pid, spec, deadline.Budget(_options.MinCallBudget));
                switch (Decisions.DecideAction(Decisions.FindAll(selector, raw)))
                {
                    case ActionDecision.Act a:
                        var delivered = deliver(a.Target.Id, deadline.Budget(_options.MinCallBudget));
                        return new ActionResult(delivered.Route, CheckEffect(delivered, deadline));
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

    private ActionResult ActOnRef(string appId, string reference, Func<NodeId, TimeSpan, Delivered> deliver)
    {
        var app = _apps.Get(appId);
        var node = app.Resolve(reference);
        var deadline = StartDeadline(null);
        try
        {
            var delivered = deliver(node, deadline.Budget(_options.MinCallBudget));
            return new ActionResult(delivered.Route, CheckEffect(delivered, deadline));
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

    /// Re-reads the proof's target until the proof holds or the effect window (min(1 s, what is left
    /// of the deadline)) ends.
    private Effect CheckEffect(Delivered delivered, Deadline deadline)
    {
        if (delivered.Proof is not { } proof) return Effect.Unverified;
        var window = deadline.Remaining < _options.EffectWindow ? deadline.Remaining : _options.EffectWindow;
        var effectDeadline = Deadline.After(_clock, window);
        var spec = Decisions.ProofSpec(proof);
        while (true)
        {
            try
            {
                if (Decisions.ProofHolds(proof, _platform.ReadNode(proof.Target, spec, effectDeadline.Budget(_options.MinCallBudget))))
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

    private RawTree ReadRetryingBusy(AppEntry app, ReadSpec spec, Deadline deadline)
    {
        while (true)
        {
            try
            {
                return _platform.ReadTree(app.Pid, spec, deadline.Budget(_options.MinCallBudget));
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
            PlatformFailure.NoRoute => ErrorKind.NoSemanticRoute,
            PlatformFailure.NotActionable => ErrorKind.NotActionable,
            PlatformFailure.AppNotFound => ErrorKind.AppNotFound,
            PlatformFailure.Unsupported => ErrorKind.Unsupported,
            PlatformFailure.Gone => ErrorKind.StaleRef,
            PlatformFailure.Busy => ErrorKind.Timeout,
            _ => ErrorKind.Platform,
        };
        var message = e.Message;
        if (kind == ErrorKind.Platform && app is not null && !_platform.IsRunning(app.Pid))
        {
            kind = ErrorKind.AppNotFound;
            message = $"{app.Id} (pid {app.Pid}) is no longer running: {e.Message}";
        }
        return new DriverException(kind, message, e.Hint);
    }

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
