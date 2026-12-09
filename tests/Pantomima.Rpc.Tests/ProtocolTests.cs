using Pantomima.Protocol;
using Pantomima.Testkit;

namespace Pantomima.Rpc.Tests;

/// The registry is the contract (ADR 0001-E) and JSON-RPC errors say what is wrong.
[Ignore("gate check")]
public sealed class ProtocolTests
{
    private DriverSession _s = null!;

    [SetUp]
    public void Open()
    {
        var clock = new FakeClock();
        _s = new InProcessSession(new ScenePlatform(clock), clock);
    }

    [TearDown]
    public void Close() => _s.Dispose();

    [Test]
    public void Every_registry_method_has_a_handler() => Assert.That(Methods.Unbound, Is.Empty);

    [Test]
    public void Every_handler_is_in_the_registry() => Assert.That(Methods.Unregistered, Is.Empty);

    [Test]
    public void Method_names_are_unique() =>
        Assert.That(Registry.Methods.Select(m => m.Name), Is.Unique);

    [Test]
    public void An_unknown_method_is_32601()
    {
        var e = Assert.Throws<RpcErrorException>(() => _s.Call("app.teleport"));
        Assert.That(e!.Code, Is.EqualTo(-32601));
    }

    [Test]
    public void A_missing_required_param_is_32602_naming_it()
    {
        var e = Assert.Throws<RpcErrorException>(() => _s.Call("app.attach", "{}"));
        Assert.Multiple(() =>
        {
            Assert.That(e!.Code, Is.EqualTo(-32602));
            Assert.That(e.Message, Does.Contain("pid"));
        });
    }

    [Test]
    public void A_mistyped_param_is_32602()
    {
        var e = Assert.Throws<RpcErrorException>(() => _s.Call("app.attach", """{"pid":"forty-two"}"""));
        Assert.That(e!.Code, Is.EqualTo(-32602));
    }

    [Test]
    public void An_unknown_role_is_32602_listing_the_roles()
    {
        var e = Assert.Throws<RpcErrorException>(() => _s.Call("locator.count", """{"appId":"a1","selector":{"role":"knob"}}"""));
        Assert.Multiple(() =>
        {
            Assert.That(e!.Code, Is.EqualTo(-32602));
            Assert.That(e.Message, Does.Contain("checkbox"));
        });
    }

    [Test]
    public void An_empty_selector_is_32602()
    {
        var e = Assert.Throws<RpcErrorException>(() => _s.Call("locator.count", """{"appId":"a1","selector":{}}"""));
        Assert.That(e!.Code, Is.EqualTo(-32602));
    }

    [Test]
    public void An_unknown_condition_is_32602()
    {
        var e = Assert.Throws<RpcErrorException>(() => _s.Call("locator.expect", """{"appId":"a1","selector":{"testId":"x"},"condition":"shiny"}"""));
        Assert.That(e!.Code, Is.EqualTo(-32602));
    }

    [Test]
    public void Bad_json_is_32700_and_a_batch_is_32600()
    {
        Assert.That(_s.Raw("{nope").GetProperty("error").GetProperty("code").GetInt32(), Is.EqualTo(-32700));
        Assert.That(_s.Raw("[]").GetProperty("error").GetProperty("code").GetInt32(), Is.EqualTo(-32600));
    }

    [Test]
    public void Hello_reports_the_driver_and_the_fake_platform()
    {
        var hello = _s.Call("hello");
        Assert.Multiple(() =>
        {
            Assert.That(hello.GetProperty("name").GetString(), Is.EqualTo("pantomima-driver"));
            Assert.That(hello.GetProperty("platform").GetString(), Is.EqualTo("fake"));
        });
    }
}
