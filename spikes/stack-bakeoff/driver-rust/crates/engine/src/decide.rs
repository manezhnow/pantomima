//! Pure decisions over read nodes: matching, strictness, actionability, expectations and proofs.
//! No platform, no clock: every function here is a function of its arguments.

use spike_model::{Candidate, Condition, DomainError, ErrorKind, Observation, ObservedNode, Prop, Selector};
use spike_ports::{AppTree, NodeId, Proof, PropSet, RawNode, StateValue};

/// Most candidates a `strict` error lists.
pub const MAX_CANDIDATES: usize = 5;

/// Whether one node satisfies every field of the selector.
pub fn matches(sel: &Selector, n: &RawNode) -> bool {
    if sel.role.is_some_and(|r| r != n.role) {
        return false;
    }
    if sel.name.as_ref().is_some_and(|want| n.name.as_ref() != Some(want)) {
        return false;
    }
    if sel.test_id.as_ref().is_some_and(|want| n.test_id.as_ref() != Some(want)) {
        return false;
    }
    if let Some(t) = &sel.text {
        let hit = |s: &Option<String>| s.as_deref().is_some_and(|s| s.contains(t.as_str()));
        if !hit(&n.name) && !hit(&n.value) {
            return false;
        }
    }
    true
}

/// Every node of every window that matches, in document order.
pub fn find<'a>(tree: &'a AppTree, sel: &Selector) -> Vec<&'a RawNode> {
    let mut out = Vec::new();
    let mut stack: Vec<&RawNode> = tree.windows.iter().rev().collect();
    while let Some(n) = stack.pop() {
        if matches(sel, n) {
            out.push(n);
        }
        stack.extend(n.children.iter().rev());
    }
    out
}

/// The properties a selector needs read, and nothing else (a role-only selector reads roles only).
pub fn props_for(sel: &Selector) -> PropSet {
    let mut p = PropSet::EMPTY;
    if sel.name.is_some() || sel.text.is_some() {
        p = p.with(Prop::Name);
    }
    if sel.test_id.is_some() {
        p = p.with(Prop::TestId);
    }
    if sel.text.is_some() {
        p = p.with(Prop::Value);
    }
    p
}

/// What an action additionally needs to judge actionability.
pub fn props_for_action() -> PropSet {
    PropSet::EMPTY.with(Prop::Enabled).with(Prop::Offscreen)
}

/// One step of a wait loop.
#[derive(Debug, Clone, PartialEq)]
pub enum Step<T> {
    Done(T),
    /// Not yet; the reason goes into the timeout's last observation.
    Wait(String),
    /// Fail now, without waiting (a strict violation).
    Fail(DomainError),
}

fn candidate(n: &RawNode) -> Candidate {
    Candidate { role: n.role, name: n.name.clone(), test_id: n.test_id.clone() }
}

pub fn strict_error(sel: &Selector, found: &[&RawNode]) -> DomainError {
    let mut e = DomainError::new(
        ErrorKind::Strict,
        format!("selector {sel} matches {} elements; it must match exactly one", found.len()),
    )
    .with_hint("add name, testId or role to the selector so that it matches one element");
    e.candidates = Some(found.iter().take(MAX_CANDIDATES).map(|n| candidate(n)).collect());
    e
}

fn is_enabled(n: &RawNode) -> bool {
    n.enabled.unwrap_or(true)
}

fn is_offscreen(n: &RawNode) -> bool {
    n.offscreen.unwrap_or(false)
}

/// Click and fill: exactly one match, enabled and on screen. More than one fails at once.
pub fn decide_action(sel: &Selector, found: &[&RawNode]) -> Step<NodeId> {
    match found {
        [] => Step::Wait("an element that matches".into()),
        [n] if !is_enabled(n) => Step::Wait("the element to be enabled".into()),
        [n] if is_offscreen(n) => Step::Wait("the element to be on screen".into()),
        [n] => Step::Done(n.id),
        many => Step::Fail(strict_error(sel, many)),
    }
}

/// A `locator.expect` condition with its expected value parsed.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Expectation {
    Visible,
    Hidden,
    Enabled,
    Text(String),
    Count(usize),
}

impl Expectation {
    pub fn parse(condition: Condition, expected: Option<&str>) -> Result<Expectation, String> {
        Ok(match condition {
            Condition::Visible => Expectation::Visible,
            Condition::Hidden => Expectation::Hidden,
            Condition::Enabled => Expectation::Enabled,
            Condition::Text => Expectation::Text(expected.ok_or("condition \"text\" needs \"expected\"")?.to_string()),
            Condition::Count => {
                let raw = expected.ok_or("condition \"count\" needs \"expected\"")?;
                Expectation::Count(
                    raw.trim().parse().map_err(|_| format!("\"expected\" must be a whole number, got {raw:?}"))?,
                )
            }
        })
    }

    /// What reading this condition needs beyond the selector.
    pub fn props(&self) -> PropSet {
        match self {
            Expectation::Visible | Expectation::Hidden => PropSet::EMPTY.with(Prop::Offscreen),
            Expectation::Enabled => PropSet::EMPTY.with(Prop::Enabled),
            Expectation::Text(_) => PropSet::EMPTY.with(Prop::Name).with(Prop::Value),
            Expectation::Count(_) => PropSet::EMPTY,
        }
    }
}

/// One evaluation of an expectation over the current matches.
pub fn decide_expect(sel: &Selector, exp: &Expectation, found: &[&RawNode]) -> Step<()> {
    let single = |found: &[&RawNode], check: &dyn Fn(&RawNode) -> Result<(), String>| match found {
        [] => Step::Wait("an element that matches".into()),
        [n] => match check(n) {
            Ok(()) => Step::Done(()),
            Err(why) => Step::Wait(why),
        },
        many => Step::Fail(strict_error(sel, many)),
    };
    match exp {
        Expectation::Visible => single(found, &|n| match is_offscreen(n) {
            false => Ok(()),
            true => Err("the element to be on screen".into()),
        }),
        Expectation::Enabled => single(found, &|n| match is_enabled(n) {
            true => Ok(()),
            false => Err("the element to be enabled".into()),
        }),
        Expectation::Text(want) => single(found, &|n| {
            if n.name.as_ref() == Some(want) || n.value.as_ref() == Some(want) {
                Ok(())
            } else {
                Err(format!("name or value to equal {want:?}"))
            }
        }),
        Expectation::Hidden => {
            if found.iter().all(|n| is_offscreen(n)) {
                Step::Done(())
            } else {
                Step::Wait("no element on screen to match".into())
            }
        }
        Expectation::Count(want) => {
            if found.len() == *want {
                Step::Done(())
            } else {
                Step::Wait(format!("{want} elements to match"))
            }
        }
    }
}

/// What a timeout reports as the last thing seen.
pub fn observe(found: &[&RawNode], waiting_for: String, reads: u32) -> Observation {
    let element = match found {
        [n] => Some(ObservedNode {
            role: n.role,
            name: n.name.clone(),
            test_id: n.test_id.clone(),
            value: n.value.clone(),
            enabled: n.enabled,
            offscreen: n.offscreen,
        }),
        _ => None,
    };
    Observation { matches: found.len(), element, waiting_for, reads }
}

/// Whether a fresh reading proves the action landed.
pub fn proof_holds(proof: &Proof, seen: &StateValue) -> bool {
    match (proof, seen) {
        (Proof::Checked(want) | Proof::Selected(want) | Proof::Expanded(want), StateValue::Bool(got)) => want == got,
        (Proof::Value(want), StateValue::Text(got)) => want == got,
        _ => false,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use spike_model::Role;

    fn node(index: u32, role: Role, test_id: Option<&str>, name: Option<&str>) -> RawNode {
        let mut n = RawNode::bare(NodeId { generation: 1, index }, role);
        n.test_id = test_id.map(Into::into);
        n.name = name.map(Into::into);
        n
    }

    fn tree() -> AppTree {
        let mut window = node(0, Role::Window, None, Some("Main"));
        let mut save = node(1, Role::Button, Some("save"), Some("Save"));
        save.enabled = Some(true);
        let mut cancel = node(2, Role::Button, Some("cancel"), Some("Cancel"));
        cancel.enabled = Some(false);
        let mut status = node(3, Role::Text, Some("status"), Some("Saved: hello"));
        status.value = Some("Saved: hello".into());
        let mut field = node(4, Role::Textbox, Some("editor"), Some("Text editor"));
        field.value = Some("draft".into());
        let mut group = node(5, Role::Group, None, None);
        group.children = vec![status, field];
        window.children = vec![save, cancel, group];
        AppTree { app_name: "app".into(), windows: vec![window] }
    }

    fn sel(f: impl FnOnce(&mut Selector)) -> Selector {
        let mut s = Selector::default();
        f(&mut s);
        s
    }

    #[test]
    fn selector_fields_combine_with_and() {
        let t = tree();
        assert_eq!(find(&t, &sel(|s| s.role = Some(Role::Button))).len(), 2);
        assert_eq!(find(&t, &sel(|s| s.test_id = Some("save".into()))).len(), 1);
        assert_eq!(
            find(
                &t,
                &sel(|s| {
                    s.role = Some(Role::Text);
                    s.test_id = Some("save".into())
                })
            )
            .len(),
            0
        );
        // name is exact
        assert_eq!(find(&t, &sel(|s| s.name = Some("Sav".into()))).len(), 0);
    }

    #[test]
    fn text_is_a_case_sensitive_substring_of_name_or_value() {
        let t = tree();
        let ids = |s: &Selector| find(&t, s).iter().map(|n| n.id.index).collect::<Vec<_>>();
        assert_eq!(ids(&sel(|s| s.text = Some("Saved:".into()))), vec![3]);
        assert_eq!(ids(&sel(|s| s.text = Some("saved".into()))), Vec::<u32>::new());
        assert_eq!(ids(&sel(|s| s.text = Some("raf".into()))), vec![4]); // from value
        assert_eq!(ids(&sel(|s| s.text = Some("a".into()))), vec![0, 1, 2, 3, 4]);
        // document order
    }

    #[test]
    fn read_spec_follows_the_selector() {
        assert!(props_for(&sel(|s| s.role = Some(Role::Button))).is_empty());
        let p = props_for(&sel(|s| s.text = Some("x".into())));
        assert!(p.contains(Prop::Name) && p.contains(Prop::Value) && !p.contains(Prop::TestId));
        let p = props_for(&sel(|s| s.test_id = Some("x".into())));
        assert!(p.contains(Prop::TestId) && !p.contains(Prop::Name));
    }

    #[test]
    fn strict_with_zero_one_and_two_matches() {
        let t = tree();
        let s = sel(|s| s.role = Some(Role::Checkbox));
        assert!(matches!(decide_action(&s, &find(&t, &s)), Step::Wait(_)));
        let s = sel(|s| s.test_id = Some("save".into()));
        assert_eq!(decide_action(&s, &find(&t, &s)), Step::Done(NodeId { generation: 1, index: 1 }));
        let s = sel(|s| s.role = Some(Role::Button));
        match decide_action(&s, &find(&t, &s)) {
            Step::Fail(e) => {
                assert_eq!(e.kind, ErrorKind::Strict);
                let c = e.candidates.unwrap();
                assert_eq!(c.len(), 2);
                assert_eq!(c[0].test_id.as_deref(), Some("save"));
            }
            other => panic!("expected strict, got {other:?}"),
        }
    }

    #[test]
    fn candidates_are_capped_at_five() {
        let mut w = node(0, Role::Window, None, None);
        w.children = (1..=8).map(|i| node(i, Role::Button, None, None)).collect();
        let t = AppTree { app_name: "a".into(), windows: vec![w] };
        let s = sel(|s| s.role = Some(Role::Button));
        let Step::Fail(e) = decide_action(&s, &find(&t, &s)) else { panic!() };
        assert_eq!(e.candidates.unwrap().len(), MAX_CANDIDATES);
    }

    #[test]
    fn disabled_or_offscreen_waits() {
        let t = tree();
        let s = sel(|s| s.test_id = Some("cancel".into()));
        assert_eq!(decide_action(&s, &find(&t, &s)), Step::Wait("the element to be enabled".into()));
        let mut off = node(9, Role::Button, None, None);
        off.offscreen = Some(true);
        assert_eq!(decide_action(&s, &[&off]), Step::Wait("the element to be on screen".into()));
    }

    #[test]
    fn expectations() {
        let t = tree();
        let status = sel(|s| s.test_id = Some("status".into()));
        let found = find(&t, &status);
        assert_eq!(decide_expect(&status, &Expectation::Text("Saved: hello".into()), &found), Step::Done(()));
        assert!(matches!(decide_expect(&status, &Expectation::Text("Saved".into()), &found), Step::Wait(_)));
        assert_eq!(decide_expect(&status, &Expectation::Visible, &found), Step::Done(()));
        assert!(matches!(decide_expect(&status, &Expectation::Hidden, &found), Step::Wait(_)));
        let none = sel(|s| s.test_id = Some("nope".into()));
        assert_eq!(decide_expect(&none, &Expectation::Hidden, &[]), Step::Done(()));
        assert!(matches!(decide_expect(&none, &Expectation::Visible, &[]), Step::Wait(_)));
        let buttons = sel(|s| s.role = Some(Role::Button));
        let found = find(&t, &buttons);
        assert_eq!(decide_expect(&buttons, &Expectation::Count(2), &found), Step::Done(()));
        assert!(matches!(decide_expect(&buttons, &Expectation::Count(3), &found), Step::Wait(_)));
        assert!(matches!(decide_expect(&buttons, &Expectation::Enabled, &found), Step::Fail(_)));
        let cancel = sel(|s| s.test_id = Some("cancel".into()));
        assert!(matches!(decide_expect(&cancel, &Expectation::Enabled, &find(&t, &cancel)), Step::Wait(_)));
    }

    #[test]
    fn hidden_holds_when_every_match_is_offscreen() {
        let mut a = node(1, Role::Listitem, None, None);
        a.offscreen = Some(true);
        let mut b = node(2, Role::Listitem, None, None);
        b.offscreen = Some(true);
        let s = sel(|s| s.role = Some(Role::Listitem));
        assert_eq!(decide_expect(&s, &Expectation::Hidden, &[&a, &b]), Step::Done(()));
        b.offscreen = Some(false);
        assert!(matches!(decide_expect(&s, &Expectation::Hidden, &[&a, &b]), Step::Wait(_)));
    }

    #[test]
    fn expectation_parsing() {
        assert_eq!(Expectation::parse(Condition::Count, Some("1500")), Ok(Expectation::Count(1500)));
        assert!(Expectation::parse(Condition::Count, Some("many")).is_err());
        assert!(Expectation::parse(Condition::Text, None).is_err());
        assert_eq!(Expectation::parse(Condition::Hidden, Some("ignored")), Ok(Expectation::Hidden));
    }

    #[test]
    fn proofs() {
        assert!(proof_holds(&Proof::Checked(true), &StateValue::Bool(true)));
        assert!(!proof_holds(&Proof::Checked(true), &StateValue::Bool(false)));
        assert!(proof_holds(&Proof::Value("a".into()), &StateValue::Text("a".into())));
        assert!(!proof_holds(&Proof::Value("a".into()), &StateValue::Text("ab".into())));
        assert!(!proof_holds(&Proof::Selected(true), &StateValue::Missing));
    }
}
