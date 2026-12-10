using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Engine;

/// The imperative shell: reads through the platform port, asks <see cref="Decisions"/> what to do,
/// acts or sleeps through the clock, until the deadline. All waiting in the driver happens here.
public sealed class Automation : IAutomation
{
    /// What every session of one engine shares: the platform, the apps and the read generation.
    private sealed class Shared(IPlatform platform, IProcesses processes, IClock clock, EngineOptions options)
    {
        public IPlatform Platform { get; } = platform;
        public IProcesses Processes { get; } = processes;
        public IClock Clock { get; } = clock;
        public EngineOptions Options { get; } = options;
        public AppRegistry Apps { get; } = new();
        public Epoch Epoch { get; set; } = Epoch.First;
        // Sessions open and close from any thread, also while a call runs (a client connects while another
        // client's call holds the engine), so the list has its own lock rather than the call gate.
        private readonly List<Session> _sessions = [];
        private readonly Lock _sessionsLock = new();
        private int _opened;

        public Session Open()
        {
            lock (_sessionsLock)
            {
                var session = new Session("s" + (++_opened).ToString(System.Globalization.CultureInfo.InvariantCulture));
                _sessions.Add(session);
                return session;
            }
        }

        public void Close(Session session)
        {
            lock (_sessionsLock) _sessions.Remove(session);
        }

        public bool IsOpen(Session session)
        {
            lock (_sessionsLock) return _sessions.Contains(session);
        }

        /// A copy, for the call in flight: refs of a session change only inside calls, which take turns.
        public Session[] OpenSessions()
        {
            lock (_sessionsLock) return [.. _sessions];
        }
    }

    private readonly Shared _s;
    private readonly Session _session;
    private readonly CancellationToken _cancel;

    private IPlatform _platform => _s.Platform;
    private IProcesses _processes => _s.Processes;
    private IClock _clock => _s.Clock;
    private EngineOptions _options => _s.Options;
    private AppRegistry _apps => _s.Apps;

    /// An engine with one default session (the one this instance calls in) and no cancellation.
    public Automation(IPlatform platform, IProcesses processes, IClock clock, EngineOptions? options = null)
    {
        _s = new Shared(platform ?? throw new ArgumentNullException(nameof(platform)),
            processes ?? throw new ArgumentNullException(nameof(processes)),
            clock ?? throw new ArgumentNullException(nameof(clock)),
            options ?? EngineOptions.Default);
        _session = _s.Open();
    }

    private Automation(Shared shared, Session session, CancellationToken cancel)
    {
        _s = shared;
        _session = session;
        _cancel = cancel;
    }

    public Session OpenSession() => _s.Open();

    public void CloseSession(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _s.Close(session);
    }

    public IAutomation Within(Session session, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!_s.IsOpen(session)) throw new InvalidOperationException($"session {session} is closed or belongs to another engine");
        return new Automation(_s, session, cancel);
    }

    public HelloResult Hello()
    {
        var missing = _platform.MissingPermissions();
        return new(_options.Name, _options.Version, "dotnet", _platform.Conventions.Name, Capabilities.Of(_platform, _processes))
        {
            MissingPermissions = missing.Count == 0 ? null : missing,
        };
    }

    /// Starts a new read generation for one call and releases the generations nobody holds: older
    /// than this call and than every session's latest snapshot refs.
    private Epoch Begin()
    {
        _s.Epoch = _s.Epoch.Next();
        var epoch = _s.Epoch;
        var held = _s.OpenSessions().Select(x => x.OldestHeld()).Where(e => e is not null).Min();
        var keep = held is { } h && h < epoch ? h : epoch;
        Ignore(() => _platform.Release(keep));
        return epoch;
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
        Forget(appId);
    }

    public int Shutdown()
    {
        var owned = _apps.Owned();
        if (owned.Count == 0) return 0;
        // Not cancellable: the driver is ending, and its apps must not outlive it.
        CloseGracefullyThenKill(owned, Deadline.After(_clock, _options.ShutdownGrace, CancellationToken.None));
        foreach (var a in owned) Forget(a.Id);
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
        var killWait = Deadline.After(_clock, _options.KillWait, CancellationToken.None);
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
        var refs = _session.RefsOf(app.Id);
        var built = SnapshotBuilder.Build(raw, props, depth, maxNodes, refs.NextRef);
        refs.Replace(built.Refs, epoch);
        return new SnapshotResult(built.Tree, built.NodeCount, deadline.Elapsed.TotalMilliseconds) { Truncated = built.Truncated };
    }

    public CountResult Count(string appId, Selector selector)
    {
        RequireSelector(selector);
        var app = _apps.Get(appId);
        var deadline = StartDeadline(null);
        var items = _platform.Items;
        var lookUp = items is not null && (Decisions.CountsItems(selector) || Decisions.LooksUpItems(selector, items));
        var fields = Decisions.Needs(selector) | (lookUp ? ReadField.ItemContainer : ReadField.None);
        var raw = ReadRetryingBusy(app, Decisions.LocatorSpec(selector, fields), Begin(), deadline);
        ThrowIfStrictParent(selector, raw);
        var count = Decisions.FindAll(selector, raw).Count;
        if (!lookUp || items is null) return new CountResult(count);

        var containers = Decisions.Containers(raw);
        if (Decisions.CountsItems(selector))
        {
            // Every row of a virtualized grid, not only the realized ones (fact win.wpf.virtualized-rows).
            var counts = new Dictionary<RawNode, int>(ReferenceEqualityComparer.Instance);
            foreach (var c in containers)
                if (CallFor(app, () => items.Count(c.Id, deadline.Budget(_options.MinCallBudget))) is { } n)
                    counts[c] = n;
            return new CountResult(Decisions.CountWithItems(selector, raw, counts));
        }
        if (count > 0) return new CountResult(count);
        // A named item that is not realized: ItemContainer finds the first one per container, without
        // scrolling, so a count of a virtualized item is at most one per container.
        return new CountResult(containers.Count(c => CallFor(app, () => items.Find(c.Id, selector, deadline.Budget(_options.MinCallBudget))) is not null));
    }

    public ActionResult Click(string appId, Selector selector, int? timeoutMs, ClickVia via = ClickVia.Auto)
    {
        var pointer = via == ClickVia.Semantic ? null : _platform.Pointer;
        // Rule 7: an undeclared capability is refused at once, before any waiting.
        if (via == ClickVia.Pointer && pointer is null)
            throw new DriverException(ErrorKind.Unsupported, $"{_platform.Conventions.Name} has no pointer input in this build", "click with via auto or semantic");
        return Act(appId, selector, timeoutMs, SemanticOp.Activate, via, pointer);
    }

    public ActionResult Fill(string appId, Selector selector, string value, int? timeoutMs)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Act(appId, selector, timeoutMs, SemanticOp.SetValue(value), ClickVia.Semantic, null);
    }

    public ActionResult ClickRef(string appId, string reference, ClickVia via = ClickVia.Auto)
    {
        var pointer = via == ClickVia.Semantic ? null : _platform.Pointer;
        if (via == ClickVia.Pointer && pointer is null)
            throw new DriverException(ErrorKind.Unsupported, $"{_platform.Conventions.Name} has no pointer input in this build", "click with via auto or semantic");
        return ActOnRef(appId, reference, SemanticOp.Activate, via, pointer);
    }

    public ActionResult FillRef(string appId, string reference, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return ActOnRef(appId, reference, SemanticOp.SetValue(value), ClickVia.Semantic, null);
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
                ThrowIfStrictParent(selector, raw);
                var matches = Decisions.FindAll(selector, raw);
                switch (Decisions.DecideExpect(condition, expected, matches))
                {
                    case ExpectDecision.Pass:
                        return new ExpectResult(deadline.Elapsed.TotalMilliseconds);
                    case ExpectDecision.Strict s:
                        throw StrictError(selector, s.Candidates);
                    case ExpectDecision.Wait w when condition == Condition.Text && Decisions.Visible(matches) is [var only]:
                        // Name and value are not the text: read what they do not hold (Probe).
                        var probed = new List<Observed>();
                        foreach (var q in Decisions.TextProbes)
                        {
                            probed.Add(_platform.Probe(only.Id, q, deadline.Budget(_options.MinCallBudget)));
                            if (Decisions.ProbedTextMatches(expected, probed)) return new ExpectResult(deadline.Elapsed.TotalMilliseconds);
                        }
                        var shown = probed.SelectMany(o => o.Values).ToList();
                        last = shown.Count == 0 ? w.Seen : w.Seen with { Reason = $"{w.Seen.Reason}; probed: \"{string.Join("\", \"", shown)}\"" };
                        break;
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

    private ActionResult Act(string appId, Selector selector, int? timeoutMs, SemanticOp op, ClickVia via, IPointerInput? pointer)
    {
        RequireSelector(selector);
        var app = _apps.Get(appId);
        var deadline = StartDeadline(timeoutMs);
        return ActLoop(app, $"{selector}", timeoutMs, deadline, Locate(app, selector, deadline, pointer is null ? ReadField.None : Decisions.PointerNeeds),
            candidates => StrictError(selector, candidates), DeliverAttempt(op, via, pointer, deadline));
    }

    /// The matches of `selector`, read afresh in each epoch; null after a virtualized item was realized,
    /// which means "read again at once".
    private Func<Epoch, IReadOnlyList<RawNode>?> Locate(AppEntry app, Selector selector, Deadline deadline, ReadField extra)
    {
        var items = _platform.Items is { } lookup && Decisions.LooksUpItems(selector, lookup) ? lookup : null;
        var spec = Decisions.LocatorSpec(selector, Decisions.ActionNeeds(selector) | extra
            | (items is null ? ReadField.None : ReadField.ItemContainer));
        var realized = false;
        return epoch =>
        {
            var raw = ReadApp(app, spec, epoch, deadline);
            ThrowIfStrictParent(selector, raw);
            var matches = Decisions.FindAll(selector, raw);
            if (items is not null && !realized && Decisions.ShouldLookUp(matches)
                && RealizeItem(items, Decisions.Containers(raw), selector, deadline))
            {
                // The item is in the tree and in view now: read again at once.
                realized = true;
                return null;
            }
            return matches;
        };
    }

    /// One attempt on the single actionable match: a result, or null with why it may not act now
    /// (rule 16: a covered pointer target), and the loop reads again until the deadline.
    private delegate T? Attempt<T>(RawNode target, IReadOnlyList<RawNode> matches, Epoch epoch, out Observation seen) where T : class;

    private Attempt<ActionResult> DeliverAttempt(SemanticOp op, ClickVia via, IPointerInput? pointer, Deadline deadline) =>
        (RawNode target, IReadOnlyList<RawNode> matches, Epoch epoch, out Observation seen) =>
            Deliver(target, matches, op, via, pointer, epoch, deadline, out seen);

    /// A ref takes the same path as a selector: it waits for the element to be actionable, and
    /// falls back to and repeats by the pointer alike. Only the read differs: the ref's element alone.
    private ActionResult ActOnRef(string appId, string reference, SemanticOp op, ClickVia via, IPointerInput? pointer)
    {
        var app = _apps.Get(appId);
        var node = _session.RefsOf(app.Id).Resolve(app.Id, reference);
        var deadline = StartDeadline(null);
        var spec = new ReadSpec(ReadField.Enabled | ReadField.Offscreen | ReadField.Name | ReadField.TestId
            | (pointer is null ? ReadField.None : Decisions.PointerNeeds), MaxDepth: 0);
        return ActLoop(app, $"ref {reference}", null, deadline, epoch =>
        {
            if (!_processes.IsRunning(app.Pid)) throw new PlatformException(PlatformFailure.AppNotFound, $"pid {app.Pid} is not running");
            try
            {
                return [_platform.Read(node, spec, epoch, deadline.Budget(_options.MinCallBudget)).Root];
            }
            catch (PlatformException e) when (e.Failure == PlatformFailure.Gone)
            {
                throw new DriverException(ErrorKind.StaleRef, $"the element behind {reference} is gone", "take a new snapshot");
            }
        }, _ => new InvalidOperationException("a ref is one element"), DeliverAttempt(op, via, pointer, deadline));
    }

    /// The wait loop of actions. `locate` reads afresh and gives the matches, or null to read again
    /// at once. One actionable match is acted on by `act` (see <see cref="Deliver"/>); otherwise the loop waits.
    private T ActLoop<T>(AppEntry app, string what, int? timeoutMs, Deadline deadline,
        Func<Epoch, IReadOnlyList<RawNode>?> locate, Func<IReadOnlyList<Candidate>, Exception> strict, Attempt<T> act) where T : class
    {
        string? refused = null; // why the pointer may not click now (rule 16), when that was the last word
        Observation last;
        while (true)
        {
            try
            {
                // Every iteration reads afresh, in a new generation: no cache survives from one
                // iteration to the next.
                var epoch = Begin();
                if (locate(epoch) is not { } matches) continue;
                switch (Decisions.DecideAction(matches))
                {
                    case ActionDecision.Act a:
                        refused = null;
                        if (act(a.Target, matches, epoch, out last) is { } done) return done;
                        refused = last.Reason;
                        break;
                    case ActionDecision.Strict s:
                        throw strict(s.Candidates);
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
            if (deadline.Passed)
            {
                if (refused is not null)
                    throw new DriverException(ErrorKind.NotActionable, $"pointer click on {what} refused: {refused}",
                        "a pointer click lands on whatever is on top: close or move what covers the element, or click with via semantic")
                    {
                        Last = last,
                    };
                throw TimeoutError($"no single actionable match for {what}", timeoutMs, last);
            }
            deadline.SleepPoll(_options.PollInterval);
        }
    }

    // --- focus and keys (rules 16 and 17) --------------------------------------------------------

    public ActionResult Focus(string appId, Selector selector, int? timeoutMs)
    {
        RequireSelector(selector);
        var app = _apps.Get(appId);
        var deadline = StartDeadline(timeoutMs);
        ActLoop(app, $"{selector}", timeoutMs, deadline, Locate(app, selector, deadline, ReadField.Focused), candidates => StrictError(selector, candidates), FocusAttempt(app, deadline));
        return new ActionResult(Route.Focus, Effect.Confirmed);
    }

    public ActionResult Press(string appId, Selector? selector, string key, int? timeoutMs)
    {
        var keyboard = RequireKeyboard();
        var chord = Decisions.Resolve(Chord.Parse(key), _platform.Conventions.PrimaryModifier);
        return SendKeys(appId, selector, timeoutMs, b => window => keyboard.Press(window, chord, b));
    }

    public ActionResult Type(string appId, Selector? selector, string text, int? timeoutMs)
    {
        var keyboard = RequireKeyboard();
        if (string.IsNullOrEmpty(text)) throw new InvalidParamsException("text is empty");
        return SendKeys(appId, selector, timeoutMs, b => window => keyboard.Type(window, text, b));
    }

    /// Rule 7: no keyboard, no waiting.
    private IKeyboard RequireKeyboard() =>
        _platform.Keyboard ?? throw new DriverException(ErrorKind.Unsupported, $"{_platform.Conventions.Name} cannot send keys in this build");

    /// Keys go only to a window of the app that has the keyboard focus, confirmed by the platform
    /// (rule 16). With a selector the engine gives the match the focus first; without one an app that
    /// does not have the focus is refused at once, because nothing the engine waits for would give it.
    private ActionResult SendKeys(string appId, Selector? selector, int? timeoutMs, Func<Budget, Action<NodeId>> send)
    {
        if (selector is not null) RequireSelector(selector);
        var app = _apps.Get(appId);
        var deadline = StartDeadline(timeoutMs);
        NodeId window;
        if (selector is null)
        {
            var focused = CallFor(app, _platform.FocusedWindow);
            window = focused is not null && focused.Pid == app.Pid
                ? focused.Window
                : throw NotFocusedError(app, focused, "give an element the focus first: locator.focus, or locator.press / locator.type with a selector");
        }
        else
        {
            window = ActLoop(app, $"{selector}", timeoutMs, deadline, Locate(app, selector, deadline, ReadField.Focused), candidates => StrictError(selector, candidates), FocusAttempt(app, deadline));
        }
        CallFor(app, () =>
        {
            send(deadline.Budget(_options.MinCallBudget))(window);
            return 0;
        });
        return new ActionResult(Route.Keys, Effect.Unverified);
    }

    private Attempt<NodeId> FocusAttempt(AppEntry app, Deadline deadline) =>
        (RawNode target, IReadOnlyList<RawNode> matches, Epoch epoch, out Observation seen) =>
        {
            seen = Decisions.Observe(matches, "focused");
            return FocusOn(app, target, epoch, deadline);
        };

    /// Gives `target` the focus unless it has it, then re-reads until the target reports the focus and
    /// a window of the app is the focused one, within the effect window. Not confirmed: refused.
    private NodeId FocusOn(AppEntry app, RawNode target, Epoch epoch, Deadline deadline)
    {
        if (target.Focused == true && FocusedWindowOf(app) is { } already) return already;
        var delivered = _platform.Invoke(target.Id, SemanticOp.Focus, deadline.Budget(_options.MinCallBudget));
        var window = deadline.Remaining < _options.EffectWindow ? deadline.Remaining : _options.EffectWindow;
        var effectDeadline = Deadline.After(_clock, window, _cancel);
        FocusedWindow? seen = null;
        while (true)
        {
            try
            {
                seen = _platform.FocusedWindow();
                if (seen is not null && seen.Pid == app.Pid
                    && delivered.Proofs.All(p =>
                        Decisions.ProofHolds(p, _platform.Read(p.Target, Decisions.ProofSpec(p) with { MaxDepth = 0 }, epoch, effectDeadline.Budget(_options.MinCallBudget)).Root)))
                    return seen.Window;
            }
            catch (PlatformException e) when (e.Failure is PlatformFailure.Busy or PlatformFailure.Gone)
            {
                // Not confirmed yet; the window decides.
            }
            if (effectDeadline.Passed)
                throw NotFocusedError(app, seen,
                    "the app did not take the focus: another window keeps the foreground (on Windows, the foreground lock keeps it when the user's last input went to another app)");
            effectDeadline.SleepPoll(_options.PollInterval);
        }
    }

    private NodeId? FocusedWindowOf(AppEntry app) => _platform.FocusedWindow() is { } f && f.Pid == app.Pid ? f.Window : null;

    private static DriverException NotFocusedError(AppEntry app, FocusedWindow? focused, string hint) =>
        new(ErrorKind.NotFocused,
            $"{app.Id} (pid {app.Pid}) does not have the keyboard focus; " +
            (focused is null ? "no window has it" : $"pid {focused.Pid} has it") + "; no keys were sent",
            hint);

    /// Acts on the one actionable match: the semantic route first (unless via pointer), its effect
    /// checked by the proof. The pointer clicks when there is no semantic route, and repeats an
    /// idempotent route whose proof did not hold in the effect window (rule 14, "success without
    /// effect"); that click's effect is checked by the same proof. Null, with the reason in `seen`,
    /// when the pointer may not click now.
    private ActionResult? Deliver(RawNode target, IReadOnlyList<RawNode> matches, SemanticOp op, ClickVia via, IPointerInput? pointer,
        Epoch epoch, Deadline deadline, out Observation seen)
    {
        if (via != ClickVia.Pointer || pointer is null)
        {
            Delivered? delivered = null;
            try
            {
                delivered = _platform.Invoke(target.Id, op, deadline.Budget(_options.MinCallBudget));
            }
            catch (PlatformException e) when (e.Failure == PlatformFailure.NoSemanticRoute && pointer is not null)
            {
                // No semantic route: the engine, not the adapter, falls back to the pointer.
            }
            if (delivered is not null)
            {
                var effect = CheckEffect(delivered, epoch, deadline);
                seen = Decisions.Observe(matches, "acted");
                if (effect == Effect.Confirmed || pointer is null || !Decisions.RepeatsByPointer(delivered))
                    return new ActionResult(delivered.Route, effect);
                // The route said yes and nothing changed: once more, by the pointer. A click it may
                // not make (covered, no bounds) leaves the semantic answer as it was.
                if (PointerClick(pointer, target, matches, deadline, out _) is null) return new ActionResult(delivered.Route, effect);
                return new ActionResult(Route.Pointer, CheckEffect(delivered, epoch, deadline));
            }
        }
        // The pointer route: the hit test before the click (rule 16), the effect after it, proven by the
        // state the target had before (Decisions.PointerProof) like a semantic route's proof.
        var clicked = PointerClick(pointer!, target, matches, deadline, out seen);
        if (clicked is null || Decisions.PointerProof(target) is not { } proof) return clicked;
        // The proof names the target of this call's read: a new generation here would release it (on
        // macOS its AX element is CFReleased, and every re-read would be Gone until the window ends).
        return new ActionResult(Route.Pointer, CheckEffect(Delivered.Proven(Route.Pointer, proof), epoch, deadline));
    }

    /// Clicks the centre of the target's bounds when a hit test says the click lands on it; raises the
    /// target's windows once when something else is on top. Null, with the reason in `seen`, when it
    /// may not click now: no visible bounds, or something covers the point (rule 16).
    private ActionResult? PointerClick(IPointerInput pointer, RawNode target, IReadOnlyList<RawNode> matches, Deadline deadline, out Observation seen)
    {
        if (Decisions.ClickPoint(target.Bounds) is not var (x, y))
        {
            seen = Decisions.Observe(matches, "the only match has no visible bounds to click");
            return null;
        }
        var hit = pointer.HitTest(target.Id, x, y, deadline.Budget(_options.MinCallBudget));
        if (!hit.OnTarget)
        {
            pointer.Raise(target.Id, deadline.Budget(_options.MinCallBudget));
            hit = pointer.HitTest(target.Id, x, y, deadline.Budget(_options.MinCallBudget));
        }
        if (!hit.OnTarget)
        {
            seen = Decisions.Observe(matches, hit.Kind == HitKind.Nothing
                ? $"nothing answers a click at ({x}, {y})"
                : $"({x}, {y}) is covered by {hit.What ?? "another element"}");
            return null;
        }
        pointer.Click(x, y, deadline.Budget(_options.MinCallBudget));
        seen = Decisions.Observe(matches, "clicked");
        return new ActionResult(Route.Pointer, Effect.Unverified);
    }

    /// Finds the selector's item in the first container that has it and realizes it (into the tree and
    /// into view). False: no container has it.
    private bool RealizeItem(IItemLookup items, IReadOnlyList<RawNode> containers, Selector selector, Deadline deadline)
    {
        foreach (var c in containers)
        {
            NodeId? item;
            try
            {
                item = items.Reveal(c.Id, selector, deadline.Budget(_options.MinCallBudget));
            }
            catch (PlatformException e) when (e.Failure is PlatformFailure.Other or PlatformFailure.NoSemanticRoute or PlatformFailure.Unsupported)
            {
                // The lookup only helps: a container that cannot look items up is skipped, and the
                // action goes on with what the read found.
                continue;
            }
            if (item is null) continue;
            return true;
        }
        return false;
    }

    /// Re-reads the proofs' targets until every proof holds or the effect window (min(1 s, what is
    /// left of the deadline)) ends. No proof: the effect stays unverified (never trust a return code).
    private Effect CheckEffect(Delivered delivered, Epoch epoch, Deadline deadline)
    {
        if (delivered.Proofs.Count == 0) return Effect.Unverified;
        var window = deadline.Remaining < _options.EffectWindow ? deadline.Remaining : _options.EffectWindow;
        var effectDeadline = Deadline.After(_clock, window, _cancel);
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

    // --- candidates (MCP) -------------------------------------------------------------------------

    public IReadOnlyList<CandidateSelector> UniqueSelectors(string appId, Selector selector)
    {
        RequireSelector(selector);
        var app = _apps.Get(appId);
        var deadline = StartDeadline(null);
        // The whole tree, not the OS-filtered read of a locator: a selector is unique only among all nodes.
        var spec = new ReadSpec(Decisions.Needs(selector) | ReadField.Name | ReadField.TestId | ReadField.Offscreen, null, null);
        var raw = ReadRetryingBusy(app, spec, Begin(), deadline);
        var matches = Decisions.Visible(Decisions.FindAll(selector, raw)).Take(Decisions.MaxCandidates);
        return matches.Select(m => new CandidateSelector(Decisions.ToCandidate(m), raw.Truncated ? null : Decisions.UniqueSelector(m, raw))).ToList();
    }

    // --- helpers ---------------------------------------------------------------------------------

    /// An app is gone (closed by the driver): every session forgets its refs.
    private void Forget(string appId)
    {
        _apps.Remove(appId);
        foreach (var session in _s.OpenSessions()) session.Forget(appId);
    }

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
        var deadline = Deadline.After(_clock, timeoutMs is { } t ? TimeSpan.FromMilliseconds(t) : _options.DefaultTimeout, _cancel);
        deadline.ThrowIfCancelled();
        return deadline;
    }

    private static void RequireSelector(Selector selector)
    {
        if (selector is null || selector.IsEmpty) throw new InvalidParamsException("selector needs at least one of role, name, testId, text");
    }

    /// `within` with two or more parents on screen: strict at once, naming the parent (rule 15).
    private static void ThrowIfStrictParent(Selector selector, RawTree raw)
    {
        if (Decisions.ScopeOf(selector, raw) is Decisions.Scope.Strict s) throw StrictError(s.Parent, s.Candidates);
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
            PlatformFailure.NotFocused => ErrorKind.NotFocused,
            PlatformFailure.PermissionDenied => ErrorKind.PermissionDenied,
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
