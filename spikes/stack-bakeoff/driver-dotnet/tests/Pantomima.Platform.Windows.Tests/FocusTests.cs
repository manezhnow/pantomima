using Pantomima.Ports;

namespace Pantomima.Platform.Windows.Tests;

/// Rule 22 of ADR 0006: an action on a background app must not bring it to the foreground.
/// Two copies of the WPF fixture: `driven` is acted on, `cover` is launched last so the driven copy
/// is not in front. Whichever window is in front then (the cover copy, or another app when Windows'
/// foreground lock keeps the new copy behind) must stay in front.
/// The cause of the steal seen in the bake-off was UIA's own default
/// (IUIAutomation2.AutoSetFocus = TRUE: pattern calls set focus to the element first, and focusing an
/// element of an inactive window activates it). The second test keeps that default on purpose, so the
/// fact stays proven on whatever Windows build runs it.
[TestFixture]
[NonParallelizable]
public sealed class FocusTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);
    private readonly List<(IPlatform Platform, int Pid)> _started = [];

    private static string Fixture => Environment.GetEnvironmentVariable("PANTOMIMA_WPF_FIXTURE") is { Length: > 0 } p
        ? p
        : throw new IgnoreException("set PANTOMIMA_WPF_FIXTURE to the WPF fixture's exe");

    [TearDown]
    public void TearDown()
    {
        foreach (var (platform, pid) in _started) platform.Kill(pid);
        _started.Clear();
    }

    [Test]
    public void Actions_on_a_background_window_do_not_take_the_foreground()
    {
        var steals = Drive(new WindowsPlatform());
        Assert.That(steals, Is.Empty, "the foreground moved to the driven app after these actions");
    }

    [Test]
    public void Uia_default_AutoSetFocus_takes_the_foreground()
    {
        // Only the first action is checked: once the driven window is in front, later actions prove nothing.
        var steals = Drive(new WindowsPlatform(autoSetFocus: true), firstOnly: true);
        Assert.That(steals, Is.EqualTo(new[] { "fill" }),
            "with UIA's default AutoSetFocus a pattern call activates the driven window; if this fails, the default changed");
    }

    /// Fill, click and toggle on the background copy; returns the actions after which the
    /// foreground had changed.
    private List<string> Drive(WindowsPlatform platform, bool firstOnly = false)
    {
        var driven = Launch(platform);
        _ = Launch(platform); // the cover copy
        var before = NotInFront(platform, driven);
        var editor = Find(platform, driven, "editor");
        var save = Find(platform, driven, "save");
        var wrap = Find(platform, driven, "wrap");

        var steals = new List<string>();
        void Check(string action)
        {
            var now = platform.Foreground();
            if (now.Pid != before.Pid) steals.Add(action);
            Assert.That((now.CursorX, now.CursorY), Is.EqualTo((before.CursorX, before.CursorY)), $"the cursor moved after {action}");
        }
        platform.Fill(editor, "background", Budget);
        Check("fill");
        if (firstOnly) return steals;
        platform.Click(save, Budget);
        Check("click");
        platform.Click(wrap, Budget);
        Check("toggle");
        return steals;
    }

    private int Launch(WindowsPlatform platform)
    {
        var pid = platform.Start(Fixture, []);
        _started.Add((platform, pid));
        for (var i = 0; i < 100 && !platform.HasWindow(pid, Budget); i++) Thread.Sleep(100);
        Assert.That(platform.HasWindow(pid, Budget), Is.True, "the fixture showed no window in 10 s");
        return pid;
    }

    /// The foreground once the driven app is not in it.
    private static ForegroundInfo NotInFront(WindowsPlatform platform, int driven)
    {
        for (var i = 0; i < 50; i++)
        {
            var now = platform.Foreground();
            if (now.Pid != driven && now.Pid != 0) return now;
            Thread.Sleep(100);
        }
        Assert.Inconclusive($"the driven app (pid {driven}) stayed in front: the test cannot tell a steal from no steal");
        return null!;
    }

    private static NodeId Find(WindowsPlatform platform, int pid, string testId)
    {
        for (var i = 0; i < 50; i++)
        {
            var tree = platform.ReadTree(pid, new ReadSpec(ReadField.TestId), Budget);
            if (tree.Windows.SelectMany(Flatten).FirstOrDefault(n => n.TestId == testId) is { } node) return node.Id;
            Thread.Sleep(100);
        }
        Assert.Fail($"no element with testId {testId}");
        return null!;
    }

    private static IEnumerable<RawNode> Flatten(RawNode n) => n.Children.SelectMany(Flatten).Prepend(n);
}
