using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Engine.Tests;

/// Time that moves only when the engine sleeps or a fake OS call costs time.
public sealed class FakeClock : IClock
{
    public TimeSpan Now { get; private set; } = TimeSpan.FromSeconds(100);
    public int Sleeps { get; private set; }

    public void Sleep(TimeSpan duration)
    {
        Assert.That(duration, Is.GreaterThan(TimeSpan.Zero), "the engine never sleeps for nothing");
        Sleeps++;
        Now += duration;
    }

    public void Advance(TimeSpan d) => Now += d;
}

public sealed class FakeId(FakeElement element) : NodeId
{
    public FakeElement Element { get; } = element;
    /// The read that made this id; null for ids a test makes. Like a CF ref on macOS, an id of a
    /// released generation is dead: its reads answer Gone.
    public Epoch? Epoch { get; init; }
    public override string Describe() => Element.TestId ?? Element.Name ?? Element.Role.WireName();
}

/// A mutable element of the fake app.
public sealed class FakeElement(Role role, string? name = null, string? testId = null)
{
    public Role Role { get; } = role;
    public string? Name { get; set; } = name;
    public string? TestId { get; } = testId;
    public string? Value { get; set; }
    public bool Enabled { get; set; } = true;
    public bool? Checked { get; set; }
    public bool Offscreen { get; set; }
    /// The platform's own flag (UIA IsOffscreen); null: the platform has none.
    public bool? ReportedOffscreen { get; set; }
    /// Null: the element cannot be selected (no SelectionItem pattern).
    public bool? Selected { get; set; }
    public bool Focused { get; set; }
    public bool Gone { get; set; }
    public bool ItemContainer { get; set; }
    public Bounds? Bounds { get; set; } = new(10, 20, 100, 30);
    public List<FakeElement> Children { get; } = [];

    /// What a click does; null means no semantic route.
    public Func<FakeElement, Delivered>? OnClick { get; set; }

    public FakeElement Add(params FakeElement[] kids)
    {
        Children.AddRange(kids);
        return this;
    }
}

/// The window of the fake app as a root: reading it reads the whole tree.
public sealed class FakeWindowId : NodeId
{
    public override string Describe() => "window";
}

/// A scripted platform over one fake app (pid 42). It records every tree read's ReadSpec.
public sealed class FakePlatform(FakeClock clock) : IPlatform, IProcesses
{
    public const int Pid = 42;
    public FakeElement Window { get; set; } = new(Role.Window, "Main");
    public List<ReadSpec> Reads { get; } = [];
    public List<TimeSpan> Budgets { get; } = [];
    public bool Running { get; set; }
    public bool ClosesOnRequest { get; set; } = true;
    public bool HasAnyWindow { get; set; } = true;
    public int Kills { get; private set; }
    public List<Epoch> Releases { get; } = [];

    /// Tree reads that fail as Busy before reads succeed.
    public int BusyReads { get; set; }

    /// How much fake time one tree read costs.
    public TimeSpan ReadCost { get; set; } = TimeSpan.FromMilliseconds(5);

    /// Runs before each read, with the current clock: scripts changes over time.
    public Action<TimeSpan>? BeforeRead { get; set; }

    public int ProofReads { get; private set; }

    public Conventions Conventions { get; } = new("windows", ModifierKey.Control, CoordinateUnits.PhysicalPixels);

    public ICapture? Capture { get; } = new FakeCapture();

    public IItemLookup? Items { get; set; }

    public FakePointer? PointerInput { get; set; }

    IPointerInput? IPlatform.Pointer => PointerInput;

    // --- IProcesses

    private sealed class FakeLaunched : LaunchedProcess
    {
        public override int Pid => FakePlatform.Pid;
        public override DateTimeOffset StartedAt { get; } = DateTimeOffset.UnixEpoch;
    }

    public LaunchedProcess Start(string path, IReadOnlyList<string> args)
    {
        if (path == "missing") throw new PlatformException(PlatformFailure.AppNotFound, "no such file");
        Running = true;
        return new FakeLaunched();
    }

    public bool IsRunning(LaunchedProcess process) => Running;

    public bool IsRunning(int pid) => pid == Pid && Running;

    public string Name(int pid) => "FakeApp";

    public void RequestClose(LaunchedProcess process)
    {
        if (ClosesOnRequest) Running = false;
    }

    public void Kill(LaunchedProcess process)
    {
        Kills++;
        Running = false;
    }

    public SelfStats Self() => new(1234, null);

    // --- IPlatform

    public IReadOnlyList<NodeId> Roots(int pid, Epoch e, Budget b)
    {
        if (pid != Pid || !Running) throw new PlatformException(PlatformFailure.AppNotFound, "not running");
        BeforeRead?.Invoke(clock.Now);
        return HasAnyWindow ? [new FakeWindowId()] : [];
    }

    public ReadResult Read(NodeId at, ReadSpec spec, Epoch e, Budget b)
    {
        clock.Advance(ReadCost);
        BeforeRead?.Invoke(clock.Now);
        if (at is FakeWindowId)
        {
            Reads.Add(spec);
            Budgets.Add(b.Remaining);
            if (BusyReads > 0)
            {
                BusyReads--;
                throw new PlatformException(PlatformFailure.Busy, "UIA_E_TIMEOUT");
            }
            return new ReadResult(ToRaw(Window, spec, e));
        }
        ProofReads++;
        var id = (FakeId)at;
        if (id.Epoch is { } made && Releases.Any(r => made.Value < r.Value))
            throw new PlatformException(PlatformFailure.Gone, "an id of a released read");
        var el = id.Element;
        if (el.Gone) throw new PlatformException(PlatformFailure.Gone, "gone");
        return new ReadResult(ToRaw(el, spec, e, children: spec.MaxDepth != 0));
    }

    public Delivered Invoke(NodeId n, SemanticOp op, Budget b)
    {
        var e = ((FakeId)n).Element;
        if (e.Gone) throw new PlatformException(PlatformFailure.Gone, "gone");
        switch (op)
        {
            case ActivateOp:
                var delivered = e.OnClick?.Invoke(e) ?? throw new PlatformException(PlatformFailure.NoSemanticRoute, "no pattern");
                // A proof names the invoked id, as an adapter's does: it lives as long as that read.
                return delivered with { Proofs = [.. delivered.Proofs.Select(p => p.Target is FakeId f && f.Element == e ? p with { Target = n } : p)] };
            case SetValueOp v:
                if (e.Role != Role.Textbox) throw new PlatformException(PlatformFailure.NoSemanticRoute, "no value pattern");
                e.Value = v.Value;
                return Delivered.Proven(Route.Value, new Proof(n, ProofField.Value, v.Value));
            case FocusOp:
                e.Focused = true;
                return Delivered.Proven(Route.Focus, new Proof(n, ProofField.Focused, "true"));
            default:
                throw new PlatformException(PlatformFailure.Unsupported, op.ToString());
        }
    }

    public void Release(Epoch olderThan) => Releases.Add(olderThan);

    /// What Probe reads; none by default.
    public Func<FakeElement, ProbeQuery, Observed> OnProbe { get; set; } = (_, _) => Observed.None;

    public List<ProbeQuery> Probes { get; } = [];

    public Observed Probe(NodeId n, ProbeQuery q, Budget b)
    {
        Probes.Add(q);
        return OnProbe(((FakeId)n).Element, q);
    }

    public ForegroundInfo Foreground() => new(Pid, "Main", 10, 20);

    /// The window with the keyboard focus: the app's, unless a test gives it to another process.
    public FocusedWindow? Focus { get; set; } = new(Pid, new FakeWindowId());

    public FocusedWindow? FocusedWindow() => Focus;

    /// Keyboard input as the fake received it: "press Control+A", "type hi".
    public List<string> Keys { get; } = [];

    public IKeyboard? Keyboard => new FakeKeyboard(this);

    private sealed class FakeKeyboard(FakePlatform p) : IKeyboard
    {
        public void Press(NodeId window, Chord chord, Budget b) => p.Keys.Add("press " + chord);

        public void Type(NodeId window, string text, Budget b) => p.Keys.Add("type " + text);
    }
    private static RawNode ToRaw(FakeElement e, ReadSpec spec, Epoch epoch, bool children = true)
    {
        var n = new RawNode { Id = new FakeId(e) { Epoch = epoch }, Role = e.Role };
        if (spec.Has(ReadField.Name)) n.Name = e.Name;
        if (spec.Has(ReadField.TestId)) n.TestId = e.TestId;
        if (spec.Has(ReadField.Value)) n.Value = e.Value;
        if (spec.Has(ReadField.Enabled)) n.Enabled = e.Enabled;
        if (spec.Has(ReadField.Checked)) n.Checked = e.Checked;
        if (spec.Has(ReadField.Offscreen))
        {
            n.Offscreen = e.Offscreen;
            n.ReportedOffscreen = e.ReportedOffscreen;
        }
        if (spec.Has(ReadField.Selected)) n.Selected = e.Selected;
        if (spec.Has(ReadField.Focused)) n.Focused = e.Focused;
        if (spec.Has(ReadField.ItemContainer)) n.ItemContainer = e.ItemContainer;
        if (spec.Has(ReadField.Bounds)) n.Bounds = e.Bounds;
        if (spec.ContentUnread && ReadSpec.IsRow(e.Role) && e.Offscreen)
        {
            n.ContentUnread = true;
            return n;
        }
        if (children)
            foreach (var c in e.Children.Where(c => !c.Gone)) n.Children.Add(ToRaw(c, spec, epoch));
        return n;
    }
}

public sealed class FakeCapture : ICapture
{
    public Png Window(int pid, Budget b) => new(PngEncoder.EncodeRgba(new byte[4 * 2 * 2], 2, 2), 2, 2);
}

/// A virtualizing container: `Hidden` items are not in the tree until realized.
public sealed class FakeItems(FakeElement grid) : IItemLookup
{
    public List<FakeElement> Hidden { get; } = [];
    public int? Total { get; set; }
    public int Finds { get; private set; }
    public int Realizes { get; private set; }

    /// The container answers every lookup with E_INVALIDARG (cTrader's containers for AutomationId).
    public bool Refuses { get; set; }

    /// Like macOS: no lookup off screen without a scroll (fact mac.ax.offscreen-text-needs-view).
    public bool FindsOffScreen { get; set; } = true;

    public NodeId? Find(NodeId container, Selector item, Budget b)
    {
        Finds++;
        if (Refuses) throw new PlatformException(PlatformFailure.Other, "FindItemByProperty: UI Automation error 0x80070057 (ArgumentException)");
        Assert.That(((FakeId)container).Element, Is.SameAs(grid));
        return grid.Children.Concat(Hidden).FirstOrDefault(e => e.Name == item.Name) is { } hit ? new FakeId(hit) : null;
    }

    public void Realize(NodeId item, Budget b)
    {
        Realizes++;
        var e = ((FakeId)item).Element;
        if (Hidden.Remove(e)) grid.Children.Add(e);
    }

    /// What other containers answer (a list has no Grid pattern: UIA reads its row count as 0).
    public Dictionary<FakeElement, int?> CountOf { get; } = new(ReferenceEqualityComparer.Instance);

    public int? Count(NodeId container, Budget b) =>
        CountOf.TryGetValue(((FakeId)container).Element, out var n) ? n : Total;
}

/// Pointer input whose hit test answers what the test says; records raises and clicks.
public sealed class FakePointer : IPointerInput
{
    public Func<FakeElement, Hit> OnHit { get; set; } = _ => new Hit(HitKind.Target);
    public int Raises { get; private set; }
    public List<(int X, int Y)> Clicks { get; } = [];

    public Hit HitTest(NodeId target, int x, int y, Budget b) => OnHit(((FakeId)target).Element);

    public void Raise(NodeId target, Budget b) => Raises++;

    /// What a click does to the app; nothing by default.
    public Action<int, int>? OnClick { get; set; }

    public void Click(int x, int y, Budget b)
    {
        Clicks.Add((x, y));
        OnClick?.Invoke(x, y);
    }
}
