using System.Text.Json;
using Pantomima.Platform.Windows.Native;
using Pantomima.Testkit;

namespace Pantomima.Platform.Windows.Contract;

/// Rule 17 of ADR 0006 on the WPF scene's faults screen, through the NativeAOT driver: the scene
/// switches its own keyboard layout, then chords and text go through the driver. `Control+A` must
/// select all (virtual key A, logged as `vk:0x41`) although that key types "ф" on the Russian layout,
/// and text must arrive as typed, whether the layout has its characters or they go as Unicode.
[TestFixture]
[Category("e2e")]
[NonParallelizable]
[Fact("win.input.layout")]
[Fact("win.input.foreground-lock")]
public sealed class KeyboardLayoutTests
{
    private ProcessSession _s = null!;

    private HashSet<IntPtr> _layoutsBefore = [];

    [SetUp]
    public void Open()
    {
        _layoutsBefore = Layouts();
        _s = new ProcessSession(E2E.Driver);
    }

    /// Leaves the desktop's input languages as they were: a layout the scene loaded stays loaded in the
    /// session otherwise, in every process that starts after it, the later tests' included.
    [TearDown]
    public void Close()
    {
        _s.Dispose();
        foreach (var hkl in Layouts().Except(_layoutsBefore)) User32.UnloadKeyboardLayout(hkl);
    }

    private static HashSet<IntPtr> Layouts() => User32.KeyboardLayouts().ToHashSet();

    private JsonElement Call(string method, string app, string rest) => _s.Call(method, $$$"""{"appId":"{{{app}}}",{{{rest}}}}""");

    private string Value(string app, string testId)
    {
        var tree = _s.Call("snapshot", $$$"""{"appId":"{{{app}}}","props":["testId","value"]}""").GetProperty("tree");
        return Find(tree, testId) is { } n && n.TryGetProperty("value", out var v) ? v.GetString() ?? "" : "";
    }

    private static JsonElement? Find(JsonElement node, string testId)
    {
        if (node.TryGetProperty("testId", out var t) && t.GetString() == testId) return node;
        if (!node.TryGetProperty("children", out var children)) return null;
        foreach (var c in children.EnumerateArray())
            if (Find(c, testId) is { } hit) return hit;
        return null;
    }

    /// An app whose UI thread is busy on key-downs (GC, JIT on the first Unicode character, a slow
    /// handler) still gets the text as typed: characters that the layout lacks go as VK_PACKET, and
    /// the next one is not sent before the app has taken the previous one (fact win.input.packet-order).
    [Test]
    [Fact("win.input.packet-order")]
    public void Text_arrives_as_typed_when_the_app_is_slow_to_take_keys()
    {
        var scene = JsonSerializer.Serialize(E2E.Scene);
        var app = _s.Call("app.launch", $$$"""{"path":{{{scene}}},"args":["--screen","faults","--layout","ru","--key-delay-ms","40"]}""")
            .GetProperty("appId").GetString()!;
        Call("locator.click", app, """ "selector":{"testId":"switch-layout"} """);
        Call("locator.expect", app, """ "selector":{"testId":"status"},"condition":"text","expected":"Layout: 00000419" """);
        Call("locator.click", app, """ "selector":{"testId":"clear-log"} """);

        const string text = "мир! abc xyz";
        Call("locator.type", app, $$$""" "selector":{"testId":"input-target"},"text":{{{JsonSerializer.Serialize(text)}}} """);
        var got = Value(app, "input-target");
        for (var waited = 0; got != text && waited < 3000; waited += 100)
        {
            Thread.Sleep(100); // pacing: the scene takes 40 ms per key-down
            got = Value(app, "input-target");
        }
        Assert.That(got, Is.EqualTo(text), () => "input log:\n" + Value(app, "input-log"));
    }

    // Russian: Cyrillic through the layout's own keys, Latin as Unicode. French (AZERTY): digits need
    // Shift, and the A and Q keys trade places.
    [TestCase("ru", "00000419", "привет, мир! abc", "ёжик 42")]
    [TestCase("fr", "0000040C", "azerty qwerty 123", "wq 2!")]
    public void Chords_and_text_do_not_depend_on_the_layout(string layout, string klid, string first, string second)
    {
        var scene = JsonSerializer.Serialize(E2E.Scene);
        var app = _s.Call("app.launch", $$$"""{"path":{{{scene}}},"args":["--screen","faults","--layout","{{{layout}}}"]}""")
            .GetProperty("appId").GetString()!;
        Call("locator.click", app, """ "selector":{"testId":"switch-layout"} """);
        Call("locator.expect", app, $$$""" "selector":{"testId":"status"},"condition":"text","expected":"Layout: {{{klid}}}" """);
        Call("locator.click", app, """ "selector":{"testId":"clear-log"} """);

        Call("locator.type", app, $$$""" "selector":{"testId":"input-target"},"text":{{{JsonSerializer.Serialize(first)}}} """);
        Call("locator.expect", app, $$$""" "selector":{"testId":"input-target"},"condition":"text","expected":{{{JsonSerializer.Serialize(first)}}} """);

        Call("locator.press", app, """ "selector":{"testId":"input-target"},"key":"Mod+A" """);
        Call("keyboard.type", app, $$$""" "text":{{{JsonSerializer.Serialize(second)}}} """);
        Call("locator.expect", app, $$$""" "selector":{"testId":"input-target"},"condition":"text","expected":{{{JsonSerializer.Serialize(second)}}} """);

        var log = Value(app, "input-log").Split('\n');
        Assert.Multiple(() =>
        {
            Assert.That(log, Does.Contain("key-down vk:0x41 mods:ctrl"), "Control+A arrived as the A key with Control");
            Assert.That(log, Has.None.EqualTo("text ф"), "the chord typed no text");
        });
    }
}
