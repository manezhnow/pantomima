using System.Diagnostics;
using System.Text.Json;
using Pantomima.Testkit;

namespace Pantomima.Platform.Windows.Contract;

/// Rule 18 on Windows, through the published driver: it closes only the scene it launched, its apps
/// die with it even when it is killed (job object), and packaged activation goes through
/// IApplicationActivationManager. Fact win.process.job-object.
[TestFixture]
[Category("e2e")]
[NonParallelizable]
[Fact("win.process.job-object")]
public sealed class ProcessTests
{
    private readonly List<Process> _users = [];

    [TearDown]
    public void TearDown()
    {
        foreach (var p in _users)
        {
            if (!p.HasExited) p.Kill();
            p.Dispose();
        }
        _users.Clear();
    }

    private static string LaunchParams => $$"""{"path":{{JsonSerializer.Serialize(E2E.Scene)}},"args":["--screen","form"]}""";

    /// The scene as the user opens it: not through the driver.
    private Process OpenAsUser()
    {
        var p = Process.Start(new ProcessStartInfo(E2E.Scene, ["--screen", "form"]) { UseShellExecute = false })!;
        _users.Add(p);
        p.WaitForInputIdle(10_000);
        return p;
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
            return true; // already gone
        }
    }

    [Test]
    public void Close_ends_the_launched_scene_and_not_the_users_copy()
    {
        var user = OpenAsUser();
        using var s = new ProcessSession(E2E.Driver);
        var launched = s.Call("app.launch", LaunchParams);
        var pid = launched.GetProperty("pid").GetInt32();
        Assert.That(pid, Is.Not.EqualTo(user.Id), "launch starts a new process, it never takes the open one");
        s.Call("app.close", $$"""{"appId":"{{launched.GetProperty("appId").GetString()}}"}""");
        Assert.Multiple(() =>
        {
            Assert.That(Exits(pid), Is.True, "the launched scene closed");
            Assert.That(user.HasExited, Is.False, "the user's scene is still open");
        });
    }

    [Test]
    public void Closing_the_drivers_stdin_closes_its_apps_but_not_attached_ones()
    {
        var user = OpenAsUser();
        using var s = new ProcessSession(E2E.Driver);
        s.Call("app.attach", $$"""{"pid":{{user.Id}}}""");
        var pid = s.Call("app.launch", LaunchParams).GetProperty("pid").GetInt32();
        Assert.That(s.CloseInput(), Is.EqualTo(0));
        Assert.Multiple(() =>
        {
            Assert.That(Exits(pid), Is.True, "the launched scene closed");
            Assert.That(user.HasExited, Is.False, "the attached scene is still open");
        });
    }

    [Test]
    public void Killing_the_driver_ends_its_apps_through_the_job_object()
    {
        var user = OpenAsUser();
        using var s = new ProcessSession(E2E.Driver);
        var pid = s.Call("app.launch", LaunchParams).GetProperty("pid").GetInt32();
        s.KillDriver(); // no shutdown code runs: only the job's kill-on-close can end the scene
        Assert.Multiple(() =>
        {
            Assert.That(Exits(pid), Is.True, "the launched scene died with the driver");
            Assert.That(user.HasExited, Is.False, "the user's scene is not in the driver's job");
        });
    }

    [Test]
    public void Activate_is_declared_and_an_unknown_aumid_is_app_not_found()
    {
        using var s = new ProcessSession(E2E.Driver);
        var caps = s.Call("hello").GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ToList();
        Assert.That(caps, Does.Contain("app.activate"));
        var e = Assert.Throws<RpcErrorException>(() => s.Call("app.activate", """{"aumid":"Pantomima.NoSuchPackage_0000000000000!App"}"""));
        Assert.That(e!.Kind, Is.EqualTo("app_not_found"), e.Message);
    }

    /// Needs an installed packaged app (Calculator on Windows 11): PANTOMIMA_E2E_AUMID, e.g.
    /// Microsoft.WindowsCalculator_8wekyb3d8bbwe!App. CI sets it when the runner has one. Calculator is
    /// multi-instance: a second activation starts a second copy, never hands back one that is open.
    [Test]
    [Fact("win.store.launch-stub")]
    [Fact("win.store.frame-pid")]
    public void Activate_starts_its_own_copy_of_a_packaged_app_and_close_ends_only_it()
    {
        var aumid = Environment.GetEnvironmentVariable("PANTOMIMA_E2E_AUMID");
        if (string.IsNullOrEmpty(aumid)) Assert.Ignore("set PANTOMIMA_E2E_AUMID to a packaged app's AUMID to run this test");
        using var s = new ProcessSession(E2E.Driver);
        var param = $$"""{"aumid":{{JsonSerializer.Serialize(aumid)}},"timeoutMs":15000}""";
        var first = s.Call("app.activate", param);
        var pid = first.GetProperty("pid").GetInt32();
        var appId = first.GetProperty("appId").GetString();
        Assert.That(s.Call("snapshot", $$"""{"appId":"{{appId}}","depth":2}""").GetProperty("nodeCount").GetInt32(), Is.GreaterThan(1),
            "the app's window is found through its Store frame");

        // Single-instance apps refuse (not_owned); multi-instance ones start a copy of their own.
        int? second = null;
        try
        {
            var again = s.Call("app.activate", param);
            second = again.GetProperty("pid").GetInt32();
            Assert.That(second, Is.Not.EqualTo(pid), "a second activation never hands back the first copy");
            s.Call("app.close", $$"""{"appId":"{{again.GetProperty("appId").GetString()}}"}""");
            Assert.That(Exits(second.Value, 10_000), Is.True, "close ends the second copy");
        }
        catch (RpcErrorException e) when (e.Kind == "not_owned")
        {
            // a single-instance package: the running copy is not taken
        }
        Assert.That(Exits(pid, 0), Is.False, "closing the second copy leaves the first one open");

        s.Call("app.close", $$"""{"appId":"{{appId}}"}""");
        Assert.That(Exits(pid, 10_000), Is.True);
    }
}
