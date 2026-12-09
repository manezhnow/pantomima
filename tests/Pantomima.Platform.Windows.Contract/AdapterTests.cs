using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Testkit;

namespace Pantomima.Platform.Windows.Contract;

/// The adapter itself on the WPF scene, below the engine: what it reads and why rule 22 holds.
[TestFixture]
[Category("e2e")]
[NonParallelizable]
public sealed class AdapterTests
{
    private static readonly Budget Budget = new(TimeSpan.FromSeconds(5));
    private readonly WindowsProcesses _processes = new();
    private readonly List<LaunchedProcess> _started = [];
    private Epoch _epoch = Epoch.First;

    [TearDown]
    public void TearDown()
    {
        foreach (var p in _started) _processes.Kill(p);
        _started.Clear();
    }

    private WindowsPlatform NewPlatform(bool autoSetFocus = false) => new(_processes, autoSetFocus);

    /// Every window of the app, as the engine reads it: roots, then one read per root.
    private List<RawNode> ReadAll(WindowsPlatform platform, int pid, ReadSpec spec)
    {
        _epoch = _epoch.Next();
        return platform.Roots(pid, _epoch, Budget).Select(r => platform.Read(r, spec, _epoch, Budget).Root).ToList();
    }

    [Test]
    [Fact("win.uia.raw-view-only-content")]
    public void Reads_the_raw_view_where_template_text_lives()
    {
        var platform = NewPlatform();
        var pid = Launch(platform);
        var save = Find(platform, pid, "save", ReadField.TestId | ReadField.Name);
        // A button's caption is a TextBlock of its template: in the raw view only (IsControlElement = false).
        Assert.That(save.Children.Select(c => (c.Role, c.Name)), Does.Contain((Role.Text, "Save")), "the raw view shows the button's TextBlock");
    }

    [Test]
    [Fact("win.uia.titlebar-chrome")]
    [Fact("win.wpf.slider-parts")]
    public void Reads_leave_out_the_title_bar_and_the_slider_parts()
    {
        var platform = NewPlatform();
        var pid = Launch(platform);
        _ = Find(platform, pid, "save", ReadField.TestId);
        var names = ReadAll(platform, pid, new ReadSpec(ReadField.Name)).SelectMany(Flatten).Where(n => n.Role == Role.Button).Select(n => n.Name).ToList();
        Assert.That(names, Is.EquivalentTo(new[] { "Save", "Cancel", "Publish" }), "only the app's own buttons");
    }

    [Test]
    [Fact("win.uia.raw-view-only-content")]
    public void Elements_of_the_form_are_on_screen_by_their_bounds()
    {
        var platform = NewPlatform();
        var pid = Launch(platform);
        var save = Find(platform, pid, "save", ReadField.TestId | ReadField.Offscreen | ReadField.Bounds);
        Assert.That(save.Offscreen, Is.False);
        Assert.That(save.Bounds is { IsEmpty: false }, Is.True);
    }

    /// The cause of the focus steal in the bake-off (fact win.uia.auto-set-focus): with UIA's default
    /// AutoSetFocus = TRUE a pattern call activates the background window. If this fails, the default
    /// changed and the fact needs a new look.
    [Test]
    [Fact("win.uia.auto-set-focus")]
    public void Uia_default_AutoSetFocus_takes_the_foreground()
    {
        var platform = NewPlatform(autoSetFocus: true);
        var driven = Launch(platform);
        _ = Launch(platform); // the cover copy
        var before = NotInFront(platform, driven);
        var editor = Find(platform, driven, "editor", ReadField.TestId).Id;
        platform.Invoke(editor, SemanticOp.SetValue("background"), Budget);
        var after = platform.Foreground();
        Assert.That(after.Pid, Is.EqualTo(driven), $"with AutoSetFocus on, fill should have activated the driven app (was {before.Pid})");
        Assert.That((after.CursorX, after.CursorY), Is.EqualTo((before.CursorX, before.CursorY)), "semantic actions never move the cursor");
    }

    private int Launch(WindowsPlatform platform)
    {
        var launched = _processes.Start(E2E.Scene, ["--screen", "form"]);
        _started.Add(launched);
        var pid = launched.Pid;
        bool HasWindow() => platform.Roots(pid, _epoch, Budget).Count > 0;
        for (var i = 0; i < 100 && !HasWindow(); i++) Thread.Sleep(100);
        Assert.That(HasWindow(), Is.True, "the scene showed no window in 10 s");
        return pid;
    }

    private static ForegroundInfo NotInFront(WindowsPlatform platform, int driven)
    {
        for (var i = 0; i < 50; i++)
        {
            var now = platform.Foreground();
            if (now.Pid != driven && now.Pid != 0) return now;
            Thread.Sleep(100);
        }
        Assert.Inconclusive($"the driven app (pid {driven}) stayed in front");
        return null!;
    }

    private RawNode Find(WindowsPlatform platform, int pid, string testId, ReadField fields)
    {
        for (var i = 0; i < 50; i++)
        {
            if (ReadAll(platform, pid, new ReadSpec(fields | ReadField.TestId)).SelectMany(Flatten).FirstOrDefault(n => n.TestId == testId) is { } node) return node;
            Thread.Sleep(100);
        }
        Assert.Fail($"no element with testId {testId}");
        return null!;
    }

    private static IEnumerable<RawNode> Flatten(RawNode n) => n.Children.SelectMany(Flatten).Prepend(n);
}
