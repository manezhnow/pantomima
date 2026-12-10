using Pantomima.Protocol;
using Pantomima.Testkit;

namespace Pantomima.Rpc.Tests;

/// The registry is the contract (ADR 0001-E) and JSON-RPC errors say what is wrong.
public sealed class ProtocolTests
{
    private DriverSession _s = null!;

    [SetUp]
    public void Open()
    {
        var clock = new FakeClock();
        _s = InProcessSession.OnScene(clock);
    }

    [TearDown]
    public void Close() => _s.Dispose();

    [Test]
    public void Every_registry_method_has_a_handler() => Assert.That(Methods.Unbound, Is.Empty);

    [Test]
    public void Every_handler_is_in_the_registry() => Assert.That(Methods.Unregistered, Is.Empty);

    [Test]
    public void A_tree_deeper_than_31_levels_round_trips()
    {
        // Each UI level is two JSON levels (node, children): System.Text.Json's default 64 stopped at 31 (cTrader is deeper).
        var node = new Pantomima.Model.Node { Ref = "e100", Role = Pantomima.Model.Role.Text };
        for (var i = 99; i >= 0; i--)
            node = new Pantomima.Model.Node { Ref = $"e{i}", Role = Pantomima.Model.Role.Group, Children = [node] };
        var json = System.Text.Json.JsonSerializer.Serialize(new Pantomima.Model.SnapshotResult(node, 101, 1), ProtocolJson.Default.SnapshotResult);
        var back = System.Text.Json.JsonSerializer.Deserialize(json, ProtocolJson.Default.SnapshotResult)!;
        // Every reader of a reply line (the client's Connection, RpcConnection) parses it as a document first.
        using (var line = System.Text.Json.JsonDocument.Parse($"{{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{json}}}", ProtocolJson.Document))
            Assert.That(line.RootElement.GetProperty("result").GetProperty("nodeCount").GetInt32(), Is.EqualTo(101));
        var depth = 0;
        for (var n = back.Tree; n.Children.Count > 0; n = n.Children[0]) depth++;
        Assert.That(depth, Is.EqualTo(100));
    }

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

/// Rule 7: a capability the platform does not offer is absent from hello and fails at once.
public sealed class CapabilityTests
{
    [Test]
    public void A_platform_without_capture_does_not_declare_screenshots_and_refuses_them_at_once()
    {
        var clock = new FakeClock();
        using var s = InProcessSession.OnScene(clock, capture: false);
        var caps = s.Call("hello").GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ToList();
        Assert.That(caps, Does.Not.Contain("window.screenshot"));
        var app = s.Call("app.launch", $$$"""{"path":"{{{ScenePlatform.ScenePath}}}"}""").GetProperty("appId").GetString();
        var before = clock.Now;
        var e = Assert.Throws<RpcErrorException>(() => s.Call("window.screenshot", $$$"""{"appId":"{{{app}}}"}"""));
        Assert.Multiple(() =>
        {
            Assert.That(e!.Kind, Is.EqualTo("unsupported"));
            Assert.That(clock.Now, Is.EqualTo(before), "refused before any waiting");
        });
    }

    [Test]
    public void A_platform_without_a_keyboard_does_not_declare_keys_and_refuses_them_at_once()
    {
        var clock = new FakeClock();
        using var s = InProcessSession.OnScene(clock, keyboard: false);
        var caps = s.Call("hello").GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ToList();
        Assert.That(caps, Has.None.AnyOf("locator.press", "locator.type", "keyboard.press", "keyboard.type"));
        Assert.That(caps, Does.Contain("locator.focus"), "focus is a semantic action, not keyboard input");
        var app = s.Call("app.launch", $$$"""{"path":"{{{ScenePlatform.ScenePath}}}"}""").GetProperty("appId").GetString();
        var before = clock.Now;
        foreach (var call in new[]
                 {
                     ("locator.press", $$$"""{"appId":"{{{app}}}","selector":{"testId":"editor"},"key":"Enter"}"""),
                     ("locator.type", $$$"""{"appId":"{{{app}}}","selector":{"testId":"editor"},"text":"x"}"""),
                     ("keyboard.press", $$$"""{"appId":"{{{app}}}","key":"Enter"}"""),
                     ("keyboard.type", $$$"""{"appId":"{{{app}}}","text":"x"}"""),
                 })
        {
            var e = Assert.Throws<RpcErrorException>(() => s.Call(call.Item1, call.Item2));
            Assert.That(e!.Kind, Is.EqualTo("unsupported"), call.Item1);
        }
        Assert.That(clock.Now, Is.EqualTo(before), "refused before any waiting");
    }

    [Test]
    public void Every_declared_capability_is_a_registry_method_or_feature()
    {
        var clock = new FakeClock();
        using var s = InProcessSession.OnScene(clock);
        var caps = s.Call("hello").GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()!).ToList();
        Assert.That(caps, Is.SubsetOf(Registry.Methods.Select(m => m.Name).Concat(Registry.Features)));
        Assert.That(caps, Does.Contain("window.screenshot"));
        Assert.That(caps, Is.SupersetOf(new[] { "locator.press", "locator.type", "keyboard.press", "keyboard.type" }));
    }
}
