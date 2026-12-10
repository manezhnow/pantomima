using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Engine.Tests;

/// The shell: wait loops and deadlines, with a fake platform and a fake clock.
public sealed class AutomationTests
{
    private FakeClock _clock = null!;
    private FakePlatform _platform = null!;
    private Automation _engine = null!;
    private string _app = "";
    private FakeElement _save = null!, _cancel = null!, _publish = null!, _wrap = null!, _editor = null!, _status = null!;

    [SetUp]
    public void SetUp()
    {
        _clock = new FakeClock();
        _platform = new FakePlatform(_clock);
        _status = new FakeElement(Role.Text, "Ready", "status");
        _editor = new FakeElement(Role.Textbox, "Text editor", "editor") { Value = "" };
        _save = new FakeElement(Role.Button, "Save", "save")
        {
            OnClick = _ => { _status.Name = "Saved: " + _editor.Value; return Delivered.Unprovable(Route.Invoke); },
        };
        _cancel = new FakeElement(Role.Button, "Cancel", "cancel") { Enabled = false, OnClick = _ => Delivered.Unprovable(Route.Invoke) };
        _publish = new FakeElement(Role.Button, "Publish", "publish") { Enabled = false, OnClick = _ => Delivered.Unprovable(Route.Invoke) };
        _wrap = new FakeElement(Role.Checkbox, "Word wrap", "wrap") { Checked = false };
        _wrap.OnClick = e =>
        {
            var before = e.Checked ?? false;
            e.Checked = !before;
            return Delivered.Proven(Route.Toggle, new Proof(new FakeId(e), ProofField.Checked, Decisions.Bool(!before)));
        };
        _platform.Window = new FakeElement(Role.Window, "Pantomima Test App").Add(_editor, _save, _cancel, _publish, _wrap, _status);
        _engine = new Automation(_platform, _platform, _clock);
        _app = _engine.Launch("fixture", [], null).AppId;
    }

    private TimeSpan Elapsed(Action a)
    {
        var t0 = _clock.Now;
        a();
        return _clock.Now - t0;
    }

    private static DriverException Fails(Action a) => Assert.Throws<DriverException>(() => a())!;

    [Test]
    public void Click_on_one_enabled_match_acts_at_once()
    {
        var r = _engine.Click(_app, new Selector(TestId: "save"), 5000);
        Assert.That(r, Is.EqualTo(new ActionResult(Route.Invoke, Effect.Unverified)));
        Assert.That(_clock.Sleeps, Is.Zero);
    }

    [Test]
    public void Click_strict_with_two_matches_fails_at_once_with_candidates()
    {
        var e = Fails(() => _engine.Click(_app, new Selector(Role: Role.Button), 5000));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.Strict));
        Assert.That(e.Candidates!.Select(c => c.Name), Is.EqualTo(new[] { "Save", "Cancel", "Publish" }));
        Assert.That(_clock.Sleeps, Is.Zero, "no waiting on a strict violation");
    }

    [Test]
    public void Click_waits_for_zero_matches_until_the_deadline()
    {
        TimeSpan took = default;
        var e = Fails(() => took = Elapsed(() => _engine.Click(_app, new Selector(TestId: "nope"), 1000)));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.Timeout));
        Assert.That(e.Last!.Matches, Is.Zero);
        Assert.That(e.Last.Reason, Does.Contain("no element"));
    }

    [Test]
    public void Click_on_a_disabled_button_times_out_at_the_deadline_with_the_last_observation()
    {
        var t0 = _clock.Now;
        var e = Fails(() => _engine.Click(_app, new Selector(TestId: "cancel"), 1000));
        var took = _clock.Now - t0;
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.Timeout));
        Assert.That(took.TotalMilliseconds, Is.InRange(1000, 1000 + 50), "ends at the deadline, after one last read");
        Assert.That(e.Last!.Reason, Does.Contain("disabled"));
        Assert.That(e.Last.Sample.Single().TestId, Is.EqualTo("cancel"));
    }

    [Test]
    public void Click_waits_for_a_button_that_turns_on_within_the_deadline()
    {
        var enableAt = _clock.Now + TimeSpan.FromMilliseconds(800);
        _platform.BeforeRead = now => { if (now >= enableAt) _publish.Enabled = true; };
        var t0 = _clock.Now;
        var r = _engine.Click(_app, new Selector(TestId: "publish"), 5000);
        Assert.That(r.Route, Is.EqualTo(Route.Invoke));
        Assert.That((_clock.Now - t0).TotalMilliseconds, Is.InRange(800, 800 + 50 + 10), "acts within one poll of the change");
    }

    [Test]
    public void Polls_every_50_ms_with_a_fresh_read_each_time()
    {
        Fails(() => _engine.Click(_app, new Selector(TestId: "cancel"), 500));
        // 500 ms / (50 ms sleep + 5 ms read) ≈ 9-10 polls, each a separate read.
        Assert.That(_platform.Reads, Has.Count.InRange(9, 12));
    }

    [Test]
    public void Toggle_proof_confirmed()
    {
        var r = _engine.Click(_app, new Selector(TestId: "wrap"), 5000);
        Assert.That(r, Is.EqualTo(new ActionResult(Route.Toggle, Effect.Confirmed)));
        Assert.That(_wrap.Checked, Is.True);
    }

    [Test]
    public void Proof_confirmed_late_within_the_effect_window()
    {
        // The app applies the toggle 300 ms after the call.
        _wrap.OnClick = e =>
        {
            var at = _clock.Now + TimeSpan.FromMilliseconds(300);
            _platform.BeforeRead = now => { if (now >= at) e.Checked = true; };
            return Delivered.Proven(Route.Toggle, new Proof(new FakeId(e), ProofField.Checked, "true"));
        };
        Assert.That(_engine.Click(_app, new Selector(TestId: "wrap"), 5000).Effect, Is.EqualTo(Effect.Confirmed));
    }

    [Test]
    public void Proof_not_confirmed_is_unverified_after_the_effect_window()
    {
        _wrap.OnClick = e => Delivered.Proven(Route.Toggle, new Proof(new FakeId(e), ProofField.Checked, "true")); // never flips
        var t0 = _clock.Now;
        var r = _engine.Click(_app, new Selector(TestId: "wrap"), 5000);
        Assert.That(r.Effect, Is.EqualTo(Effect.Unverified));
        Assert.That((_clock.Now - t0).TotalMilliseconds, Is.InRange(1000, 1100), "effect window is 1 s");
    }

    [Test]
    public void Effect_window_is_cut_to_the_remaining_deadline()
    {
        _wrap.OnClick = e => Delivered.Proven(Route.Toggle, new Proof(new FakeId(e), ProofField.Checked, "true"));
        var t0 = _clock.Now;
        _engine.Click(_app, new Selector(TestId: "wrap"), 300);
        Assert.That((_clock.Now - t0).TotalMilliseconds, Is.LessThan(300 + 50));
    }

    [Test]
    public void Fill_sets_the_value_and_confirms()
    {
        var r = _engine.Fill(_app, new Selector(TestId: "editor"), "hello", 5000);
        Assert.That(r, Is.EqualTo(new ActionResult(Route.Value, Effect.Confirmed)));
        _engine.Click(_app, new Selector(TestId: "save"), 5000);
        _engine.Expect(_app, new Selector(TestId: "status"), Condition.Text, "Saved: hello", 1000);
    }

    [Test]
    public void No_semantic_route_fails_at_once()
    {
        _save.OnClick = null;
        var e = Fails(() => _engine.Click(_app, new Selector(TestId: "save"), 5000));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.NoSemanticRoute));
        Assert.That(_clock.Sleeps, Is.Zero);
    }

    [Test]
    public void No_semantic_route_falls_back_to_a_pointer_click_at_the_centre()
    {
        var pointer = _platform.PointerInput = new FakePointer();
        var r = _engine.Click(_app, new Selector(TestId: "status"), 5000);
        Assert.That(r, Is.EqualTo(new ActionResult(Route.Pointer, Effect.Unverified)));
        Assert.That(pointer.Clicks, Is.EqualTo(new[] { (60, 35) }));
        Assert.That(_platform.Reads[^1].Has(ReadField.Bounds), Is.True);
    }

    [Test]
    public void Via_pointer_clicks_even_with_a_semantic_route_and_via_semantic_never_does()
    {
        var pointer = _platform.PointerInput = new FakePointer();
        Assert.That(_engine.Click(_app, new Selector(TestId: "save"), 5000, ClickVia.Pointer).Route, Is.EqualTo(Route.Pointer));
        Assert.That(_status.Name, Is.EqualTo("Ready"), "the semantic route was not taken");
        var e = Fails(() => _engine.Click(_app, new Selector(TestId: "status"), 5000, ClickVia.Semantic));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.NoSemanticRoute));
        Assert.That(pointer.Clicks, Has.Count.EqualTo(1));
    }

    [Test]
    public void Via_pointer_without_pointer_input_is_unsupported_before_any_read()
    {
        var reads = _platform.Reads.Count;
        var e = Fails(() => _engine.Click(_app, new Selector(TestId: "save"), 5000, ClickVia.Pointer));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.Unsupported));
        Assert.That((_platform.Reads.Count, _clock.Sleeps), Is.EqualTo((reads, 0)));
    }

    [Test]
    public void A_covered_target_is_raised_then_refused_at_the_deadline_naming_the_cover()
    {
        var pointer = _platform.PointerInput = new FakePointer { OnHit = _ => new Hit(HitKind.Other, "window \"Toast\" (pid 7)") };
        var e = Fails(() => _engine.Click(_app, new Selector(TestId: "save"), 300, ClickVia.Pointer));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.NotActionable));
        Assert.That(e.Message, Does.Contain("covered by window \"Toast\""));
        Assert.That(e.Hint, Is.Not.Null);
        Assert.That(pointer.Clicks, Is.Empty, "never a click into the cover (rule 16)");
        Assert.That(pointer.Raises, Is.GreaterThan(0));
    }

    [Test]
    public void A_cover_that_goes_away_within_the_deadline_is_waited_out()
    {
        var covered = 3;
        var pointer = _platform.PointerInput = new FakePointer { OnHit = _ => covered-- > 0 ? new Hit(HitKind.Other, "toast") : new Hit(HitKind.Inside) };
        Assert.That(_engine.Click(_app, new Selector(TestId: "save"), 5000, ClickVia.Pointer).Route, Is.EqualTo(Route.Pointer));
        Assert.That(pointer.Clicks, Has.Count.EqualTo(1));
    }

    [Test]
    public void A_pointer_click_on_a_toggle_is_confirmed_by_its_flipped_state()
    {
        var pointer = _platform.PointerInput = new FakePointer { OnClick = (_, _) => _wrap.Checked = !_wrap.Checked };
        Assert.That(_engine.Click(_app, new Selector(TestId: "wrap"), 5000, ClickVia.Pointer), Is.EqualTo(new ActionResult(Route.Pointer, Effect.Confirmed)));
        Assert.That(_engine.Click(_app, new Selector(TestId: "wrap"), 5000, ClickVia.Pointer), Is.EqualTo(new ActionResult(Route.Pointer, Effect.Confirmed)),
            "on to off is proven the same way");
        Assert.That((_wrap.Checked, pointer.Clicks.Count, _clock.Sleeps), Is.EqualTo((false, 2, 0)));
    }

    [Test]
    public void A_pointer_click_that_changes_nothing_stays_unverified_after_the_effect_window()
    {
        var pointer = _platform.PointerInput = new FakePointer();
        var took = Elapsed(() => Assert.That(_engine.Click(_app, new Selector(TestId: "wrap"), 5000, ClickVia.Pointer),
            Is.EqualTo(new ActionResult(Route.Pointer, Effect.Unverified))));
        Assert.That(took, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(1)), "the effect window was waited out");
        Assert.That(pointer.Clicks, Has.Count.EqualTo(1), "a click without effect is never repeated");
    }

    [Test]
    public void A_pointer_click_on_an_unselected_item_is_confirmed_when_it_is_selected()
    {
        var item = new FakeElement(Role.Tabitem, "History", "history") { Selected = false };
        _platform.Window.Add(item);
        _platform.PointerInput = new FakePointer { OnClick = (_, _) => item.Selected = true };
        Assert.That(_engine.Click(_app, new Selector(TestId: "history"), 5000, ClickVia.Pointer), Is.EqualTo(new ActionResult(Route.Pointer, Effect.Confirmed)));
        Assert.That(_engine.Click(_app, new Selector(TestId: "history"), 5000, ClickVia.Pointer), Is.EqualTo(new ActionResult(Route.Pointer, Effect.Unverified)),
            "an item already selected has nothing to prove");
        Assert.That(_clock.Sleeps, Is.Zero);
    }

    [Test]
    public void A_pointer_click_on_a_stateless_button_is_unverified_without_waiting()
    {
        _platform.PointerInput = new FakePointer();
        Assert.That(_engine.Click(_app, new Selector(TestId: "save"), 5000, ClickVia.Pointer), Is.EqualTo(new ActionResult(Route.Pointer, Effect.Unverified)));
        Assert.That(_clock.Sleeps, Is.Zero);
    }

    /// A list item whose Select answers yes and changes nothing (fact win.uia.invoke-silent-noop);
    /// a real click selects it.
    private FakeElement SilentItem(FakePointer pointer)
    {
        var item = new FakeElement(Role.Listitem, "Beta", "pick-beta")
        {
            OnClick = e => Delivered.Proven(Route.Select, new Proof(new FakeId(e), ProofField.Selected, "true")),
        };
        _platform.Window.Add(item);
        pointer.OnClick = (_, _) => item.Selected = true;
        return item;
    }

    [Test]
    public void A_select_without_effect_is_repeated_by_the_pointer_and_proven()
    {
        var pointer = _platform.PointerInput = new FakePointer();
        var item = SilentItem(pointer);
        var r = _engine.Click(_app, new Selector(TestId: "pick-beta"), 5000);
        Assert.That(r, Is.EqualTo(new ActionResult(Route.Pointer, Effect.Confirmed)));
        Assert.That((item.Selected, pointer.Clicks.Count), Is.EqualTo((true, 1)));
    }

    [Test]
    public void A_select_without_effect_stays_unverified_via_semantic_or_without_pointer_input()
    {
        var pointer = new FakePointer();
        SilentItem(pointer);
        Assert.That(_engine.Click(_app, new Selector(TestId: "pick-beta"), 5000), Is.EqualTo(new ActionResult(Route.Select, Effect.Unverified)));
        _platform.PointerInput = pointer;
        Assert.That(_engine.Click(_app, new Selector(TestId: "pick-beta"), 5000, ClickVia.Semantic), Is.EqualTo(new ActionResult(Route.Select, Effect.Unverified)));
        Assert.That(pointer.Clicks, Is.Empty);
    }

    [Test]
    public void A_toggle_or_invoke_without_effect_is_never_repeated()
    {
        var pointer = _platform.PointerInput = new FakePointer();
        _wrap.OnClick = e => Delivered.Proven(Route.Toggle, new Proof(new FakeId(e), ProofField.Checked, "true"));
        Assert.That(_engine.Click(_app, new Selector(TestId: "wrap"), 5000), Is.EqualTo(new ActionResult(Route.Toggle, Effect.Unverified)));
        Assert.That(_engine.Click(_app, new Selector(TestId: "save"), 5000), Is.EqualTo(new ActionResult(Route.Invoke, Effect.Unverified)));
        Assert.That(pointer.Clicks, Is.Empty);
    }

    [Test]
    public void A_covered_repeat_leaves_the_semantic_answer()
    {
        var pointer = _platform.PointerInput = new FakePointer { OnHit = _ => new Hit(HitKind.Other, "toast") };
        SilentItem(pointer);
        Assert.That(_engine.Click(_app, new Selector(TestId: "pick-beta"), 5000), Is.EqualTo(new ActionResult(Route.Select, Effect.Unverified)));
        Assert.That(pointer.Clicks, Is.Empty, "never a click into the cover (rule 16)");
    }

    [Test]
    public void A_ref_click_takes_the_selector_path_fallback_and_repeat_included()
    {
        var pointer = _platform.PointerInput = new FakePointer();
        var item = SilentItem(pointer);
        var refs = _engine.Snapshot(_app).Tree.Children[0].Children;
        Assert.That(_engine.ClickRef(_app, refs.Single(c => c.TestId == "pick-beta").Ref), Is.EqualTo(new ActionResult(Route.Pointer, Effect.Confirmed)));
        Assert.That(item.Selected, Is.True);
        Assert.That(_engine.ClickRef(_app, refs.Single(c => c.TestId == "status").Ref), Is.EqualTo(new ActionResult(Route.Pointer, Effect.Unverified)),
            "no semantic route: the pointer");
        Assert.That(_engine.ClickRef(_app, refs.Single(c => c.TestId == "save").Ref, ClickVia.Pointer).Route, Is.EqualTo(Route.Pointer));
        Assert.That(_status.Name, Is.EqualTo("Ready"), "via pointer never takes the semantic route");
        Assert.That(pointer.Clicks, Has.Count.EqualTo(3));
    }

    [Test]
    public void A_ref_click_waits_for_its_element_to_be_enabled()
    {
        var refs = _engine.Snapshot(_app).Tree.Children[0].Children;
        var publish = refs.Single(c => c.TestId == "publish").Ref;
        var t0 = _clock.Now;
        _platform.BeforeRead = now => _publish.Enabled = now - t0 >= TimeSpan.FromMilliseconds(300);
        Assert.That(_engine.ClickRef(_app, publish).Route, Is.EqualTo(Route.Invoke));
        Assert.That(_clock.Sleeps, Is.GreaterThan(0));
    }

    /// Fact win.uia.raw-view-only-content: hidden copies of other tabs sit next to the visible element.
    private static FakeElement HiddenCopy(string name, string testId) =>
        new(Role.Button, name, testId) { Offscreen = true, Bounds = new Bounds(0, 0, 0, 0), OnClick = _ => throw new InvalidOperationException("clicked a hidden copy") };

    [Test]
    public void Hidden_copies_do_not_make_a_selector_strict()
    {
        _platform.Window.Add(HiddenCopy("Save", "save"), HiddenCopy("Save", "save"));
        Assert.That(_engine.Click(_app, new Selector(TestId: "save"), 5000).Route, Is.EqualTo(Route.Invoke));
        Assert.That(_status.Name, Is.EqualTo("Saved: "));
        _engine.Expect(_app, new Selector(TestId: "save"), Condition.Enabled, null, 1000);
        _engine.Expect(_app, new Selector(Role: Role.Button, Name: "Save"), Condition.Visible, null, 1000);
        Assert.That(_engine.Count(_app, new Selector(TestId: "save")).Count, Is.EqualTo(3), "count counts every match");
    }

    [Test]
    public void Two_visible_matches_stay_strict_and_only_hidden_ones_are_waited_for()
    {
        _platform.Window.Add(new FakeElement(Role.Button, "Save", "save"));
        Assert.That(Fails(() => _engine.Click(_app, new Selector(TestId: "save"), 5000)).Kind, Is.EqualTo(ErrorKind.Strict));
        _platform.Window.Add(HiddenCopy("Copy", "copy"), HiddenCopy("Copy", "copy"));
        var e = Fails(() => _engine.Click(_app, new Selector(TestId: "copy"), 300));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.Timeout));
        Assert.That(e.Last!.Reason, Does.Contain("2 matches, none on screen"));
    }

    [Test]
    public void A_collapsed_copy_that_keeps_its_bounds_does_not_make_a_selector_strict()
    {
        // cTrader's All symbols list and its collapsed twin (the search results) sit on the same rectangle; only
        // UIA's IsOffscreen tells them apart.
        var clicks = 0;
        _platform.Window.Add(
            new FakeElement(Role.Button, "Forex", "toggle") { ReportedOffscreen = false, OnClick = _ => { clicks++; return Delivered.Unprovable(Route.Invoke); } },
            new FakeElement(Role.Button, "Forex", "toggle") { ReportedOffscreen = true, OnClick = _ => throw new InvalidOperationException("clicked the collapsed copy") });
        _engine.Click(_app, new Selector(TestId: "toggle"), 1000);
        Assert.That(clicks, Is.EqualTo(1));
        Assert.That(_engine.Count(_app, new Selector(TestId: "toggle")).Count, Is.EqualTo(2), "count counts every match");
    }

    [Test]
    public void The_platform_flag_alone_never_hides_a_match()
    {
        // Algo (fact win.uia.raw-view-only-content): IsOffscreen can be true on screen. With every on-screen match
        // flagged, or only one match, the flag is not used.
        var clicks = 0;
        _platform.Window.Add(new FakeElement(Role.Button, "Run", "run") { ReportedOffscreen = true, OnClick = _ => { clicks++; return Delivered.Unprovable(Route.Invoke); } });
        _engine.Click(_app, new Selector(TestId: "run"), 1000);
        _platform.Window.Add(new FakeElement(Role.Button, "Stop", "stop") { ReportedOffscreen = true }, new FakeElement(Role.Button, "Stop", "stop") { ReportedOffscreen = true });
        Assert.That(Fails(() => _engine.Click(_app, new Selector(TestId: "stop"), 1000)).Kind, Is.EqualTo(ErrorKind.Strict));
        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void A_target_without_visible_bounds_is_refused_not_guessed()
    {
        var pointer = _platform.PointerInput = new FakePointer();
        _save.Bounds = new Bounds(0, 0, 0, 0);
        var e = Fails(() => _engine.Click(_app, new Selector(TestId: "save"), 300, ClickVia.Pointer));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.NotActionable));
        Assert.That(e.Message, Does.Contain("no visible bounds"));
        Assert.That(pointer.Clicks, Is.Empty);
    }

    [Test]
    public void Expect_text_probes_the_selected_option_when_name_and_value_are_not_it()
    {
        var size = new FakeElement(Role.Combobox, "Size", "size");
        _platform.Window.Add(size);
        _platform.OnProbe = (e, q) => e == size && q == ProbeQuery.SelectedItems ? new Observed(["Medium"]) : Observed.None;
        _engine.Expect(_app, new Selector(TestId: "size"), Condition.Text, "Medium", 1000);
        Assert.That(_platform.Probes, Is.EqualTo(new[] { ProbeQuery.SelectedItems }));
    }

    [Test]
    public void Expect_text_does_not_probe_when_the_name_is_the_text_and_reports_probed_text_on_timeout()
    {
        _engine.Expect(_app, new Selector(TestId: "status"), Condition.Text, "Ready", 1000);
        Assert.That(_platform.Probes, Is.Empty);
        _platform.OnProbe = (e, q) => q == ProbeQuery.Text ? new Observed(["Ready."]) : Observed.None;
        var e = Fails(() => _engine.Expect(_app, new Selector(TestId: "status"), Condition.Text, "Done", 200));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.Timeout));
        Assert.That(e.Last!.Reason, Does.Contain("probed: \"Ready.\""));
    }

    [Test]
    public void Busy_app_is_retried_until_it_answers()
    {
        _platform.BusyReads = 3;
        Assert.That(_engine.Click(_app, new Selector(TestId: "save"), 5000).Route, Is.EqualTo(Route.Invoke));
    }

    [Test]
    public void Busy_app_until_the_deadline_is_a_timeout_not_not_found()
    {
        _platform.BusyReads = int.MaxValue;
        var e = Fails(() => _engine.Click(_app, new Selector(TestId: "save"), 400));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.Timeout));
        Assert.That(e.Last!.Reason, Does.Contain("busy"));
    }

    [Test]
    public void OS_call_budgets_shrink_with_the_deadline()
    {
        Fails(() => _engine.Click(_app, new Selector(TestId: "cancel"), 1000));
        Assert.That(_platform.Budgets[0].TotalMilliseconds, Is.InRange(990, 1000));
        Assert.That(_platform.Budgets[^1], Is.EqualTo(EngineOptions.Default.MinCallBudget), "never below the floor");
    }

    [Test]
    public void Count_reads_only_what_the_selector_needs()
    {
        Assert.That(_engine.Count(_app, new Selector(Role: Role.Button)).Count, Is.EqualTo(3));
        Assert.That(_platform.Reads[^1].Fields, Is.EqualTo(ReadField.None));
        _engine.Count(_app, new Selector(Role: Role.Button, Text: "Sa"));
        Assert.That(_platform.Reads[^1].Fields, Is.EqualTo(ReadField.Name | ReadField.Value));
    }

    [Test]
    public void Locators_filter_in_the_os_on_role_name_and_test_id_but_not_text()
    {
        _engine.Count(_app, new Selector(Role: Role.Button, Text: "Sa"));
        Assert.That(_platform.Reads[^1].Filter, Is.EqualTo(new Selector(Role: Role.Button)));
        _engine.Click(_app, new Selector(TestId: "save"), 1000);
        Assert.That(_platform.Reads[^1].Filter, Is.EqualTo(new Selector(TestId: "save")));
        _engine.Expect(_app, new Selector(Text: "Saved"), Condition.Visible, null, 1000);
        Assert.That(_platform.Reads[^1].Filter, Is.Null, "nothing an OS can filter on");
        Assert.That(_platform.Reads.All(r => r.ContentUnread), Is.True, "locators leave off-screen rows unread");
    }

    [Test]
    public void Snapshot_marks_off_screen_rows_whose_cells_were_not_read()
    {
        var row = new FakeElement(Role.Row, "Row 00030") { Offscreen = true }.Add(new FakeElement(Role.Cell, "Row 00030") { Offscreen = true });
        _platform.Window.Add(new FakeElement(Role.Table, "Rows").Add(row));
        var tree = _engine.Snapshot(_app).Tree;
        Assert.That(_platform.Reads[^1].ContentUnread, Is.True);
        var table = tree.Children[0].Children.Single(n => n.Role == Role.Table);
        Assert.That(table.Children.Single().ContentUnread, Is.True);
        Assert.That(table.Children.Single().Children, Is.Empty);
        Assert.That(table.ContentUnread, Is.Null, "only rows are left unread");
    }

    private FakeItems Grid(out FakeElement far)
    {
        var grid = new FakeElement(Role.Table, "Rows") { ItemContainer = true }.Add(new FakeElement(Role.Row, "Row 00001"), new FakeElement(Role.Row, "Row 00002"));
        _platform.Window.Add(grid);
        far = new FakeElement(Role.Row, "Row 04000") { OnClick = e => { e.Selected = true; return Delivered.Proven(Route.Select, new Proof(new FakeId(e), ProofField.Selected, "true")); } };
        var items = new FakeItems(grid) { Total = 10000 };
        items.Hidden.Add(far);
        _platform.Items = items;
        return items;
    }

    [Test]
    public void Click_on_a_virtualized_item_realizes_it_and_acts_without_waiting()
    {
        var items = Grid(out var far);
        var r = _engine.Click(_app, new Selector(Role.Row, "Row 04000"), 5000);
        Assert.That(r, Is.EqualTo(new ActionResult(Route.Select, Effect.Confirmed)));
        Assert.That((items.Realizes, far.Selected, _clock.Sleeps), Is.EqualTo((1, true, 0)));
        Assert.That(_platform.Reads[^1].Has(ReadField.ItemContainer), Is.True);
    }

    [Test]
    public void A_container_that_refuses_lookups_is_skipped_and_the_click_goes_on()
    {
        var items = Grid(out _);
        items.Refuses = true;
        _save.Gone = true;
        var t0 = _clock.Now;
        _platform.BeforeRead = now => _save.Gone = now - t0 < TimeSpan.FromMilliseconds(200);
        Assert.That(_engine.Click(_app, new Selector(TestId: "save"), 5000).Route, Is.EqualTo(Route.Invoke));
        Assert.That(items.Finds, Is.GreaterThan(0), "the lookup was tried while nothing matched");
    }

    [Test]
    public void Click_on_an_item_no_container_has_waits_and_does_not_realize()
    {
        var items = Grid(out _);
        var e = Fails(() => _engine.Click(_app, new Selector(Role.Row, "Row 99999"), 200));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.Timeout));
        Assert.That(items.Realizes, Is.Zero);
        Assert.That(items.Finds, Is.GreaterThan(1), "looked again on every poll");
    }

    [Test]
    public void Count_of_rows_is_the_container_count_and_a_named_item_is_found_without_realizing()
    {
        var items = Grid(out _);
        Assert.That(_engine.Count(_app, new Selector(Role.Row)).Count, Is.EqualTo(10000));
        Assert.That(_engine.Count(_app, new Selector(Role.Row, "Row 04000")).Count, Is.EqualTo(1));
        Assert.That(_engine.Count(_app, new Selector(Role.Row, "Row 00001")).Count, Is.EqualTo(1));
        Assert.That(_engine.Count(_app, new Selector(Role.Button)).Count, Is.EqualTo(3), "a container's count only counts its own items");
        Assert.That(items.Realizes, Is.Zero, "count never scrolls");
    }

    /// Without lookups off screen (macOS), an element that is simply absent is not looked for in the
    /// containers: neither a count nor a wait pages through tables or fails as off screen.
    [Test]
    public void Without_lookups_off_screen_only_item_selectors_use_the_containers()
    {
        var items = Grid(out _);
        items.FindsOffScreen = false;
        Assert.That(_engine.Count(_app, new Selector(TestId: "nothing")).Count, Is.Zero);
        Fails(() => _engine.Click(_app, new Selector(TestId: "nothing"), 200));
        Assert.That(items.Finds, Is.Zero);
        Assert.That(_engine.Count(_app, new Selector(Role.Row, "Row 04000")).Count, Is.EqualTo(1));
        Assert.That(items.Finds, Is.EqualTo(1));
    }

    /// cTrader: the grid of a TradeWatch tab sits inside other item containers (lists whose row count
    /// reads 0); `count {role: row}` was -64. A row belongs to its nearest container, and a container whose
    /// count is below the rows it shows does not count rows.
    [Test]
    public void Count_of_rows_inside_nested_containers_counts_each_row_once_and_never_goes_below_the_realized_rows()
    {
        var items = Grid(out _);
        var grid = _platform.Window.Children.Single(e => e.Name == "Rows");
        _platform.Window.Children.Remove(grid);
        var outer = new FakeElement(Role.List, "Panels") { ItemContainer = true }.Add(new FakeElement(Role.Group, "Panel").Add(grid));
        _platform.Window.Add(outer);
        items.CountOf[outer] = 0;
        Assert.That(_engine.Count(_app, new Selector(Role.Row)).Count, Is.EqualTo(10000), "the grid's own count, once");

        items.CountOf[grid] = 0;
        Assert.That(_engine.Count(_app, new Selector(Role.Row)).Count, Is.EqualTo(2), "a count below the realized rows is not a count of them");
    }

    [Test]
    public void Without_item_lookup_no_container_is_read()
    {
        _engine.Click(_app, new Selector(TestId: "save"), 1000);
        Assert.That(_platform.Reads[^1].Has(ReadField.ItemContainer), Is.False);
    }

    [Test]
    public void Expect_hidden_passes_at_once_and_visible_times_out()
    {
        Assert.That(Elapsed(() => _engine.Expect(_app, new Selector(TestId: "nothing"), Condition.Hidden, null, 2000)), Is.LessThan(TimeSpan.FromMilliseconds(50)));
        var e = Fails(() => _engine.Expect(_app, new Selector(TestId: "nothing"), Condition.Visible, null, 500));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.Timeout));
        _engine.Expect(_app, new Selector(TestId: "save"), Condition.Count, "1", 500);
    }

    [Test]
    public void Expect_strict_fails_at_once()
    {
        var e = Fails(() => _engine.Expect(_app, new Selector(Role: Role.Button), Condition.Visible, null, 5000));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.Strict));
        Assert.That(_clock.Sleeps, Is.Zero);
    }

    [Test]
    public void Snapshot_reads_only_asked_props_and_numbers_refs()
    {
        var s = _engine.Snapshot(_app, props: Prop.None);
        Assert.That(_platform.Reads[^1].Fields, Is.EqualTo(ReadField.None));
        Assert.That(s.Tree.Role, Is.EqualTo(Role.Application));
        Assert.That(s.Tree.Name, Is.EqualTo("FakeApp"));
        Assert.That(s.NodeCount, Is.EqualTo(8));
        var window = s.Tree.Children.Single();
        Assert.That(window.Name, Is.Null);
        Assert.That(window.Children.Select(c => c.Ref), Is.EqualTo(new[] { "e3", "e4", "e5", "e6", "e7", "e8" }));
    }

    [Test]
    public void Snapshot_depth_and_max_nodes()
    {
        Assert.That(_engine.Snapshot(_app, depth: 1).NodeCount, Is.EqualTo(2));
        var cut = _engine.Snapshot(_app, maxNodes: 4);
        Assert.That(cut.NodeCount, Is.EqualTo(4));
        Assert.That(cut.Truncated, Is.True);
    }

    [Test]
    public void Refs_resolve_to_the_latest_snapshot_and_older_ones_are_stale()
    {
        var first = _engine.Snapshot(_app);
        var wrapRef = first.Tree.Children[0].Children.Single(c => c.TestId == "wrap").Ref;
        Assert.That(_engine.ClickRef(_app, wrapRef).Effect, Is.EqualTo(Effect.Confirmed));
        var second = _engine.Snapshot(_app);
        Assert.That(Fails(() => _engine.ClickRef(_app, wrapRef)).Kind, Is.EqualTo(ErrorKind.StaleRef));
        var newRef = second.Tree.Children[0].Children.Single(c => c.TestId == "editor").Ref;
        Assert.That(_engine.FillRef(_app, newRef, "via ref").Effect, Is.EqualTo(Effect.Confirmed));
        Assert.That(Fails(() => _engine.ClickRef(_app, "e9999")).Kind, Is.EqualTo(ErrorKind.NotFound));
    }

    [Test]
    public void A_ref_whose_element_vanished_is_stale()
    {
        var s = _engine.Snapshot(_app);
        var saveRef = s.Tree.Children[0].Children.Single(c => c.TestId == "save").Ref;
        _save.Gone = true;
        Assert.That(Fails(() => _engine.ClickRef(_app, saveRef)).Kind, Is.EqualTo(ErrorKind.StaleRef));
    }

    [Test]
    public void Launch_waits_for_a_window()
    {
        var engine = new Automation(_platform, _platform, _clock);
        _platform.HasAnyWindow = false;
        var at = _clock.Now + TimeSpan.FromMilliseconds(600);
        _platform.BeforeRead = now => { if (now >= at) _platform.HasAnyWindow = true; };
        var t0 = _clock.Now;
        engine.Launch("x", [], 5000);
        Assert.That((_clock.Now - t0).TotalMilliseconds, Is.InRange(600, 660));
    }

    [Test]
    public void Launch_without_a_window_times_out_and_kills_the_process()
    {
        var engine = new Automation(_platform, _platform, _clock);
        _platform.HasAnyWindow = false;
        var e = Fails(() => engine.Launch("x", [], 300));
        Assert.That(e.Kind, Is.EqualTo(ErrorKind.Timeout));
        Assert.That(_platform.Kills, Is.EqualTo(1));
    }

    [Test]
    public void Launch_of_a_missing_file_is_app_not_found() =>
        Assert.That(Fails(() => new Automation(_platform, _platform, _clock).Launch("missing", [], 300)).Kind, Is.EqualTo(ErrorKind.AppNotFound));

    [Test]
    public void Close_is_graceful_then_kills_after_the_timeout()
    {
        _platform.ClosesOnRequest = false;
        var t0 = _clock.Now;
        _engine.Close(_app, 1000);
        Assert.That(_platform.Kills, Is.EqualTo(1));
        Assert.That((_clock.Now - t0).TotalMilliseconds, Is.InRange(1000, 1500));
        Assert.That(Fails(() => _engine.Count(_app, new Selector(Role: Role.Button))).Kind, Is.EqualTo(ErrorKind.AppNotFound));
    }

    [Test]
    public void Attached_apps_are_not_owned()
    {
        var attached = _engine.Attach(FakePlatform.Pid).AppId;
        Assert.That(Fails(() => _engine.Close(attached, 1000)).Kind, Is.EqualTo(ErrorKind.NotOwned));
        Assert.That(Fails(() => _engine.Attach(7)).Kind, Is.EqualTo(ErrorKind.AppNotFound));
    }

    [Test]
    public void Shutdown_closes_launched_apps()
    {
        _engine.Shutdown();
        Assert.That(_platform.Running, Is.False);
    }

    [Test]
    public void Empty_selector_is_invalid_params() =>
        Assert.Throws<InvalidParamsException>(() => _engine.Count(_app, new Selector()));

    [Test]
    public void Release_keeps_the_generation_of_the_latest_snapshot_refs()
    {
        _engine.Count(_app, new Selector(null, null, "save", null));
        var before = _platform.Releases.Count;
        _engine.Snapshot(_app);
        var held = _platform.Releases[^1];
        _engine.Count(_app, new Selector(null, null, "save", null));
        _engine.Count(_app, new Selector(null, null, "save", null));
        Assert.Multiple(() =>
        {
            Assert.That(_platform.Releases.Count, Is.EqualTo(before + 3));
            Assert.That(_platform.Releases[^1], Is.EqualTo(held), "the snapshot's generation is still held");
        });
        var refs = _engine.Snapshot(_app).Tree;
        Assert.That(_engine.ClickRef(_app, FindRef(refs, "save")).Route, Is.EqualTo(Route.Invoke), "refs of the held generation still act");
    }

    private static string FindRef(Node n, string testId) =>
        n.TestId == testId ? n.Ref : n.Children?.Select(c => FindRef(c, testId)).FirstOrDefault(r => r is not null)!;
}

/// Focus and keys: rules 16 and 17 in the shell.
public sealed class KeyboardTests
{
    private FakeClock _clock = null!;
    private FakePlatform _platform = null!;
    private Automation _engine = null!;
    private FakeElement _editor = null!;
    private string _app = "";

    [SetUp]
    public void SetUp()
    {
        _clock = new FakeClock();
        _platform = new FakePlatform(_clock);
        _editor = new FakeElement(Role.Textbox, "Text editor", "editor") { Value = "" };
        _platform.Window = new FakeElement(Role.Window, "Main").Add(_editor);
        _engine = new Automation(_platform, _platform, _clock);
        _app = _engine.Launch("fixture", [], null).AppId;
    }

    [Test]
    public void Press_focuses_the_match_then_sends_the_chord_with_Mod_resolved()
    {
        var r = _engine.Press(_app, new Selector(TestId: "editor"), "Mod+A", 5000);
        Assert.Multiple(() =>
        {
            Assert.That(r, Is.EqualTo(new ActionResult(Route.Keys, Effect.Unverified)));
            Assert.That(_editor.Focused, Is.True);
            Assert.That(_platform.Keys, Is.EqualTo(new[] { "press Control+A" }), "Mod is Control on a Control platform");
        });
    }

    [Test]
    public void A_match_that_has_the_focus_is_not_focused_again()
    {
        _editor.Focused = true;
        _engine.Type(_app, new Selector(TestId: "editor"), "hi", 5000);
        Assert.That(_platform.Keys, Is.EqualTo(new[] { "type hi" }));
        Assert.That(_clock.Sleeps, Is.Zero);
    }

    [Test]
    public void Keys_without_a_selector_are_refused_at_once_when_another_app_has_the_focus()
    {
        _platform.Focus = new FocusedWindow(7, new FakeWindowId());
        var before = _clock.Now;
        var e = Assert.Throws<DriverException>(() => _engine.Type(_app, null, "stray", null))!;
        Assert.Multiple(() =>
        {
            Assert.That(e.Kind, Is.EqualTo(ErrorKind.NotFocused));
            Assert.That(e.Hint, Does.Contain("locator.focus"));
            Assert.That(_platform.Keys, Is.Empty);
            Assert.That(_clock.Now, Is.EqualTo(before));
        });
    }

    [Test]
    public void Focus_that_the_platform_does_not_confirm_is_refused_after_the_effect_window()
    {
        _platform.Focus = new FocusedWindow(7, new FakeWindowId()); // foreground lock: the other app stays in front
        var e = Assert.Throws<DriverException>(() => _engine.Press(_app, new Selector(TestId: "editor"), "Enter", 5000))!;
        Assert.Multiple(() =>
        {
            Assert.That(e.Kind, Is.EqualTo(ErrorKind.NotFocused));
            Assert.That(_platform.Keys, Is.Empty, "no keys after an unconfirmed focus");
            Assert.That(_clock.Now - TimeSpan.FromSeconds(100), Is.LessThan(TimeSpan.FromSeconds(2)), "within the effect window, not the whole deadline");
        });
    }

    [Test]
    public void A_character_is_not_a_key_name()
    {
        Assert.Throws<InvalidParamsException>(() => _engine.Press(_app, null, "ф", null));
        Assert.That(_platform.Keys, Is.Empty);
    }
}

/// Chord grammar (rule 17): keys by their Latin label.
public sealed class ChordTests
{
    [TestCase("Enter", KeyModifiers.None, Key.Enter)]
    [TestCase("a", KeyModifiers.None, Key.A)]
    [TestCase("A", KeyModifiers.None, Key.A)]
    [TestCase("Control+Shift+ArrowLeft", KeyModifiers.Control | KeyModifiers.Shift, Key.ArrowLeft)]
    [TestCase("ctrl+s", KeyModifiers.Control, Key.S)]
    [TestCase("Mod+1", KeyModifiers.Mod, Key.D1)]
    [TestCase("Alt+F4", KeyModifiers.Alt, Key.F4)]
    [TestCase("F24", KeyModifiers.None, Key.F24)]
    public void Parses(string text, KeyModifiers mods, Key key) =>
        Assert.That(Chord.Parse(text), Is.EqualTo(new Chord(mods, key)));

    [TestCase("")]
    [TestCase("ф")]
    [TestCase("Mod+ф")]
    [TestCase("é")]
    [TestCase("Control+")]
    [TestCase("Control")]
    [TestCase("Hyper+A")]
    [TestCase("F25")]
    [TestCase("+")]
    public void Refuses(string text) => Assert.Throws<InvalidParamsException>(() => Chord.Parse(text));

    [Test]
    public void Mod_is_the_platform_shortcut_modifier()
    {
        var chord = Chord.Parse("Mod+Shift+Z");
        Assert.Multiple(() =>
        {
            Assert.That(Decisions.Resolve(chord, ModifierKey.Control), Is.EqualTo(new Chord(KeyModifiers.Control | KeyModifiers.Shift, Key.Z)));
            Assert.That(Decisions.Resolve(chord, ModifierKey.Command), Is.EqualTo(new Chord(KeyModifiers.Meta | KeyModifiers.Shift, Key.Z)));
            Assert.That(Chord.Parse("Mod+1").ToString(), Is.EqualTo("Mod+1"));
        });
    }
}
