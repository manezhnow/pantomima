using System.Text.Json;

namespace Pantomima.Testkit;

/// The contract every platform keeps on the scene's `form` screen (fixtures/scene), checked through
/// the wire protocol. A platform's suite inherits this class and says how to open a session and how
/// to launch the scene; the same tests then run on the fake, on WPF (Windows) and on AppKit (macOS).
public abstract class PlatformContract
{
    /// A fresh session per test.
    protected abstract DriverSession Open();

    /// `app.launch` params that start one screen of the scene (`form`, `rows`, `faults`).
    protected abstract string LaunchParams(string screen);

    /// `app.launch` params that start the scene's form screen.
    protected string LaunchSceneParams => LaunchParams("form");

    /// The `platform` field `hello` must report.
    protected abstract string ExpectedPlatform { get; }

    private DriverSession _s = null!;

    [SetUp]
    public void OpenSession() => _s = Open();

    [TearDown]
    public void CloseSession() => _s.Dispose();

    /// Screens of scene.json this platform's scene does not implement yet, with why: tests on them are
    /// ignored with that reason, so the gap shows in every run instead of as a red launch failure.
    protected virtual IReadOnlyDictionary<string, string> MissingScreens { get; } = new Dictionary<string, string>();

    /// Why this platform cannot find a row of a virtualized table that is not realized (IItemLookup),
    /// or null when it can.
    protected virtual string? NoItemLookup => null;

    private string Launch(string screen = "form")
    {
        if (MissingScreens.TryGetValue(screen, out var why)) Assert.Ignore($"screen '{screen}' is not in this platform's scene: {why}");
        return _s.Call("app.launch", LaunchParams(screen)).GetProperty("appId").GetString()!;
    }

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

    /// Rule 22 of ADR 0006: semantic actions do not steal focus. Two copies of the scene: the driven one
    /// is launched first and the cover copy last, so the driven copy is not in front. Whatever is in
    /// front then (the cover copy, or another window when the OS's foreground lock keeps the new copy
    /// behind) must still be in front after each fill, click and toggle, and the cursor must not move.
    [Test]
    public void Actions_on_a_background_app_keep_the_foreground_and_the_cursor()
    {
        var launched = _s.Call("app.launch", LaunchSceneParams);
        var driven = launched.GetProperty("appId").GetString()!;
        var drivenPid = launched.GetProperty("pid").GetInt32();
        _ = Launch(); // the cover copy
        var before = NotInFront(drivenPid);

        void Check(string action)
        {
            var now = _s.Call("system.foreground");
            Assert.Multiple(() =>
            {
                Assert.That(now.GetProperty("pid").GetInt32(), Is.EqualTo(before.Pid), $"the foreground moved after {action}");
                Assert.That((now.GetProperty("cursorX").GetInt32(), now.GetProperty("cursorY").GetInt32()), Is.EqualTo((before.X, before.Y)),
                    $"the cursor moved after {action}");
            });
        }

        _s.Call("locator.fill", $$$"""{"appId":"{{{driven}}}","selector":{"testId":"editor"},"value":"background"}""");
        Check("fill");
        _s.Call("locator.click", $$$"""{"appId":"{{{driven}}}","selector":{"testId":"save"}}""");
        Check("click");
        _s.Call("locator.click", $$$"""{"appId":"{{{driven}}}","selector":{"testId":"wrap"}}""");
        Check("toggle");
        _s.Call("locator.expect", $$$"""{"appId":"{{{driven}}}","selector":{"testId":"status"},"condition":"text","expected":"Word wrap: on"}""");
    }

    /// The foreground once the driven app is not in it; inconclusive when it stays in front, because
    /// then a steal cannot be told from no steal.
    private (int Pid, int X, int Y) NotInFront(int drivenPid)
    {
        for (var i = 0; i < 50; i++)
        {
            var f = _s.Call("system.foreground");
            var pid = f.GetProperty("pid").GetInt32();
            if (pid != drivenPid && pid != 0) return (pid, f.GetProperty("cursorX").GetInt32(), f.GetProperty("cursorY").GetInt32());
            Thread.Sleep(100);
        }
        Assert.Inconclusive($"the driven app (pid {drivenPid}) stayed in front");
        return default;
    }

    // --- focus and keys (rules 7, 16 and 17) ----------------------------------------------------------

    private string Editor(string app) =>
        Find(_s.Call("snapshot", $$$"""{"appId":"{{{app}}}","props":["testId","value"]}""").GetProperty("tree"), "editor") is { } n
        && n.TryGetProperty("value", out var v) ? v.GetString()! : "";

    /// Rule 7 inside the contract: a platform without the keyboard does not declare its methods and
    /// refuses them at once; one with it runs the keyboard tests below.
    private bool KeyboardOrUnsupported(string app)
    {
        var caps = _s.Call("hello").GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ToList();
        if (caps.Contains("keyboard.type")) return true;
        var e = Assert.Throws<RpcErrorException>(() => _s.Call("keyboard.type", $$$"""{"appId":"{{{app}}}","text":"x"}"""));
        Assert.That(e!.Kind, Is.EqualTo("unsupported"));
        return false;
    }

    [Test]
    public void Focus_is_confirmed_by_a_re_read()
    {
        var app = Launch();
        var r = _s.Call("locator.focus", $$$"""{"appId":"{{{app}}}","selector":{"testId":"editor"}}""");
        Assert.That(r.GetProperty("route").GetString(), Is.EqualTo("focus"));
        var editor = Find(_s.Call("snapshot", $$$"""{"appId":"{{{app}}}","props":["testId","focused"]}""").GetProperty("tree"), "editor");
        Assert.That(editor!.Value.GetProperty("focused").GetBoolean(), Is.True);
    }

    [Test]
    public void Keys_reach_the_focused_editor_and_Mod_A_selects_all()
    {
        var app = Launch();
        if (!KeyboardOrUnsupported(app)) return;
        _s.Call("locator.type", $$$"""{"appId":"{{{app}}}","selector":{"testId":"editor"},"text":"hello"}""");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"editor"},"condition":"text","expected":"hello"}""");
        var r = _s.Call("locator.press", $$$"""{"appId":"{{{app}}}","selector":{"testId":"editor"},"key":"Mod+A"}""");
        Assert.That(r.GetProperty("route").GetString(), Is.EqualTo("keys"));
        _s.Call("keyboard.type", $$$"""{"appId":"{{{app}}}","text":"bye"}""");
        _s.Call("keyboard.press", $$$"""{"appId":"{{{app}}}","key":"Backspace"}""");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"editor"},"condition":"text","expected":"by"}""");
        _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"save"}}""");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":"Saved: by"}""");
    }

    /// Rule 16: keys to an app that does not have the keyboard focus are refused, and nothing is typed.
    [Test]
    public void Keys_to_an_app_without_the_focus_are_refused()
    {
        var launched = _s.Call("app.launch", LaunchSceneParams);
        var driven = launched.GetProperty("appId").GetString()!;
        if (!KeyboardOrUnsupported(driven)) return;
        _ = Launch(); // the cover copy
        NotInFront(launched.GetProperty("pid").GetInt32());
        var e = Assert.Throws<RpcErrorException>(() => _s.Call("keyboard.type", $$$"""{"appId":"{{{driven}}}","text":"stray"}"""));
        Assert.Multiple(() =>
        {
            Assert.That(e!.Kind, Is.EqualTo("not_focused"));
            Assert.That(Editor(driven), Is.Empty, "no key reached the app");
        });
    }

    /// Rule 17: a chord names keys by their Latin label; a character of a layout is not a key name.
    [TestCase("ф")]
    [TestCase("Mod+ф")]
    [TestCase("Control+")]
    [TestCase("Hyper+A")]
    public void A_key_that_is_not_a_key_name_is_invalid_params(string key)
    {
        var app = Launch();
        if (!KeyboardOrUnsupported(app)) return;
        var e = Assert.Throws<RpcErrorException>(() =>
            _s.Call("keyboard.press", $$$"""{"appId":"{{{app}}}","key":{{{JsonSerializer.Serialize(key)}}}}"""));
        Assert.That(e!.Code, Is.EqualTo(-32602));
    }

    /// Probe: a combobox's option is its selection, not its name (the name is its label).
    [Test]
    public void Expect_text_of_a_combobox_is_its_selected_option()
    {
        var app = Launch();
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"size"},"condition":"text","expected":"Small","timeoutMs":5000}""");
        var e = Assert.Throws<RpcErrorException>(() =>
            _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"size"},"condition":"text","expected":"Large","timeoutMs":300}"""));
        Assert.That(e!.Kind, Is.EqualTo("timeout"));
    }

    /// Probe: a text box's content through its text pattern, the same text fill set.
    [Test]
    public void Expect_text_of_a_text_box_is_its_content()
    {
        var app = Launch();
        _s.Call("locator.fill", $$$"""{"appId":"{{{app}}}","selector":{"testId":"editor"},"value":"probe me"}""");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"editor"},"condition":"text","expected":"probe me","timeoutMs":3000}""");
    }

    // --- rows: a virtualized table of 10 000 rows ------------------------------------------------

    private static IEnumerable<JsonElement> Nodes(JsonElement node)
    {
        yield return node;
        if (!node.TryGetProperty("children", out var children)) yield break;
        foreach (var c in children.EnumerateArray())
            foreach (var n in Nodes(c))
                yield return n;
    }

    private static string? Str(JsonElement n, string p) => n.TryGetProperty(p, out var v) ? v.GetString() : null;

    private static bool Flag(JsonElement n, string p) => n.TryGetProperty(p, out var v) && v.GetBoolean();

    [Test]
    public void Count_finds_a_visible_row_by_role_and_name()
    {
        var app = Launch("rows");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"rows"},"condition":"visible","timeoutMs":5000}""");
        var count = _s.Call("locator.count", $$$"""{"appId":"{{{app}}}","selector":{"role":"row","name":"Row 00001"}}""").GetProperty("count").GetInt32();
        Assert.That(count, Is.EqualTo(1));
        var status = _s.Call("locator.count", $$$"""{"appId":"{{{app}}}","selector":{"testId":"rows-status","text":"10000"}}""").GetProperty("count").GetInt32();
        Assert.That(status, Is.EqualTo(1), "text is matched by the engine on top of the OS filter");
    }

    /// ReadSpec.ContentUnread: a snapshot reads the cells of the rows on screen and leaves the cells of
    /// off-screen rows unread, marking those rows `contentUnread`.
    [Test]
    public void Snapshot_leaves_the_cells_of_off_screen_rows_unread()
    {
        var app = Launch("rows");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"rows"},"condition":"visible","timeoutMs":5000}""");
        var tree = _s.Call("snapshot", $$$"""{"appId":"{{{app}}}"}""").GetProperty("tree");
        var rows = Nodes(tree).Where(n => Str(n, "role") == "row").ToList();
        Assert.That(rows, Is.Not.Empty, "the realized rows are in the tree");
        Assert.Multiple(() =>
        {
            foreach (var row in rows)
            {
                var hasCells = row.TryGetProperty("children", out var c) && c.GetArrayLength() > 0;
                if (Flag(row, "contentUnread"))
                {
                    Assert.That(hasCells, Is.False, $"{Str(row, "name")} is contentUnread but has children");
                    Assert.That(Flag(row, "offscreen"), Is.True, $"{Str(row, "name")} is contentUnread but on screen");
                }
                else if (!Flag(row, "offscreen"))
                {
                    Assert.That(hasCells, Is.True, $"{Str(row, "name")} is on screen but its cells were not read");
                }
            }
        });
        Assert.That(rows.Any(r => Str(r, "name") == "Row 00001" && !Flag(r, "contentUnread")), Is.True, "the first row is read in full");
    }

    /// IItemLookup: `count` of rows is every row of the virtualized grid, not the realized ones
    /// (fact win.wpf.virtualized-rows).
    [Test]
    public void Count_of_rows_is_every_row_of_the_virtualized_table()
    {
        if (NoItemLookup is { } gap) Assert.Ignore(gap);
        var app = Launch("rows");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"rows"},"condition":"visible","timeoutMs":5000}""");
        var all = _s.Call("locator.count", $$$"""{"appId":"{{{app}}}","selector":{"role":"row"}}""").GetProperty("count").GetInt32();
        Assert.That(all, Is.EqualTo(10000));
    }

    /// IItemLookup with `offscreen-items`: a row that is not realized is counted by name without a scroll,
    /// a missing one is not. A platform without it says so in hello (macOS: fact
    /// mac.ax.offscreen-text-needs-view).
    [Test]
    public void Count_by_name_finds_a_row_that_is_not_realized()
    {
        if (NoItemLookup is { } gap) Assert.Ignore(gap);
        if (!HasCapability("offscreen-items")) Assert.Ignore("this platform does not declare offscreen-items: it finds rows by name only on screen");
        var app = Launch("rows");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"rows"},"condition":"visible","timeoutMs":5000}""");
        var far = _s.Call("locator.count", $$$"""{"appId":"{{{app}}}","selector":{"role":"row","name":"Row 04000"}}""").GetProperty("count").GetInt32();
        Assert.That(far, Is.EqualTo(1), "a row that is not realized is found by the container");
        var none = _s.Call("locator.count", $$$"""{"appId":"{{{app}}}","selector":{"role":"row","name":"Row 99999"}}""").GetProperty("count").GetInt32();
        Assert.That(none, Is.Zero);
    }

    /// Without `offscreen-items` (rule 7: declared is implemented), a count by name of a row off screen is
    /// refused with a hint, not answered with a wrong zero and not left to time out.
    [Test]
    public void Count_by_name_off_screen_is_refused_where_the_platform_cannot_see_it()
    {
        if (NoItemLookup is { } gap) Assert.Ignore(gap);
        if (HasCapability("offscreen-items")) Assert.Ignore("this platform declares offscreen-items");
        var app = Launch("rows");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"rows"},"condition":"visible","timeoutMs":5000}""");
        var e = Assert.Throws<RpcErrorException>(() =>
            _s.Call("locator.count", $$$"""{"appId":"{{{app}}}","selector":{"role":"row","name":"Row 04000"}}"""));
        Assert.That(e!.Kind, Is.EqualTo("not_actionable"));
        Assert.That(e.Message, Does.Contain("on screen"));
    }

    /// IItemLookup: an action on a row far below realizes it, scrolls it into view and acts on it.
    [Test]
    public void Click_on_a_row_far_below_brings_it_into_view_and_selects_it()
    {
        if (NoItemLookup is { } gap) Assert.Ignore(gap);
        var app = Launch("rows");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"rows"},"condition":"visible","timeoutMs":5000}""");
        // Without offscreen-items the action pages to the row (macOS: about 31 ms a page of 16 rows, 8.3 s to
        // Row 04000; fact mac.ax.offscreen-text-needs-view), so it gets 15 s; with it, 5 s.
        var timeoutMs = HasCapability("offscreen-items") ? 5000 : 15000;
        var r = _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"role":"row","name":"Row 04000"},"timeoutMs":{{{timeoutMs}}}}""");
        Assert.That(r.GetProperty("route").GetString(), Is.EqualTo("select"));
        Assert.That(r.GetProperty("effect").GetString(), Is.EqualTo("confirmed"));
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"role":"row","name":"Row 04000"},"condition":"visible","timeoutMs":2000}""");
    }

    // --- the pointer (IPointerInput) ---------------------------------------------------------------

    private bool HasPointer => HasCapability("pointer");

    private bool HasCapability(string name) => _s.Call("hello").GetProperty("capabilities").EnumerateArray().Any(c => c.GetString() == name);

    /// Rule 7: a platform without pointer input refuses `via: pointer` at once, before any waiting.
    [Test]
    public void Pointer_click_is_refused_at_once_without_pointer_input()
    {
        if (HasPointer) Assert.Ignore("this platform has pointer input; its pointer tests cover rule 7");
        var app = Launch();
        var e = Assert.Throws<RpcErrorException>(() => _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"save"},"via":"pointer","timeoutMs":60000}"""));
        Assert.That(e!.Kind, Is.EqualTo("unsupported"));
    }

    /// No semantic route (a text): the engine falls back to a pointer click at the centre of the bounds.
    [Test]
    public void Click_without_a_semantic_route_falls_back_to_the_pointer()
    {
        var app = Launch();
        if (!HasPointer)
        {
            var e = Assert.Throws<RpcErrorException>(() => _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"}}"""));
            Assert.That(e!.Kind, Is.EqualTo("no_semantic_route"));
            return;
        }
        var r = _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"timeoutMs":5000}""");
        Assert.That(r.GetProperty("route").GetString(), Is.EqualTo("pointer"));
        Assert.That(r.GetProperty("effect").GetString(), Is.EqualTo("unverified"), "a pointer click has no proof");
    }

    /// Rule 15, `within`: the search runs inside the one on-screen parent; two parents on screen is
    /// strict at once, naming the parent and its candidates.
    [Test]
    public void Within_scopes_the_search_and_two_parents_are_strict()
    {
        var form = Launch();
        var r = _s.Call("locator.click", $$$"""{"appId":"{{{form}}}","selector":{"testId":"save","within":{"role":"window"}},"via":"semantic","timeoutMs":5000}""");
        Assert.That(r.GetProperty("route").GetString(), Is.AnyOf("invoke", "press"), "a button's own activation (UIA Invoke, AXPress)");
        _s.Call("locator.expect", $$$"""{"appId":"{{{form}}}","selector":{"testId":"status"},"condition":"text","expected":"Saved: ","timeoutMs":3000}""");
        var count = _s.Call("locator.count", $$$$"""{"appId":"{{{{form}}}}","selector":{"role":"button","within":{"role":"window"}}}""");
        Assert.That(count.GetProperty("count").GetInt32(), Is.EqualTo(3));

        var effects = Launch("effects");
        var picked = _s.Call("locator.click", $$$"""{"appId":"{{{effects}}}","selector":{"role":"listitem","name":"Beta","within":{"testId":"picker"}},"via":"semantic","timeoutMs":5000}""");
        Assert.That(picked.GetProperty("route").GetString(), Is.EqualTo("select"));
        var e = Assert.Throws<RpcErrorException>(() =>
            _s.Call("locator.click", $$$"""{"appId":"{{{effects}}}","selector":{"testId":"anything","within":{"role":"listitem"}},"timeoutMs":60000}"""));
        Assert.That(e!.Kind, Is.EqualTo("strict"));
        Assert.That(e.Message, Does.Contain("role=listitem"));
    }

    /// Rule 15, `has`: only elements with a matching descendant; with `within`, it picks the parent
    /// among look-alikes by what it holds (cTrader's charts by their symbol text).
    [Test]
    public void Has_keeps_the_elements_that_hold_a_match()
    {
        var app = Launch("effects");
        int Count(string selector) => _s.Call("locator.count", "{\"appId\":\"" + app + "\",\"selector\":" + selector + "}").GetProperty("count").GetInt32();
        Assert.That(Count("""{"role":"list","has":{"name":"Beta"}}"""), Is.EqualTo(1));
        Assert.That(Count("""{"role":"list","has":{"name":"Gamma"}}"""), Is.Zero);
        var r = _s.Call("locator.click", $$$$"""{"appId":"{{{{app}}}}","selector":{"role":"listitem","name":"Beta","within":{"role":"list","has":{"name":"Alpha"}}},"via":"semantic","timeoutMs":5000}""");
        Assert.That(r.GetProperty("route").GetString(), Is.EqualTo("select"));
        var e = Assert.Throws<RpcErrorException>(() =>
            _s.Call("locator.count", $$$$$"""{"appId":"{{{{{app}}}}}","selector":{"role":"list","has":{"name":"Beta","within":{"testId":"picker"}}}}"""));
        Assert.That(e!.Code, Is.EqualTo(-32602));
    }

    /// Rule 14, success without effect (fact win.uia.invoke-silent-noop): the item's Select answers
    /// yes and selects nothing. `auto` repeats the idempotent route by the pointer and proves it by
    /// the same proof; `semantic` never clicks and says the effect is unverified.
    [Test]
    public void A_select_without_effect_is_repeated_by_the_pointer_and_proven()
    {
        var app = Launch("effects");
        var semantic = _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"pick-alpha"},"via":"semantic","timeoutMs":5000}""");
        Assert.That(semantic.GetProperty("route").GetString(), Is.EqualTo("select"));
        Assert.That(semantic.GetProperty("effect").GetString(), Is.EqualTo("unverified"), "the route said yes and nothing changed");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":"Ready","timeoutMs":1000}""");
        var auto = _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"pick-beta"},"timeoutMs":5000}""");
        if (!HasPointer)
        {
            Assert.That((auto.GetProperty("route").GetString(), auto.GetProperty("effect").GetString()), Is.EqualTo(("select", "unverified")));
            return;
        }
        Assert.That(auto.GetProperty("route").GetString(), Is.EqualTo("pointer"));
        TestContext.Out.WriteLine("DIAG auto: " + auto.GetRawText());
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":"Picked: Beta","timeoutMs":3000}""");
        TestContext.Out.WriteLine("DIAG status is Picked: Beta");
        Assert.That(auto.GetProperty("effect").GetString(), Is.EqualTo("confirmed"), "the select proof holds after the click");
    }

    /// The click is real input: the app's own input log sees the press and the release.
    [Test]
    public void Pointer_click_reaches_the_app_as_mouse_input()
    {
        if (!HasPointer) Assert.Ignore("no pointer input on this platform");
        var app = Launch("faults");
        _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"clear-log"},"timeoutMs":5000}""");
        var r = _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"overlay-target"},"via":"pointer","timeoutMs":5000}""");
        Assert.That(r.GetProperty("route").GetString(), Is.EqualTo("pointer"));
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"input-log","text":"mouse-up left"},"condition":"count","expected":"1","timeoutMs":3000}""");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":"Target pressed","timeoutMs":3000}""");
    }

    /// Rule 16: a pointer click on a covered target is an error naming what covers it, never a click
    /// into the overlay (fact win.window.transparent-overlay).
    [Test]
    public void Pointer_click_on_a_covered_target_is_refused_with_what_covers_it()
    {
        if (!HasPointer) Assert.Ignore("no pointer input on this platform");
        var app = Launch("faults");
        _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"show-overlay"},"timeoutMs":5000}""");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"overlay-close"},"condition":"visible","timeoutMs":5000}""");
        _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"clear-log"},"timeoutMs":5000}""");
        var e = Assert.Throws<RpcErrorException>(() =>
            _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"overlay-target"},"via":"pointer","timeoutMs":1000}"""));
        Assert.That(e!.Kind, Is.EqualTo("not_actionable"));
        Assert.That(e.Message, Does.Contain("covered by"));
        Assert.That(e.Message, Does.Contain("overlay").IgnoreCase);
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"input-log","text":"mouse-down"},"condition":"count","expected":"0","timeoutMs":1000}""");
        // The semantic route does not go through the screen: it still reaches the covered target.
        _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"overlay-target"},"via":"semantic","timeoutMs":5000}""");
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":"Target pressed","timeoutMs":3000}""");
    }

    // --- rule 21: the call's deadline reaches the platform ----------------------------------------

    /// The hang button blocks the app's UI thread for 5 s. Every call with a 1 s timeout must come
    /// back as a timeout within 1 s + 500 ms: the adapter set its UIA timeouts from the budget instead
    /// of waiting on the app (fact win.uia.timeouts).
    [Test]
    public void Calls_on_a_hung_app_end_within_their_timeout()
    {
        var app = Launch("faults");
        // The app must be ready before the 1 s press: on a slow runner the first read of a freshly
        // launched window alone can outlive 1 s, and then the press never happens and nothing hangs.
        _s.Call("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"hang"},"condition":"enabled","timeoutMs":15000}""");
        try
        {
            _s.Call("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"hang"},"via":"semantic","timeoutMs":1000}""");
        }
        catch (RpcErrorException e) when (e.Kind == "timeout")
        {
            // A provider that runs the click inside Invoke hangs the click itself: that is rule 21 too.
        }
        void Within(string method, string paramsJson)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var e = Assert.Throws<RpcErrorException>(() => _s.Call(method, paramsJson), method);
            watch.Stop();
            Assert.That(e!.Kind, Is.EqualTo("timeout"), $"{method}: {e.Message}");
            Assert.That(watch.Elapsed, Is.LessThanOrEqualTo(TimeSpan.FromMilliseconds(1500)), $"{method} took {watch.ElapsedMilliseconds} ms");
        }
        Within("locator.expect", $$$"""{"appId":"{{{app}}}","selector":{"testId":"status"},"condition":"text","expected":"never","timeoutMs":1000}""");
        Within("locator.click", $$$"""{"appId":"{{{app}}}","selector":{"testId":"clear-log"},"via":"semantic","timeoutMs":1000}""");
        Within("locator.fill", $$$"""{"appId":"{{{app}}}","selector":{"testId":"input-target"},"value":"x","timeoutMs":1000}""");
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
