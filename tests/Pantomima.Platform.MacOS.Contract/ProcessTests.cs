using System.Diagnostics;
using System.Text.Json;
using Pantomima.Testkit;

namespace Pantomima.Platform.MacOS.Contract;

/// Rule 18 on macOS, through the driver: an app bundle starts as a new copy through LaunchServices,
/// leads a process group of its own, and close ends only the copy the driver started. TextEdit is on
/// the system volume, where a process the driver spawned itself would be refused (fact mac.process.open-a).
[TestFixture]
[Category("e2e")]
[NonParallelizable]
public sealed class ProcessTests
{
    private const string TextEdit = "/System/Applications/TextEdit.app";

    private readonly List<int> _users = [];

    [TearDown]
    public void TearDown()
    {
        foreach (var pid in _users)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill();
            }
            catch (ArgumentException)
            {
                // gone
            }
        }
        _users.Clear();
    }

    private static HashSet<int> TextEdits() => Process.GetProcessesByName("TextEdit").Select(p => p.Id).ToHashSet();

    /// TextEdit as the user opens it: not through the driver.
    private int OpenAsUser()
    {
        var before = TextEdits();
        using (var open = Process.Start("/usr/bin/open", ["-n", "-a", TextEdit])) open.WaitForExit();
        var pid = TextEdits().Except(before).Single();
        _users.Add(pid);
        return pid;
    }

    private static bool Exits(int pid, int ms = 5000)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.WaitForExit(ms);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static int ProcessGroup(int pid)
    {
        using var ps = Process.Start(new ProcessStartInfo("/bin/ps", ["-o", "pgid=", "-p", pid.ToString(System.Globalization.CultureInfo.InvariantCulture)]) { RedirectStandardOutput = true })!;
        var output = ps.StandardOutput.ReadToEnd();
        ps.WaitForExit();
        return int.Parse(output.Trim(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string LaunchParams => $$"""{"path":{{JsonSerializer.Serialize(TextEdit)}}}""";

    [Test]
    [Fact("mac.process.open-a")]
    [Fact("mac.process.ls-own-group")]
    public void Launch_opens_a_new_copy_that_leads_its_group_and_close_ends_only_it()
    {
        var driver = E2E.Driver; // first: ignored off macOS (rule 13)
        var user = OpenAsUser();
        using var s = new ProcessSession(driver);
        var launched = s.Call("app.launch", LaunchParams);
        var pid = launched.GetProperty("pid").GetInt32();
        Assert.Multiple(() =>
        {
            Assert.That(pid, Is.Not.EqualTo(user), "launch starts a new process, it never takes the open one");
            Assert.That(ProcessGroup(pid), Is.EqualTo(pid), "LaunchServices starts the app as the leader of its own group");
        });
        s.Call("app.close", $$"""{"appId":"{{launched.GetProperty("appId").GetString()}}"}""");
        Assert.Multiple(() =>
        {
            Assert.That(Exits(pid), Is.True, "the launched copy closed");
            Assert.That(Exits(user, 0), Is.False, "the user's copy is still open");
        });
    }

    [Test]
    public void Closing_the_drivers_stdin_closes_its_apps_but_not_attached_ones()
    {
        var driver = E2E.Driver; // first: ignored off macOS (rule 13)
        var user = OpenAsUser();
        using var s = new ProcessSession(driver);
        s.Call("app.attach", $$"""{"pid":{{user}}}""");
        var pid = s.Call("app.launch", LaunchParams).GetProperty("pid").GetInt32();
        Assert.That(s.CloseInput(), Is.EqualTo(0));
        Assert.Multiple(() =>
        {
            Assert.That(Exits(pid), Is.True, "the launched copy closed");
            Assert.That(Exits(user, 0), Is.False, "the attached copy is still open");
        });
    }

    [Test]
    public void A_missing_bundle_is_app_not_found()
    {
        var driver = E2E.Driver; // first: ignored off macOS (rule 13)
        using var s = new ProcessSession(driver);
        var e = Assert.Throws<RpcErrorException>(() => s.Call("app.launch", """{"path":"/Applications/No Such App.app"}"""));
        Assert.That(e!.Kind, Is.EqualTo("app_not_found"), e.Message);
    }
}
