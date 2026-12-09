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
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);
    private readonly List<(IPlatform Platform, int Pid)> _started = [];

    [TearDown]
    public void TearDown()
    {
        foreach (var (platform, pid) in _started) platform.Kill(pid);
        _started.Clear();
    }

    [Test]
    [Fact("win.uia.raw-view-only-content")]
    public void Reads_the_raw_view_where_template_text_lives()
    {
        var platform = new WindowsPlatform();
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
        var platform = new WindowsPlatform();
        var pid = Launch(platform);
        _ = Find(platform, pid, "save", ReadField.TestId);
        var tree = platform.ReadTree(pid, new ReadSpec(ReadField.Name), Budget);
        var names = tree.Windows.SelectMany(Flatten).Where(n => n.Role == Role.Button).Select(n => n.Name).ToList();
        Assert.That(names, Is.EquivalentTo(new[] { "Save", "Cancel", "Publish" }), "only the app's own buttons");
    }

    [Test]
    [Fact("win.uia.raw-view-only-content")]
    public void Elements_of_the_form_are_on_screen_by_their_bounds()
    {
        var platform = new WindowsPlatform();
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
        var platform = new WindowsPlatform(autoSetFocus: true);
        var driven = Launch(platform);
        _ = Launch(platform); // the cover copy
        var before = NotInFront(platform, driven);
        var editor = Find(platform, driven, "editor", ReadField.TestId).Id;
        platform.Fill(editor, "background", Budget);
        var after = platform.Foreground();
        Assert.That(after.Pid, Is.EqualTo(driven), $"with AutoSetFocus on, fill should have activated the driven app (was {before.Pid})");
        Assert.That((after.CursorX, after.CursorY), Is.EqualTo((before.CursorX, before.CursorY)), "semantic actions never move the cursor");
    }

    private int Launch(WindowsPlatform platform)
    {
        var pid = platform.Start(E2E.Scene, ["--screen", "form"]);
        _started.Add((platform, pid));
        for (var i = 0; i < 100 && !platform.HasWindow(pid, Budget); i++) Thread.Sleep(100);
        Assert.That(platform.HasWindow(pid, Budget), Is.True, "the scene showed no window in 10 s");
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

    private static RawNode Find(WindowsPlatform platform, int pid, string testId, ReadField fields)
    {
        for (var i = 0; i < 50; i++)
        {
            var tree = platform.ReadTree(pid, new ReadSpec(fields | ReadField.TestId), Budget);
            if (tree.Windows.SelectMany(Flatten).FirstOrDefault(n => n.TestId == testId) is { } node) return node;
            Thread.Sleep(100);
        }
        Assert.Fail($"no element with testId {testId}");
        return null!;
    }

    private static IEnumerable<RawNode> Flatten(RawNode n) => n.Children.SelectMany(Flatten).Prepend(n);
}
