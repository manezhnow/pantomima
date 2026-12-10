using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Engine;

/// What to do after one read of the app, for an action (click, fill).
public abstract record ActionDecision
{
    private ActionDecision() { }

    /// Exactly one actionable match.
    public sealed record Act(RawNode Target) : ActionDecision;

    /// More than one match: fail at once.
    public sealed record Strict(IReadOnlyList<Candidate> Candidates) : ActionDecision;

    /// Not yet: zero matches, or the one match is disabled or offscreen.
    public sealed record Wait(Observation Seen) : ActionDecision;
}

/// What to do after one read, for `locator.expect`.
public abstract record ExpectDecision
{
    private ExpectDecision() { }

    public sealed record Pass : ExpectDecision;

    public sealed record Strict(IReadOnlyList<Candidate> Candidates) : ExpectDecision;

    public sealed record Wait(Observation Seen) : ExpectDecision;
}

/// The pure decision core: functions of read data only. No OS, no clock.
public static class Decisions
{
    public const int MaxCandidates = 5;

    /// True when `node` satisfies every field of `selector` (AND). `name`/`testId` exact, `text` a
    /// case-sensitive substring of name or value.
    public static bool Matches(Selector selector, RawNode node)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentNullException.ThrowIfNull(node);
        if (selector.Role is { } role && node.Role != role) return false;
        if (selector.Name is { } name && !string.Equals(node.Name, name, StringComparison.Ordinal)) return false;
        if (selector.TestId is { } id && !string.Equals(node.TestId, id, StringComparison.Ordinal)) return false;
        if (selector.Text is { } text
            && !(node.Name?.Contains(text, StringComparison.Ordinal) ?? false)
            && !(node.Value?.Contains(text, StringComparison.Ordinal) ?? false))
            return false;
        if (selector.Has is { } has && !HasDescendant(has, node)) return false;
        return true;
    }

    /// Whether any descendant of `node` (on screen or not) matches `has`.
    private static bool HasDescendant(Selector has, RawNode node)
    {
        var stack = new Stack<RawNode>(node.Children);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (Matches(has, n)) return true;
            foreach (var c in n.Children) stack.Push(c);
        }
        return false;
    }

    /// Every node of every window that matches, in document order.
    public static List<RawNode> FindAll(Selector selector, RawTree tree)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentNullException.ThrowIfNull(tree);
        var found = new List<RawNode>();
        var stack = new Stack<RawNode>();
        if (selector.Within is null)
        {
            for (var i = tree.Windows.Count - 1; i >= 0; i--) stack.Push(tree.Windows[i]);
        }
        else
        {
            // Inside the one parent: its descendants, not the parent itself.
            if (ScopeOf(selector, tree) is not Scope.One one) return found;
            for (var i = one.Parent.Children.Count - 1; i >= 0; i--) stack.Push(one.Parent.Children[i]);
        }
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (Matches(selector, n)) found.Add(n);
            for (var i = n.Children.Count - 1; i >= 0; i--) stack.Push(n.Children[i]);
        }
        return found;
    }

    /// Where a selector with `within` searches: the one on-screen match of the parent, no parent yet
    /// (wait), or several on screen (strict, naming the parent). Hidden copies do not count when one
    /// is on screen (see <see cref="Visible"/>).
    public abstract record Scope
    {
        private Scope()
        {
        }

        public sealed record One(RawNode Parent) : Scope;

        public sealed record None(Selector Parent) : Scope;

        public sealed record Strict(Selector Parent, IReadOnlyList<Candidate> Candidates) : Scope;
    }

    /// The scope of a selector's `within`; null for a selector without one.
    public static Scope? ScopeOf(Selector selector, RawTree tree)
    {
        ArgumentNullException.ThrowIfNull(selector);
        if (selector.Within is not { } parent) return null;
        if (ScopeOf(parent, tree) is Scope.Strict s) return s;
        var parents = Visible(FindAll(parent, tree));
        return parents.Count switch
        {
            0 => new Scope.None(parent),
            1 => new Scope.One(parents[0]),
            _ => new Scope.Strict(parent, Candidates(parents)),
        };
    }

    /// The fields a selector needs to be decided: role is always read; `text` needs name and value.
    public static ReadField Needs(Selector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        var f = ReadField.None;
        if (selector.Name is not null) f |= ReadField.Name;
        if (selector.TestId is not null) f |= ReadField.TestId;
        if (selector.Text is not null) f |= ReadField.Name | ReadField.Value;
        // The parent must be the one on screen, and a strict parent names its candidates.
        if (selector.Within is { } parent) f |= Needs(parent) | ReadField.Offscreen | ReadField.Name | ReadField.TestId;
        if (selector.Has is { } has) f |= Needs(has);
        return f;
    }

    /// The part of a selector the OS can filter on in the app's process (role, name, testId), or null
    /// when nothing is left. `text` stays with the engine: no OS filters substrings.
    public static Selector? FilterOf(Selector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        // A scoped read needs the parent and its subtree: no OS filter (it would drop the parent).
        // So does `has`: the filter would drop the descendants it looks for.
        if (selector.Within is not null || selector.Has is not null) return null;
        var f = selector with { Text = null };
        return f.IsEmpty ? null : f;
    }

    /// The read of a locator (count, click, fill, expect): the fields it needs, filtered in the app's
    /// process, with off-screen rows left unread.
    public static ReadSpec LocatorSpec(Selector selector, ReadField fields) =>
        new(fields) { Filter = FilterOf(selector), ContentUnread = true };

    // --- probes ----------------------------------------------------------------------------------

    /// What `expect text` probes when the match's name and value are not the text: the selected
    /// option (a combobox shows it, but its name is its label), then the text content.
    public static IReadOnlyList<ProbeQuery> TextProbes { get; } = [ProbeQuery.SelectedItems, ProbeQuery.Text];

    /// Whether probed text is the expected text: one selected item, or the content, equal to it.
    public static bool ProbedTextMatches(string? expected, IEnumerable<Observed> probed)
    {
        ArgumentNullException.ThrowIfNull(probed);
        return expected is not null && probed.Any(o => o.Values.Count == 1 && string.Equals(o.Values[0], expected, StringComparison.Ordinal));
    }

    // --- the pointer -----------------------------------------------------------------------------

    /// Where a pointer click goes: the centre of the element's bounds, or null when it has no visible
    /// bounds (not read, or empty: a hidden copy). Never a guess (rule 16).
    public static (int X, int Y)? ClickPoint(Bounds? bounds) =>
        bounds is { IsEmpty: false } b ? ((int)Math.Floor(b.X + b.W / 2), (int)Math.Floor(b.Y + b.H / 2)) : null;

    /// Whether a delivered route whose proof did not hold may be repeated by a pointer click (rule
    /// 14, "success without effect"): only a route a second try cannot overdo. Select is idempotent;
    /// Expand carries the state it wants in its proof, and the repeat runs only while that state is
    /// still not there. Invoke and Toggle are not idempotent (a late effect plus the repeat would act
    /// twice), and a click cannot type a value.
    public static bool RepeatsByPointer(Delivered delivered)
    {
        ArgumentNullException.ThrowIfNull(delivered);
        return delivered.Proofs.Count > 0 && delivered.Route is Route.Select or Route.Expand;
    }

    /// The fields a pointer click reads with its target: the state <see cref="PointerProof"/> predicts from.
    public const ReadField PointerNeeds = ReadField.Bounds | ReadField.Checked | ReadField.Selected;

    /// What a pointer click on `target` must change, predicted from the target's state read before the
    /// click: a toggle flips, an unselected item becomes selected. Null when the target has neither
    /// state; then no re-read can prove the click and its effect stays unverified (the caller reads it back).
    public static Proof? PointerProof(RawNode target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Checked is { } c) return new Proof(target.Id, ProofField.Checked, Bool(!c));
        if (target.Selected == false) return new Proof(target.Id, ProofField.Selected, "true");
        return null;
    }

    // --- virtualizing containers (IItemLookup) ---------------------------------------------------

    /// An item lookup needs something an item is found by: its name or testId.
    public static bool CanLookUp(Selector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        // A scoped item would need a container inside the parent; not looked up (yet).
        return selector.Within is null && selector.Has is null && (selector.Name is not null || selector.TestId is not null);
    }

    /// Whether a lookup in the item containers is worth it for this selector. A platform that finds items off
    /// screen without scrolling looks for anything named; one that cannot (macOS: fact
    /// mac.ax.offscreen-text-needs-view) only for a selector of an item role, so that an element that is
    /// simply absent is not looked for page by page in every table, nor refused as off screen.
    public static bool LooksUpItems(Selector selector, IItemLookup items)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentNullException.ThrowIfNull(items);
        return CanLookUp(selector) && (items.FindsOffScreen || selector.Role is { } r && ReadSpec.IsRow(r));
    }

    /// `{role: row}` or `{role: listitem}` and nothing else: what a container's item count answers.
    public static bool CountsItems(Selector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return selector.Role is { } r && ReadSpec.IsRow(r) && selector.Name is null && selector.TestId is null && selector.Text is null && selector.Has is null && selector.Within is null;
    }

    /// The virtualizing containers of a read, in document order.
    public static List<RawNode> Containers(RawTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var found = new List<RawNode>();
        var stack = new Stack<RawNode>();
        for (var i = tree.Windows.Count - 1; i >= 0; i--) stack.Push(tree.Windows[i]);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n.ItemContainer == true) found.Add(n);
            for (var i = n.Children.Count - 1; i >= 0; i--) stack.Push(n.Children[i]);
        }
        return found;
    }

    /// Whether an action should look in the containers: nothing matches yet, or the one match is off
    /// screen (realized but scrolled away).
    public static bool ShouldLookUp(IReadOnlyList<RawNode> matches)
    {
        ArgumentNullException.ThrowIfNull(matches);
        return matches.Count == 0 || (matches.Count == 1 && !IsOnScreen(matches[0]));
    }

    /// `count` over a read with virtualizing containers: the realized matches of a container whose items
    /// match (they are of the selector's role) are replaced by the container's item count. A match belongs
    /// to its nearest container only, so nested containers never count it twice; a container whose count is
    /// below the matches it shows does not count them (a list without a Grid pattern reads 0 rows in UIA).
    public static int CountWithItems(Selector selector, RawTree tree, IReadOnlyDictionary<RawNode, int> itemCounts)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(itemCounts);
        var matches = FindAll(selector, tree).ToHashSet(ReferenceEqualityComparer.Instance);
        var own = new Dictionary<RawNode, int>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(RawNode Node, RawNode? Container)>();
        for (var i = tree.Windows.Count - 1; i >= 0; i--) stack.Push((tree.Windows[i], null));
        while (stack.Count > 0)
        {
            var (n, container) = stack.Pop();
            if (container is not null && matches.Contains(n)) own[container] = own.GetValueOrDefault(container) + 1;
            var next = itemCounts.ContainsKey(n) ? n : container;
            for (var i = n.Children.Count - 1; i >= 0; i--) stack.Push((n.Children[i], next));
        }
        var total = matches.Count;
        foreach (var (container, count) in itemCounts)
            if (own.TryGetValue(container, out var shown) && count >= shown) total += count - shown;
        return total;
    }

    /// What an action reads: the selector's needs, actionability, and name/testId for candidates.
    public static ReadField ActionNeeds(Selector selector) =>
        Needs(selector) | ReadField.Enabled | ReadField.Offscreen | ReadField.Name | ReadField.TestId;

    /// Resolves `Mod` to the platform's shortcut modifier: an adapter only ever sees concrete modifiers.
    public static Chord Resolve(Chord chord, ModifierKey primary)
    {
        ArgumentNullException.ThrowIfNull(chord);
        if (!chord.Modifiers.HasFlag(KeyModifiers.Mod)) return chord;
        var concrete = primary == ModifierKey.Command ? KeyModifiers.Meta : KeyModifiers.Control;
        return chord with { Modifiers = (chord.Modifiers & ~KeyModifiers.Mod) | concrete };
    }

    public static ReadField ExpectNeeds(Selector selector, Condition condition) => condition switch
    {
        Condition.Visible or Condition.Hidden => Needs(selector) | ReadField.Offscreen | ReadField.Name | ReadField.TestId,
        Condition.Enabled => Needs(selector) | ReadField.Enabled | ReadField.Offscreen | ReadField.Name | ReadField.TestId,
        Condition.Text => Needs(selector) | ReadField.Name | ReadField.Value | ReadField.Offscreen | ReadField.TestId,
        _ => Needs(selector),
    };

    /// Unknown (not read, or not reported by the OS) counts as enabled and on screen.
    public static bool IsEnabled(RawNode n) => n.Enabled ?? true;

    public static bool IsOnScreen(RawNode n) => !(n.Offscreen ?? false);

    /// The matches that strictness and actions look at. Several matches: only those on screen. WPF
    /// apps keep hidden copies of other tabs and charts next to the visible element, offscreen with
    /// empty bounds (fact win.uia.raw-view-only-content); a user sees one element, so the selector
    /// means that one. One match stays as it is, on screen or not (an item to realize, a wait).
    /// When several are on screen by their bounds and the platform says some of them are off screen,
    /// those go too: a collapsed WPF copy keeps the bounds it had (fact win.wpf.collapsed-stale-bounds).
    /// The platform's flag alone never hides a match, since it can be wrong the other way
    /// (win.uia.raw-view-only-content).
    public static IReadOnlyList<RawNode> Visible(IReadOnlyList<RawNode> matches)
    {
        ArgumentNullException.ThrowIfNull(matches);
        if (matches.Count <= 1) return matches;
        var shown = matches.Where(IsOnScreen).ToList();
        if (shown.Count <= 1) return shown;
        var reported = shown.Where(n => n.ReportedOffscreen != true).ToList();
        return reported.Count > 0 ? reported : shown;
    }

    public static ActionDecision DecideAction(IReadOnlyList<RawNode> all)
    {
        ArgumentNullException.ThrowIfNull(all);
        var matches = Visible(all);
        if (matches.Count == 0 && all.Count > 1) return new ActionDecision.Wait(Observe(all, $"{all.Count} matches, none on screen"));
        if (matches.Count > 1) return new ActionDecision.Strict(Candidates(matches));
        if (matches.Count == 0) return new ActionDecision.Wait(Observe(matches, "no element matches the selector"));
        var only = matches[0];
        if (!IsEnabled(only)) return new ActionDecision.Wait(Observe(matches, "the only match is disabled"));
        if (!IsOnScreen(only)) return new ActionDecision.Wait(Observe(matches, "the only match is offscreen"));
        return new ActionDecision.Act(only);
    }

    public static ExpectDecision DecideExpect(Condition condition, string? expected, IReadOnlyList<RawNode> matches)
    {
        ArgumentNullException.ThrowIfNull(matches);
        switch (condition)
        {
            case Condition.Hidden:
                return matches.All(m => !IsOnScreen(m))
                    ? new ExpectDecision.Pass()
                    : new ExpectDecision.Wait(Observe(matches, $"{matches.Count(IsOnScreen)} match(es) on screen"));
            case Condition.Count:
                var want = ParseCount(expected);
                return matches.Count == want
                    ? new ExpectDecision.Pass()
                    : new ExpectDecision.Wait(Observe(matches, $"count is {matches.Count}, expected {want}"));
        }

        // visible, enabled, text: about the single match, on screen when there are several.
        var all = matches;
        matches = Visible(all);
        if (matches.Count == 0 && all.Count > 1) return new ExpectDecision.Wait(Observe(all, $"{all.Count} matches, none on screen"));
        if (matches.Count > 1) return new ExpectDecision.Strict(Candidates(matches));
        if (matches.Count == 0) return new ExpectDecision.Wait(Observe(matches, "no element matches the selector"));
        var n = matches[0];
        return condition switch
        {
            Condition.Visible => IsOnScreen(n)
                ? new ExpectDecision.Pass()
                : new ExpectDecision.Wait(Observe(matches, "the match is offscreen")),
            Condition.Enabled => IsEnabled(n)
                ? new ExpectDecision.Pass()
                : new ExpectDecision.Wait(Observe(matches, "the match is disabled")),
            Condition.Text => n.Name == expected || n.Value == expected
                ? new ExpectDecision.Pass()
                : new ExpectDecision.Wait(Observe(matches, $"text is \"{n.Value ?? n.Name}\", expected \"{expected}\"")),
            _ => throw new ArgumentOutOfRangeException(nameof(condition)),
        };
    }

    /// `expected` of the `count` condition: a non-negative integer as a string.
    public static int ParseCount(string? expected) =>
        int.TryParse(expected, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
            ? n
            : throw new InvalidParamsException("expected must be a non-negative integer for the count condition");

    /// `expected` is required for `text` and `count`.
    public static void ValidateExpect(Condition condition, string? expected)
    {
        if (condition == Condition.Count) ParseCount(expected);
        if (condition == Condition.Text && expected is null) throw new InvalidParamsException("expected is required for the text condition");
    }

    public static bool ProofHolds(Proof proof, RawNode fresh)
    {
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(fresh);
        return proof.Field switch
        {
            ProofField.Checked => fresh.Checked is { } c && Bool(c) == proof.Expected,
            ProofField.Selected => fresh.Selected is { } s && Bool(s) == proof.Expected,
            ProofField.Expanded => fresh.Expanded is { } e && Bool(e) == proof.Expected,
            ProofField.Focused => fresh.Focused is { } f && Bool(f) == proof.Expected,
            ProofField.Value => string.Equals(fresh.Value, proof.Expected, StringComparison.Ordinal),
            _ => false,
        };
    }

    /// The read a proof needs.
    public static ReadSpec ProofSpec(Proof proof)
    {
        ArgumentNullException.ThrowIfNull(proof);
        return new ReadSpec(proof.Field switch
        {
            ProofField.Checked => ReadField.Checked,
            ProofField.Selected => ReadField.Selected,
            ProofField.Expanded => ReadField.Expanded,
            ProofField.Focused => ReadField.Focused,
            _ => ReadField.Value,
        });
    }

    public static string Bool(bool b) => b ? "true" : "false";

    /// A selector that picks `target` alone in `tree` under the action rules (on-screen copies win), or
    /// null. Tried in order: testId, role and testId, role and name; then the same, or the role alone,
    /// within the nearest ancestor that one of those picks alone. Pure; the tree must be a full read
    /// (an OS-filtered read hides the nodes that would make a selector ambiguous).
    public static Selector? UniqueSelector(RawNode target, RawTree tree)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(tree);
        foreach (var s in OwnSelectors(target))
            if (PicksOnly(s, target, tree)) return s;
        var parents = Parents(tree);
        for (var a = parents.GetValueOrDefault(target); a is not null; a = parents.GetValueOrDefault(a))
        {
            if (OwnSelectors(a).FirstOrDefault(s => PicksOnly(s, a, tree)) is not { } scope) continue;
            foreach (var inner in OwnSelectors(target).Concat([new Selector(target.Role)]))
            {
                var s = inner with { Within = scope };
                if (PicksOnly(s, target, tree)) return s;
            }
        }
        return null;
    }

    // A list, not an iterator: compiled iterators read Environment.CurrentManagedThreadId (rule 2).
    private static List<Selector> OwnSelectors(RawNode n)
    {
        var own = new List<Selector>(3);
        if (!string.IsNullOrEmpty(n.TestId))
        {
            own.Add(new Selector(TestId: n.TestId));
            own.Add(new Selector(n.Role, TestId: n.TestId));
        }
        if (!string.IsNullOrEmpty(n.Name)) own.Add(new Selector(n.Role, n.Name));
        return own;
    }

    private static bool PicksOnly(Selector s, RawNode target, RawTree tree) =>
        Visible(FindAll(s, tree)) is [var only] && ReferenceEquals(only, target);

    private static Dictionary<RawNode, RawNode> Parents(RawTree tree)
    {
        var parents = new Dictionary<RawNode, RawNode>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<RawNode>(tree.Windows);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            foreach (var c in n.Children)
            {
                parents[c] = n;
                stack.Push(c);
            }
        }
        return parents;
    }

    public static IReadOnlyList<Candidate> Candidates(IEnumerable<RawNode> matches) =>
        matches.Take(MaxCandidates).Select(ToCandidate).ToList();

    public static Candidate ToCandidate(RawNode n)
    {
        ArgumentNullException.ThrowIfNull(n);
        return new Candidate(n.Role, n.Name, n.TestId) { Value = n.Value, Enabled = n.Enabled, Offscreen = n.Offscreen };
    }

    public static Observation Observe(IReadOnlyList<RawNode> matches, string reason) =>
        new(matches.Count, Candidates(matches), reason);
}
