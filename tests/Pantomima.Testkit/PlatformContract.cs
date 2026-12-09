using System.Text.Json;

namespace Pantomima.Testkit;

/// The contract every platform keeps on the scene's `form` screen (fixtures/scene), checked through
/// the wire protocol. A platform's suite inherits this class and says how to open a session and how
/// to launch the scene; the same tests then run on the fake, on WPF (Windows) and on AppKit (macOS).
public abstract class PlatformContract
{
    /// A fresh session per test.
    protected abstract DriverSession Open();

    /// `app.launch` params that start the scene's form screen.
    protected abstract string LaunchSceneParams { get; }

    /// The `platform` field `hello` must report.
    protected abstract string ExpectedPlatform { get; }

    private DriverSession _s = null!;

    [SetUp]
    public void OpenSession() => _s = Open();

    [TearDown]
    public void CloseSession() => _s.Dispose();

    private string Launch() => _s.Call("app.launch", LaunchSceneParams).GetProperty("appId").GetString()!;

    private string Status(string app) =>
        Find(_s.Call("snapshot", $$$"""{"appId":"{{{app}}}"}""").GetProperty("tree"), "status") is { } n && n.TryGetProperty("name", out var name)
            ? name.GetString()! : "";

    private static JsonElement? Find(JsonElement node, string testId)
    {
        if (node.TryGetProperty("testId", out var t) && t.GetString() == testId) return node;
        if (!node.TryGetProperty("children", out var children)) return null;
        foreach (var c in children.EnumerateArray())
            if (Find(c, testId) is { } hit) return hit;
        return null;
    }

    [Test]
    public void Hello_reports_the_platform_and_the_methods_of_the_skeleton()
    {
        var hello = _s.Call("hello");
        Assert.That(hello.GetProperty("platform").GetString(), Is.EqualTo(ExpectedPlatform));
        var caps = hello.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ToList();
        Assert.That(caps, Is.SupersetOf(new[] { "app.launch", "snapshot", "locator.count", "locator.click", "locator.fill", "locator.expect" }));
    }

    [Test]
    public void Snapshot_shows_every_element_of_the_form_screen()
    {
        var tree = _s.Call("snapshot", $$$"""{"appId":"{{{Launch()}}}"}""").GetProperty("tree");
        foreach (var id in new[] { "editor", "save", "cancel", "publish", "wrap", "size", "volume", "status" })
            Assert.That(Find(tree, id), Is.Not.Null, $"testId {id}");
    }

    [Test]
    public void Count_by_role_finds_the_three_buttons()
    {
        var app = Launch();
        var count = _s.Call("locator.count", $$$"""{"appId":"{{{app}}}","selector":{"role":"button"}}""").GetProperty("count").GetInt32();
        Assert.That(count, Is.EqualTo(3));
    }

    [Test]
    public void Fill_then_click_save_writes_the_text_to_the_status()
    {
        var app = Launch();
        _s.Call("locator.fill", $$$"""{"appId":"{{{app}}}","selector":{"testId":"editor"},"value":"hello"}""");
        _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"save"}}""");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":"Saved: hello"}""");
        Assert.That(Status(app), Is.EqualTo("Saved: hello"));
    }

    [Test]
    public void Click_waits_until_publish_is_enabled()
    {
        var app = Launch();
        _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"role":"button","name":"Publish"},"timeoutMs":5000}""");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":"Published"}""");
    }

    [Test]
    public void Click_on_a_checkbox_is_confirmed_by_a_re_read()
    {
        var app = Launch();
        var r = _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"wrap"}}""");
        Assert.That(r.GetProperty("effect").GetString(), Is.EqualTo("confirmed"));
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":"Word wrap: on"}""");
    }

    [Test]
    public void Click_on_a_disabled_button_times_out_with_what_it_saw()
    {
        var app = Launch();
        var e = Assert.Throws<RpcErrorException>(() => _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"cancel"},"timeoutMs":300}"""));
        Assert.That(e!.Kind, Is.EqualTo("timeout"));
    }

    [Test]
    public void Launch_of_a_missing_app_is_app_not_found()
    {
        var e = Assert.Throws<RpcErrorException>(() => _s.Call("app.launch", """{"path":"/no/such/pantomima-app"}"""));
        Assert.That(e!.Kind, Is.EqualTo("app_not_found"));
    }

    [Test]
    public void A_closed_app_is_gone()
    {
        var app = Launch();
        _s.Call("app.close", $$$"""{"appId":"{{{app}}}"}""");
        var e = Assert.Throws<RpcErrorException>(() => _s.Call("locator.count", $$$"""{"appId":"{{{app}}}","selector":{"testId":"save"}}"""));
        Assert.That(e!.Kind, Is.EqualTo("app_not_found"));
    }
}
