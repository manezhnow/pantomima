using Pantomima.Testkit;

namespace Pantomima.Rpc.Tests;

/// Rule 18 through every ring on FakeProcesses: the driver closes only what it started, recognises it
/// by identity and start time, and never takes an app the user opened.
public sealed class OwnershipTests
{
    private FakeClock _clock = null!;
    private ScenePlatform _scene = null!;
    private DriverSession _s = null!;

    [SetUp]
    public void Open()
    {
        _clock = new FakeClock();
        _scene = new ScenePlatform(_clock);
        _s = InProcessSession.OnScene(_scene, _clock);
    }

    [TearDown]
    public void Close() => _s.Dispose();

    private FakeProcesses Processes => _scene.Processes;

    private (string AppId, int Pid) Launch(string method = "app.launch", string param = $$"""{"path":"{{ScenePlatform.ScenePath}}"}""")
    {
        var r = _s.Call(method, param);
        return (r.GetProperty("appId").GetString()!, r.GetProperty("pid").GetInt32());
    }

    [Test]
    public void Close_ends_the_launched_copy_and_not_the_users_copy_of_the_same_app()
    {
        var users = Processes.OpenAsUser(ScenePlatform.ScenePath);
        var (app, ours) = Launch();
        _s.Call("app.close", $$"""{"appId":"{{app}}"}""");
        Assert.Multiple(() =>
        {
            Assert.That(Processes.IsRunning(ours), Is.False, "the launched copy is closed");
            Assert.That(Processes.IsRunning(users), Is.True, "the user's copy, same name and path, is not");
        });
    }

    [Test]
    public void Ending_the_session_closes_launched_apps_but_never_attached_ones()
    {
        var users = Processes.OpenAsUser(ScenePlatform.ScenePath);
        _s.Call("app.attach", $$"""{"pid":{{users}}}""");
        var (_, ours) = Launch();
        _s.Dispose();
        Assert.Multiple(() =>
        {
            Assert.That(Processes.IsRunning(ours), Is.False);
            Assert.That(Processes.IsRunning(users), Is.True);
        });
    }

    [Test]
    public void An_attached_app_cannot_be_closed()
    {
        var users = Processes.OpenAsUser(ScenePlatform.ScenePath);
        var app = _s.Call("app.attach", $$"""{"pid":{{users}}}""").GetProperty("appId").GetString();
        var e = Assert.Throws<RpcErrorException>(() => _s.Call("app.close", $$"""{"appId":"{{app}}"}"""));
        Assert.Multiple(() =>
        {
            Assert.That(e!.Kind, Is.EqualTo("not_owned"));
            Assert.That(Processes.IsRunning(users), Is.True);
        });
    }

    [Test]
    public void A_reused_pid_is_not_the_launched_app()
    {
        Processes.ReusePids = true;
        var (app, ours) = Launch();
        Processes.Exit(ours); // the app crashed...
        var users = Processes.OpenAsUser(ScenePlatform.ScenePath); // ...and the user's next process got its pid
        Assert.That(users, Is.EqualTo(ours), "precondition: the pid was reused");

        Assert.Throws<RpcErrorException>(() => _s.Call("snapshot", $$"""{"appId":"{{app}}"}"""), "the launched app is gone, whoever has its pid now");
        _s.Call("app.close", $$"""{"appId":"{{app}}"}""");
        _s.Dispose();
        Assert.That(Processes.IsRunning(users), Is.True, "close and shutdown leave the process that reused the pid alone");
    }

    [Test]
    public void Activate_starts_a_new_copy_and_close_ends_it()
    {
        var (app, pid) = Launch("app.activate", $$"""{"aumid":"{{ScenePlatform.SceneAumid}}"}""");
        Assert.That(Processes.IsRunning(pid), Is.True);
        _s.Call("app.close", $$"""{"appId":"{{app}}"}""");
        Assert.That(Processes.IsRunning(pid), Is.False);
    }

    [Test]
    public void Activate_never_takes_the_copy_the_user_has_open()
    {
        var users = Processes.OpenAsUser(ScenePlatform.SceneAumid);
        var e = Assert.Throws<RpcErrorException>(() => Launch("app.activate", $$"""{"aumid":"{{ScenePlatform.SceneAumid}}"}"""));
        Assert.That(e!.Kind, Is.EqualTo("not_owned"));
        Assert.That(e.Message, Does.Contain("already running"));
        _s.Dispose();
        Assert.That(Processes.IsRunning(users), Is.True, "not closed at shutdown either: it was never ours");
    }

    [Test]
    public void An_unknown_aumid_is_app_not_found()
    {
        var e = Assert.Throws<RpcErrorException>(() => Launch("app.activate", """{"aumid":"Nobody_x!App"}"""));
        Assert.That(e!.Kind, Is.EqualTo("app_not_found"));
    }

    [Test]
    public void A_launch_stub_that_hands_over_is_not_followed_to_the_app_it_started()
    {
        var e = Assert.Throws<RpcErrorException>(() => Launch(param: $$"""{"path":"{{ScenePlatform.StubPath}}"}"""));
        Assert.That(e!.Message, Does.Contain("exited before it showed a window"));
        var handedOver = Processes.Running.Single();
        _s.Dispose();
        Assert.That(Processes.IsRunning(handedOver), Is.True, "the driver did not start it, so it does not close it");
    }

    [Test]
    public void An_app_that_ignores_close_is_killed_after_the_grace()
    {
        var (app, ours) = Launch();
        Processes.IgnoreClose(ours);
        _s.Call("app.close", $$"""{"appId":"{{app}}","timeoutMs":500}""");
        Assert.That(Processes.IsRunning(ours), Is.False);
    }
}

/// Rule 7 for app.activate: without packaged apps it is absent from hello and refused before any wait.
public sealed class PackagedAppsCapabilityTests
{
    [Test]
    public void A_platform_without_packaged_apps_does_not_declare_activate_and_refuses_it_at_once()
    {
        var clock = new FakeClock();
        using var s = InProcessSession.OnScene(clock, packaged: false);
        var caps = s.Call("hello").GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ToList();
        Assert.That(caps, Does.Not.Contain("app.activate"));
        var before = clock.Now;
        var e = Assert.Throws<RpcErrorException>(() => s.Call("app.activate", $$"""{"aumid":"{{ScenePlatform.SceneAumid}}"}"""));
        Assert.Multiple(() =>
        {
            Assert.That(e!.Kind, Is.EqualTo("unsupported"));
            Assert.That(clock.Now, Is.EqualTo(before), "refused before any waiting");
        });
    }

    [Test]
    public void A_platform_with_packaged_apps_declares_activate()
    {
        using var s = InProcessSession.OnScene(new FakeClock());
        var caps = s.Call("hello").GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ToList();
        Assert.That(caps, Does.Contain("app.activate"));
    }
}
