using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Engine.Tests;

/// The pure core: no platform, no clock.
public sealed class DecisionsTests
{
    private static RawNode N(Role role, string? name = null, string? testId = null, string? value = null, bool? enabled = null, bool? offscreen = null) =>
        new() { Id = new FakeId(new FakeElement(role)), Role = role, Name = name, TestId = testId, Value = value, Enabled = enabled, Offscreen = offscreen };

    [Test]
    public void Selector_fields_combine_with_and()
    {
        var save = N(Role.Button, "Save", "save");
        Assert.Multiple(() =>
        {
            Assert.That(Decisions.Matches(new Selector(Role: Role.Button), save), Is.True);
            Assert.That(Decisions.Matches(new Selector(Role: Role.Button, Name: "Save"), save), Is.True);
            Assert.That(Decisions.Matches(new Selector(Role: Role.Checkbox, Name: "Save"), save), Is.False);
            Assert.That(Decisions.Matches(new Selector(TestId: "save", Name: "Cancel"), save), Is.False);
        });
    }

    [Test]
    public void Name_and_testId_are_exact()
    {
        var save = N(Role.Button, "Save", "save");
        Assert.Multiple(() =>
        {
            Assert.That(Decisions.Matches(new Selector(Name: "save"), save), Is.False, "case matters");
            Assert.That(Decisions.Matches(new Selector(Name: "Sav"), save), Is.False, "no substring");
            Assert.That(Decisions.Matches(new Selector(TestId: "Save"), save), Is.False);
        });
    }

    [Test]
    public void Text_is_a_case_sensitive_substring_of_name_or_value()
    {
        var item = N(Role.Listitem, "Part 0001");
        var box = N(Role.Textbox, "Text editor", value: "hello world");
        Assert.Multiple(() =>
        {
            Assert.That(Decisions.Matches(new Selector(Text: "Part "), item), Is.True);
            Assert.That(Decisions.Matches(new Selector(Text: "part "), item), Is.False);
            Assert.That(Decisions.Matches(new Selector(Text: "lo wo"), box), Is.True);
            Assert.That(Decisions.Matches(new Selector(Text: "editor"), box), Is.True);
            Assert.That(Decisions.Matches(new Selector(Text: "x"), N(Role.Button)), Is.False, "unread name/value never match");
        });
    }

    [Test]
    public void FindAll_walks_every_window_in_document_order()
    {
        var w1 = N(Role.Window, "A");
        w1.Children.Add(N(Role.Button, "1"));
        w1.Children[0].Children.Add(N(Role.Button, "2"));
        var w2 = N(Role.Window, "B");
        w2.Children.Add(N(Role.Button, "3"));
        var found = Decisions.FindAll(new Selector(Role: Role.Button), new RawTree("app", [w1, w2]));
        Assert.That(found.Select(n => n.Name), Is.EqualTo(new[] { "1", "2", "3" }));
    }

    [Test]
    public void ReadSpec_of_a_role_only_selector_reads_only_roles() =>
        Assert.That(Decisions.Needs(new Selector(Role: Role.Button)), Is.EqualTo(ReadField.None));

    [Test]
    public void ReadSpec_of_text_reads_name_and_value() =>
        Assert.That(Decisions.Needs(new Selector(Text: "x")), Is.EqualTo(ReadField.Name | ReadField.Value));

    [Test]
    public void Strict_with_zero_matches_waits() =>
        Assert.That(Decisions.DecideAction([]), Is.TypeOf<ActionDecision.Wait>());

    [Test]
    public void Strict_with_one_match_acts()
    {
        var b = N(Role.Button, "Save", enabled: true, offscreen: false);
        Assert.That(Decisions.DecideAction([b]), Is.EqualTo(new ActionDecision.Act(b)));
    }

    [Test]
    public void Strict_with_two_matches_fails_with_candidates()
    {
        var d = Decisions.DecideAction([N(Role.Button, "A", "a"), N(Role.Button, "B", "b")]);
        Assert.That(d, Is.TypeOf<ActionDecision.Strict>());
        Assert.That(((ActionDecision.Strict)d).Candidates.Select(c => c.TestId), Is.EqualTo(new[] { "a", "b" }));
    }

    [Test]
    public void Candidates_are_capped_at_five()
    {
        var many = Enumerable.Range(0, 9).Select(i => N(Role.Button, "b" + i)).ToList();
        Assert.That(((ActionDecision.Strict)Decisions.DecideAction(many)).Candidates, Has.Count.EqualTo(5));
    }

    [Test]
    public void Disabled_or_offscreen_match_waits()
    {
        Assert.That(Decisions.DecideAction([N(Role.Button, enabled: false)]), Is.TypeOf<ActionDecision.Wait>());
        Assert.That(Decisions.DecideAction([N(Role.Button, offscreen: true)]), Is.TypeOf<ActionDecision.Wait>());
    }

    [Test]
    public void Expect_hidden_passes_on_zero_or_all_offscreen()
    {
        Assert.That(Decisions.DecideExpect(Condition.Hidden, null, []), Is.TypeOf<ExpectDecision.Pass>());
        Assert.That(Decisions.DecideExpect(Condition.Hidden, null, [N(Role.Button, offscreen: true), N(Role.Button, offscreen: true)]), Is.TypeOf<ExpectDecision.Pass>());
        Assert.That(Decisions.DecideExpect(Condition.Hidden, null, [N(Role.Button, offscreen: false)]), Is.TypeOf<ExpectDecision.Wait>());
    }

    [Test]
    public void Expect_visible_enabled_text_are_strict()
    {
        RawNode[] two = [N(Role.Button), N(Role.Button)];
        foreach (var c in new[] { Condition.Visible, Condition.Enabled, Condition.Text })
            Assert.That(Decisions.DecideExpect(c, "x", two), Is.TypeOf<ExpectDecision.Strict>(), c.ToString());
        Assert.That(Decisions.DecideExpect(Condition.Count, "2", two), Is.TypeOf<ExpectDecision.Pass>());
    }

    [Test]
    public void Expect_text_compares_name_or_value()
    {
        Assert.That(Decisions.DecideExpect(Condition.Text, "Saved: x", [N(Role.Text, "Saved: x")]), Is.TypeOf<ExpectDecision.Pass>());
        Assert.That(Decisions.DecideExpect(Condition.Text, "Saved: x", [N(Role.Text, value: "Saved: x")]), Is.TypeOf<ExpectDecision.Pass>());
        Assert.That(Decisions.DecideExpect(Condition.Text, "Saved", [N(Role.Text, "Saved: x")]), Is.TypeOf<ExpectDecision.Wait>(), "equality, not substring");
    }

    [Test]
    public void Count_expected_must_be_a_number() =>
        Assert.Throws<InvalidParamsException>(() => Decisions.DecideExpect(Condition.Count, "two", []));

    [Test]
    public void Proof_holds_only_on_the_expected_state()
    {
        var id = new FakeId(new FakeElement(Role.Checkbox));
        var proof = new Proof(id, ProofField.Checked, "true");
        Assert.Multiple(() =>
        {
            Assert.That(Decisions.ProofHolds(proof, new RawNode { Id = id, Role = Role.Checkbox, Checked = true }), Is.True);
            Assert.That(Decisions.ProofHolds(proof, new RawNode { Id = id, Role = Role.Checkbox, Checked = false }), Is.False);
            Assert.That(Decisions.ProofHolds(proof, new RawNode { Id = id, Role = Role.Checkbox }), Is.False, "unknown is not proof");
            var value = new Proof(id, ProofField.Value, "abc");
            Assert.That(Decisions.ProofHolds(value, new RawNode { Id = id, Role = Role.Textbox, Value = "abc" }), Is.True);
            Assert.That(Decisions.ProofHolds(value, new RawNode { Id = id, Role = Role.Textbox, Value = "ab" }), Is.False);
        });
    }
}
