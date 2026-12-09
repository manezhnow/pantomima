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
    public bool Selected { get; set; }
    public bool Gone { get; set; }
    public List<FakeElement> Children { get; } = [];

    /// What a click does; null means no semantic route.
    public Func<FakeElement, Delivered>? OnClick { get; set; }

    public FakeElement Add(params FakeElement[] kids)
    {
        Children.AddRange(kids);
        return this;
    }
}

/// A scripted platform over one fake app (pid 42). It records every ReadSpec it was given.
public sealed class FakePlatform(FakeClock clock) : IPlatform
{
    public const int Pid = 42;
    public FakeElement Window { get; set; } = new(Role.Window, "Main");
    public List<ReadSpec> Reads { get; } = [];
    public List<TimeSpan> Budgets { get; } = [];
    public bool Running { get; set; }
    public bool ClosesOnRequest { get; set; } = true;
    public bool HasAnyWindow { get; set; } = true;
    public int Kills { get; private set; }

    /// Read calls that fail as Busy before reads succeed.
    public int BusyReads { get; set; }

    /// How much fake time one tree read costs.
    public TimeSpan ReadCost { get; set; } = TimeSpan.FromMilliseconds(5);

    /// Runs before each read, with the current clock: scripts changes over time.
    public Action<TimeSpan>? BeforeRead { get; set; }

    /// Proofs are read with this element state applied after this many proof reads (null: never).
    public int ProofReads { get; private set; }

    public string Name => "windows";
    public IReadOnlyList<string> Capabilities => ["snapshot", "locator.click"];

    public int Start(string path, IReadOnlyList<string> args)
    {
        if (path == "missing") throw new PlatformException(PlatformFailure.AppNotFound, "no such file");
        Running = true;
        return Pid;
    }

    public bool IsRunning(int pid) => pid == Pid && Running;

    public bool HasWindow(int pid, TimeSpan budget)
    {
        BeforeRead?.Invoke(clock.Now);
        return HasAnyWindow;
    }

    public void RequestClose(int pid)
    {
        if (ClosesOnRequest) Running = false;
    }

    public void Kill(int pid)
    {
        Kills++;
        Running = false;
    }

    public RawTree ReadTree(int pid, ReadSpec spec, TimeSpan budget)
    {
        if (pid != Pid || !Running) throw new PlatformException(PlatformFailure.AppNotFound, "not running");
        Reads.Add(spec);
        Budgets.Add(budget);
        clock.Advance(ReadCost);
        BeforeRead?.Invoke(clock.Now);
        if (BusyReads > 0)
        {
            BusyReads--;
            throw new PlatformException(PlatformFailure.Busy, "UIA_E_TIMEOUT");
        }
        return new RawTree("FakeApp", [ToRaw(Window, spec)]);
    }

    public RawNode ReadNode(NodeId node, ReadSpec spec, TimeSpan budget)
    {
        ProofReads++;
        clock.Advance(ReadCost);
        BeforeRead?.Invoke(clock.Now);
        var e = ((FakeId)node).Element;
        if (e.Gone) throw new PlatformException(PlatformFailure.Gone, "gone");
        return ToRaw(e, spec, children: false);
    }

    public Delivered Click(NodeId node, TimeSpan budget)
    {
        var e = ((FakeId)node).Element;
        if (e.Gone) throw new PlatformException(PlatformFailure.Gone, "gone");
        return e.OnClick?.Invoke(e) ?? throw new PlatformException(PlatformFailure.NoRoute, "no pattern");
    }

    public Delivered Fill(NodeId node, string value, TimeSpan budget)
    {
        var e = ((FakeId)node).Element;
        if (e.Role != Role.Textbox) throw new PlatformException(PlatformFailure.NoRoute, "no value pattern");
        e.Value = value;
        return new Delivered(Route.Value, new Proof(node, ProofField.Value, value));
    }

    public Png Screenshot(int pid, TimeSpan budget) => new(PngEncoder.EncodeRgba(new byte[4 * 2 * 2], 2, 2), 2, 2);

    public ForegroundInfo Foreground() => new(Pid, "Main", 10, 20);

    public SelfStats Stats() => new(1234, null);

    private static RawNode ToRaw(FakeElement e, ReadSpec spec, bool children = true)
    {
        var n = new RawNode { Id = new FakeId(e), Role = e.Role };
        if (spec.Has(ReadField.Name)) n.Name = e.Name;
        if (spec.Has(ReadField.TestId)) n.TestId = e.TestId;
        if (spec.Has(ReadField.Value)) n.Value = e.Value;
        if (spec.Has(ReadField.Enabled)) n.Enabled = e.Enabled;
        if (spec.Has(ReadField.Checked)) n.Checked = e.Checked;
        if (spec.Has(ReadField.Offscreen)) n.Offscreen = e.Offscreen;
        if (spec.Has(ReadField.Selected)) n.Selected = e.Selected;
        if (children)
            foreach (var c in e.Children.Where(c => !c.Gone)) n.Children.Add(ToRaw(c, spec));
        return n;
    }
}
