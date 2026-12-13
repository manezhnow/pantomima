using System.Text.Json;
using Pantomima.Testkit;

namespace Pantomima.Platform.MacOS.Contract;

/// Keyboard input of the macOS adapter on the AppKit scene's faults screen, through the driver
/// (rules 16 and 17 of ADR 0006). The scene's input log records every key event before the control
/// sees it: `key-down kc:0x00 mods:meta`, `text ф`.
[TestFixture]
[Category("e2e")]
[NonParallelizable]
public sealed class KeyboardTests
{
    private ProcessSession? _session;
    private ProcessSession _s => _session!;
    private string _app = "";

    [SetUp]
    public void Open() => _session = new ProcessSession(E2E.Driver);

    /// The input source is system-wide on macOS: put US back for the tests after this one.
    [TearDown]
    public void Close()
    {
        if (_session is null) return; // ignored off macOS
        try
        {
            if (_app.Length > 0)
            {
                _s.Call("app.close", $$"""{"appId":"{{_app}}"}""");
                Launch("com.apple.keylayout.US");
                _s.Call("app.close", $$"""{"appId":"{{_app}}"}""");
            }
        }
        finally
        {
            _session.Dispose();
            _session = null;
            _app = "";
        }
    }

    private void Launch(string layout)
    {
        var scene = JsonSerializer.Serialize(E2E.Scene);
        _app = _s.Call("app.launch", $$$"""{"path":{{{scene}}},"args":["--screen","faults","--slow-ms","20","--layout","{{{layout}}}"]}""")
            .GetProperty("appId").GetString()!;
        Call("locator.click", """ "selector":{"testId":"switch-layout"} """);
        Call("locator.expect", $$$""" "selector":{"testId":"status"},"condition":"text","expected":"Layout: {{{layout}}}" """);
        Call("locator.click", """ "selector":{"testId":"clear-log"} """);
    }

    private JsonElement Call(string method, string rest) => _s.Call(method, $$$"""{"appId":"{{{_app}}}",{{{rest}}}}""");

    private void Type(string text) =>
        Call("locator.type", $$$""" "selector":{"testId":"input-target"},"text":{{{JsonSerializer.Serialize(text)}}} """);

    private void Expect(string text) =>
        Call("locator.expect", $$$""" "selector":{"testId":"input-target"},"condition":"text","expected":{{{JsonSerializer.Serialize(text)}}} """);

    private string[] Log()
    {
        var tree = _s.Call("snapshot", $$"""{"appId":"{{_app}}","props":["testId","value"]}""").GetProperty("tree");
        return Find(tree, "input-log") is { } n && n.TryGetProperty("value", out var v) ? (v.GetString() ?? "").Split('\n') : [];
    }

    private static JsonElement? Find(JsonElement node, string testId)
    {
        if (node.TryGetProperty("testId", out var t) && t.GetString() == testId) return node;
        if (!node.TryGetProperty("children", out var children)) return null;
        foreach (var c in children.EnumerateArray())
            if (Find(c, testId) is { } hit) return hit;
        return null;
    }

    // Russian: Cyrillic through the layout's own keys, Latin as Unicode. French (AZERTY): digits need
    // Shift, and the A and Q keys trade places, so Mod+A must go to key code 0x0C, not 0x00.
    [TestCase("com.apple.keylayout.Russian", "привет, мир! abc", "ёжик 42", "kc:0x00")]
    [TestCase("com.apple.keylayout.French", "azerty qwerty 123", "wq 2!", "kc:0x0C")]
    [Fact("mac.input.layout")]
    [Fact("mac.input.ascii-capable-layout")]
    [Fact("mac.input.tis-any-thread")]
    public void Chords_and_text_do_not_depend_on_the_layout(string layout, string first, string second, string keyA)
    {
        Launch(layout);
        Type(first);
        Expect(first);

        Call("locator.press", """ "selector":{"testId":"input-target"},"key":"Mod+A" """);
        Call("keyboard.type", $$$""" "text":{{{JsonSerializer.Serialize(second)}}} """);
        Expect(second);

        var log = Log();
        Assert.Multiple(() =>
        {
            Assert.That(log, Does.Contain($"key-down {keyA} mods:meta"), "Command+A arrived as the key labelled A with Command");
            Assert.That(log.Where(l => l.StartsWith("text ", StringComparison.Ordinal) && l.Contains("mods", StringComparison.Ordinal)), Is.Empty);
        });
    }

    /// Fact mac.input.event-flags: a chord's modifiers end with it. Fact mac.input.event-processed:
    /// 200 characters without a fixed pause arrive whole and in order.
    [Test]
    [Fact("mac.input.event-flags")]
    [Fact("mac.input.event-processed")]
    public void Keys_arrive_in_order_and_modifiers_do_not_stick()
    {
        Launch("com.apple.keylayout.US");
        var text = string.Concat(Enumerable.Range(0, 20).Select(i => $"line {i:D2}. ")); // 200 characters
        Type(text);
        Expect(text);

        Call("locator.press", """ "selector":{"testId":"input-target"},"key":"Meta+A" """);
        Call("locator.press", """ "selector":{"testId":"input-target"},"key":"Escape" """);
        var log = Log();
        Assert.Multiple(() =>
        {
            Assert.That(log, Does.Contain("key-down kc:0x00 mods:meta"));
            Assert.That(log, Does.Contain("key-down kc:0x35"), "Escape without Command");
            Assert.That(log, Has.None.Matches("key-down kc:0x35 mods"), "no modifier left over from the chord");
        });
    }
}
