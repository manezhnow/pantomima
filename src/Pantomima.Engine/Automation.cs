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
        new(_options.Name, _options.Version, "dotnet", _platform.Conventions.Name, Capabilities.Of(_platform));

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
        var pid = Call(() => _processes.Start(path, args));
        var app = _apps.Add(pid, owned: true);
        try
        {
            var lastBusy = false;
            while (true)
            {
                if (!_processes.IsRunning(pid))
                    throw new DriverException(ErrorKind.Platform, $"{path} exited before it showed a window");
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
            Ignore(() => _processes.Kill(pid));
            throw;
        }
    }

    public AttachResult Attach(int pid)
    {
        if (pid <= 0 || !_processes.IsRunning(pid))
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
        foreach (var a in apps) Ignore(() => _processes.RequestClose(a.Pid));
        while (apps.Any(a => _processes.IsRunning(a.Pid)) && !deadline.Passed) deadline.SleepPoll(_options.PollInterval);

        var survivors = apps.Where(a => _processes.IsRunning(a.Pid)).ToList();
        if (survivors.Count == 0) return;
        foreach (var a in survivors) Ignore(() => _processes.Kill(a.Pid));
        var killWait = Deadline.After(_clock, _options.KillWait);
        while (survivors.Any(a => _processes.IsRunning(a.Pid)) && !killWait.Passed) killWait.SleepPoll(_options.PollInterval);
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
        var deadline = StartDeadline(null);
        var items = _platform.Items;
        var lookUp = items is not null && (Decisions.CountsItems(selector) || Decisions.CanLookUp(selector));
        var fields = Decisions.Needs(selector) | (lookUp ? ReadField.ItemContainer : ReadField.None);
        var raw = ReadRetryingBusy(app, Decisions.LocatorSpec(selector, fields), Begin(), deadline);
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
                var matches = Decisions.FindAll(selector, raw);
                switch (Decisions.DecideExpect(condition, expected, matches))
                {
                    case ExpectDecision.Pass:
                        return new ExpectResult(deadline.Elapsed.TotalMilliseconds);
                    case ExpectDecision.Strict s:
                        throw StrictError(selector, s.Candidates);
                    case ExpectDecision.Wait w when condition == Condition.Text && matches.Count == 1:
                        // Name and value are not the text: read what they do not hold (Probe).
                        var probed = new List<Observed>();
                        foreach (var q in Decisions.TextProbes)
                        {
                            probed.Add(_platform.Probe(matches[0].Id, q, deadline.Budget(_options.MinCallBudget)));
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
        return ActOn(app, selector, deadline, timeoutMs, pointer is null ? ReadField.None : ReadField.Bounds,
            (RawNode target, IReadOnlyList<RawNode> matches, Epoch epoch, out Observation? refused) =>
            {
                refused = null;
                if (via != ClickVia.Pointer || pointer is null)
                {
                    try
                    {
                        var delivered = _platform.Invoke(target.Id, op, deadline.Budget(_options.MinCallBudget));
                        return new ActionResult(delivered.Route, CheckEffect(delivered, epoch, deadline));
                    }
                    catch (PlatformException e) when (e.Failure == PlatformFailure.NoSemanticRoute && pointer is not null)
                    {
                        // No semantic route: the engine, not the adapter, falls back to the pointer.
                    }
                }
                if (PointerClick(pointer!, target, matches, deadline, out var seen) is { } clicked) return clicked;
                refused = seen;
                return null;
            });
    }

    /// One attempt on the single actionable match: a result, or null with why it may not act now
    /// (rule 16: a covered pointer target), and the loop reads again until the deadline.
    private delegate T? Attempt<T>(RawNode target, IReadOnlyList<RawNode> matches, Epoch epoch, out Observation? refused) where T : class;

    /// Waits for exactly one actionable match of `selector` and runs `act` on it. A Busy app or an
    /// element that went away between the read and `act` means another read, until the deadline.
    private T ActOn<T>(AppEntry app, Selector selector, Deadline deadline, int? timeoutMs, ReadField extra, Attempt<T> act) where T : class
    {
        var items = Decisions.CanLookUp(selector) ? _platform.Items : null;
        var spec = Decisions.LocatorSpec(selector, Decisions.ActionNeeds(selector) | extra
            | (items is null ? ReadField.None : ReadField.ItemContainer));
        var realized = false;
        string? refused = null; // why the pointer may not click now (rule 16), when that was the last word
        Observation last;
        while (true)
        {
            try
            {
                // Every iteration reads afresh, in a new generation: no cache survives from one
                // iteration to the next.
                var epoch = Begin();
                var raw = ReadApp(app, spec, epoch, deadline);
                var matches = Decisions.FindAll(selector, raw);
                if (items is not null && !realized && Decisions.ShouldLookUp(matches)
                    && RealizeItem(items, Decisions.Containers(raw), selector, deadline))
                {
                    // The item is in the tree and in view now: read again at once.
                    realized = true;
                    continue;
                }
                switch (Decisions.DecideAction(matches))
                {
                    case ActionDecision.Act a:
                        refused = null;
                        if (act(a.Target, matches, epoch, out var no) is { } done) return done;
                        last = no ?? Decisions.Observe(matches, "refused");
                        refused = last.Reason;
                        break;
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
            if (deadline.Passed)
            {
                if (refused is not null)
                    throw new DriverException(ErrorKind.NotActionable, $"pointer click on {selector} refused: {refused}",
                        "a pointer click lands on whatever is on top: close or move what covers the element, or click with via semantic")
                    {
                        Last = last,
                    };
                throw TimeoutError($"no single actionable match for {selector}", timeoutMs, last);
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
        ActOn(app, selector, deadline, timeoutMs, ReadField.Focused, FocusAttempt(app, deadline));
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
            window = ActOn(app, selector, deadline, timeoutMs, ReadField.Focused, FocusAttempt(app, deadline));
        }
        CallFor(app, () =>
        {
            send(deadline.Budget(_options.MinCallBudget))(window);
            return 0;
        });
        return new ActionResult(Route.Keys, Effect.Unverified);
    }

    private Attempt<NodeId> FocusAttempt(AppEntry app, Deadline deadline) =>
        (RawNode target, IReadOnlyList<RawNode> _, Epoch epoch, out Observation? refused) =>
        {
            refused = null;
            return FocusOn(app, target, epoch, deadline);
        };

    /// Gives `target` the focus unless it has it, then re-reads until the target reports the focus and
    /// a window of the app is the focused one, within the effect window. Not confirmed: refused.
    private NodeId FocusOn(AppEntry app, RawNode target, Epoch epoch, Deadline deadline)
    {
        if (target.Focused == true && FocusedWindowOf(app) is { } already) return already;
        var delivered = _platform.Invoke(target.Id, SemanticOp.Focus, deadline.Budget(_options.MinCallBudget));
        var window = deadline.Remaining < _options.EffectWindow ? deadline.Remaining : _options.EffectWindow;
        var effectDeadline = Deadline.After(_clock, window);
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
            if (items.Find(c.Id, selector, deadline.Budget(_options.MinCallBudget)) is not { } item) continue;
            items.Realize(item, deadline.Budget(_options.MinCallBudget));
            return true;
        }
        return false;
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
        if (!_processes.IsRunning(app.Pid)) throw new PlatformException(PlatformFailure.AppNotFound, $"pid {app.Pid} is not running");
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
            PlatformFailure.NotFocused => ErrorKind.NotFocused,
            _ => ErrorKind.Platform,
        };
        var message = e.Message;
        if (kind == ErrorKind.Platform && app is not null && !_processes.IsRunning(app.Pid))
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
