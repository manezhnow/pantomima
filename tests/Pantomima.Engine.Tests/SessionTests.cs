using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Engine.Tests;

/// Sessions (refs per client), cancellation between OS calls, and the unique selector of a candidate
/// (ADR 0006, "Входной порт и сессии"; MCP in phase 3).
public sealed class SessionTests
{
    private FakeClock _clock = null!;
    private FakePlatform _platform = null!;
    private Automation _engine = null!;
    private string _app = "";

    private static FakeElement Button(string name, string? testId = null) =>
        new(Role.Button, name, testId) { OnClick = _ => Delivered.Unprovable(Route.Invoke) };

    [SetUp]
    public void SetUp()
    {
        _clock = new FakeClock();
        _platform = new FakePlatform(_clock);
        _platform.Window = new FakeElement(Role.Window, "Orders").Add(
            new FakeElement(Role.Group, "Buy", "buy").Add(Button("OK"), new FakeElement(Role.Textbox, "Volume")),
            new FakeElement(Role.Group, "Sell", "sell").Add(Button("OK"), new FakeElement(Role.Textbox, "Volume")),
            Button("Close", "close"),
            new FakeElement(Role.Group).Add(Button("Help")),
            new FakeElement(Role.Group).Add(Button("Help")));
        _engine = new Automation(_platform, _platform, _clock);
        _app = _engine.Launch("fixture", [], null).AppId;
    }

    private static DriverException Fails(Action a) => Assert.Throws<DriverException>(() => a())!;

    private static string RefOf(SnapshotResult s, string name, string? parentTestId = null)
    {
        var stack = new Stack<(Node Node, Node? Parent)>([(s.Tree, null)]);
        while (stack.Count > 0)
        {
            var (n, p) = stack.Pop();
            if (n.Name == name && (parentTestId is null || p?.TestId == parentTestId)) return n.Ref;
            foreach (var c in n.Children) stack.Push((c, n));
        }
        throw new InvalidOperationException(name);
    }

    [Test]
    public void Each_session_has_its_own_refs()
    {
        var a = _engine.OpenSession();
        var b = _engine.OpenSession();
        var inA = _engine.Within(a);
        var inB = _engine.Within(b);
        var snapA = inA.Snapshot(_app);
        var closeA = RefOf(snapA, "Close");

        // B's snapshots count their own refs and do not make A's stale.
        inB.Snapshot(_app);
        var snapB = inB.Snapshot(_app);
        Assert.That(RefOf(snapB, "Close"), Is.Not.EqualTo(closeA));
        Assert.That(inA.ClickRef(_app, closeA).Route, Is.EqualTo(Route.Invoke));

        // A ref of A means nothing in a session that never took a snapshot.
        var c = _engine.OpenSession();
        Assert.That(Fails(() => _engine.Within(c).ClickRef(_app, closeA)).Kind, Is.EqualTo(ErrorKind.NotFound));
    }

    [Test]
    public void A_closed_session_is_refused()
    {
        var a = _engine.OpenSession();
        _engine.CloseSession(a);
        Assert.Throws<InvalidOperationException>(() => _engine.Within(a));
    }

    [Test]
    public void A_cancelled_call_stops_before_its_next_os_call()
    {
        using var cancel = new CancellationTokenSource();
        var at = _clock.Now + TimeSpan.FromMilliseconds(300);
        var readsAfterCancel = 0;
        _platform.BeforeRead = now =>
        {
            if (cancel.IsCancellationRequested) readsAfterCancel++;
            if (now >= at) cancel.Cancel();
        };
        var engine = _engine.Within(_engine.OpenSession(), cancel.Token);
        var t0 = _clock.Now;
        var e = Fails(() => engine.Click(_app, new Selector(Role.Button, "Missing"), 30_000));
        Assert.Multiple(() =>
        {
            Assert.That(e.Kind, Is.EqualTo(ErrorKind.Cancelled));
            Assert.That(_clock.Now - t0, Is.LessThan(TimeSpan.FromMilliseconds(500)), "not at the 30 s deadline");
            Assert.That(readsAfterCancel, Is.Zero, "no OS call after the cancellation was seen");
        });
    }

    [Test]
    public void A_call_cancelled_before_it_starts_makes_no_os_call()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var reads = 0;
        _platform.BeforeRead = _ => reads++;
        Assert.That(Fails(() => _engine.Within(_engine.OpenSession(), cancel.Token).Count(_app, new Selector(Role.Button))).Kind, Is.EqualTo(ErrorKind.Cancelled));
        Assert.That(reads, Is.Zero);
    }

    [Test]
    public void Candidates_of_an_ambiguous_selector_get_a_unique_selector_each()
    {
        Assert.That(Fails(() => _engine.Click(_app, new Selector(Role.Button, "OK"), 1000)).Kind, Is.EqualTo(ErrorKind.Strict));
        var found = _engine.UniqueSelectors(_app, new Selector(Role.Button, "OK"));
        Assert.That(found.Select(f => f.Unique), Is.EqualTo(new Selector?[]
        {
            new(Role.Button, "OK", Within: new Selector(TestId: "buy")),
            new(Role.Button, "OK", Within: new Selector(TestId: "sell")),
        }));
        // Each one picks its candidate alone, by the same rules as an action.
        foreach (var f in found) Assert.That(_engine.Click(_app, f.Unique!, 1000).Route, Is.EqualTo(Route.Invoke));
    }

    [Test]
    public void A_candidate_with_its_own_testId_gets_the_testId()
    {
        var found = _engine.UniqueSelectors(_app, new Selector(Role.Button));
        Assert.That(found.Select(f => f.Unique), Does.Contain(new Selector(TestId: "close")));
    }

    [Test]
    public void A_candidate_no_selector_can_tell_apart_gets_none()
    {
        // Two "Help" buttons in two unnamed groups: nothing but position tells them apart.
        var found = _engine.UniqueSelectors(_app, new Selector(Role.Button, "Help"));
        Assert.That(found, Has.Count.EqualTo(2));
        Assert.That(found.Select(f => f.Unique), Is.All.Null);
    }
}
