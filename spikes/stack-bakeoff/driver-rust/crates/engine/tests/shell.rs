//! The shell's waiting behaviour, against a scripted platform and a fake clock: no OS, no real time.

use std::cell::{Cell, RefCell};
use std::collections::HashMap;
use std::rc::Rc;
use std::time::Duration;

use spike_engine::Engine;
use spike_model::{
    ClickParams, CloseParams, Condition, CountParams, Effect, ErrorKind, ExpectParams, Failure, FillParams,
    LaunchParams, Prop, Role, Route, Selector, SnapshotParams,
};
use spike_ports::{
    Action, AppTree, Clock, Delivered, Foreground, Keep, NodeId, PResult, Pid, Platform, PlatformError,
    PlatformErrorKind, Png, ProcessStats, Proof, RawNode, ReadSpec, StateKind, StateValue,
};

const MS: fn(u64) -> Duration = Duration::from_millis;

#[derive(Clone, Default)]
struct FakeClock(Rc<Cell<Duration>>);

impl Clock for FakeClock {
    fn now(&self) -> Duration {
        self.0.get()
    }
    fn sleep(&self, d: Duration) {
        self.0.set(self.0.get() + d);
    }
}

type TreeFn = Box<dyn Fn(Duration) -> AppTree>;
type ActFn = Box<dyn FnMut(NodeId, &Action, Duration) -> PResult<Delivered>>;
type StateFn = Box<dyn Fn(NodeId, StateKind, Duration) -> PResult<StateValue>>;

/// What the scripted platform saw and does. Shared with the test through an Rc.
struct World {
    clock: FakeClock,
    tree: TreeFn,
    act: ActFn,
    state: StateFn,
    busy_until: Duration,
    reads: Vec<ReadSpec>,
    acts: Vec<(NodeId, Action)>,
    running: HashMap<Pid, bool>,
    /// When each pid shows a window.
    window_at: HashMap<Pid, Duration>,
    /// Pids that quit when asked; others need a kill.
    polite: Vec<Pid>,
    closes: Vec<Pid>,
    kills: Vec<Pid>,
    next_pid: Pid,
}

#[derive(Clone)]
struct Script(Rc<RefCell<World>>);

impl Platform for Script {
    fn name(&self) -> &'static str {
        "script"
    }
    fn capabilities(&self) -> Vec<&'static str> {
        vec!["snapshot"]
    }
    fn spawn(&mut self, _path: &str, _args: &[String]) -> PResult<Pid> {
        let mut w = self.0.borrow_mut();
        let pid = w.next_pid;
        w.next_pid += 1;
        w.running.insert(pid, true);
        Ok(pid)
    }
    fn is_running(&mut self, pid: Pid) -> bool {
        self.0.borrow().running.get(&pid).copied().unwrap_or(false)
    }
    fn has_window(&mut self, pid: Pid, _budget: Duration) -> PResult<bool> {
        let w = self.0.borrow();
        Ok(w.window_at.get(&pid).is_some_and(|t| w.clock.now() >= *t))
    }
    fn request_close(&mut self, pid: Pid) -> PResult<()> {
        let mut w = self.0.borrow_mut();
        w.closes.push(pid);
        if w.polite.contains(&pid) {
            w.running.insert(pid, false);
        }
        Ok(())
    }
    fn kill(&mut self, pid: Pid) -> PResult<()> {
        let mut w = self.0.borrow_mut();
        w.kills.push(pid);
        w.running.insert(pid, false);
        Ok(())
    }
    fn forget(&mut self, _pid: Pid) {}
    fn read(&mut self, _pid: Pid, spec: &ReadSpec, _budget: Duration) -> PResult<AppTree> {
        let mut w = self.0.borrow_mut();
        w.reads.push(*spec);
        let now = w.clock.now();
        if now < w.busy_until {
            return Err(PlatformError::new(PlatformErrorKind::Busy, "UIA_E_TIMEOUT"));
        }
        Ok((w.tree)(now))
    }
    fn read_state(&mut self, node: NodeId, kind: StateKind, _budget: Duration) -> PResult<StateValue> {
        let w = self.0.borrow();
        (w.state)(node, kind, w.clock.now())
    }
    fn act(&mut self, node: NodeId, action: &Action, _budget: Duration) -> PResult<Delivered> {
        let mut w = self.0.borrow_mut();
        w.acts.push((node, action.clone()));
        let now = w.clock.now();
        (w.act)(node, action, now)
    }
    fn screenshot(&mut self, _pid: Pid, _budget: Duration) -> PResult<Png> {
        Ok(Png { bytes: vec![1, 2, 3], width: 1, height: 1 })
    }
    fn foreground(&mut self) -> PResult<Foreground> {
        Ok(Foreground { pid: 1, title: "t".into(), cursor_x: 0, cursor_y: 0 })
    }
    fn stats(&mut self) -> PResult<ProcessStats> {
        Ok(ProcessStats { rss_bytes: 1, handle_count: None })
    }
}

fn id(index: u32) -> NodeId {
    NodeId { generation: 1, index }
}

fn button(index: u32, test_id: &str, enabled: bool) -> RawNode {
    let mut n = RawNode::bare(id(index), Role::Button);
    n.test_id = Some(test_id.into());
    n.name = Some(test_id.to_uppercase());
    n.enabled = Some(enabled);
    n.offscreen = Some(false);
    n
}

fn window(children: Vec<RawNode>) -> AppTree {
    let mut w = RawNode::bare(id(0), Role::Window);
    w.name = Some("Main".into());
    w.children = children;
    AppTree { app_name: "fixture".into(), windows: vec![w] }
}

/// An engine over `tree`, with one attached app "app-1" (pid 100, not owned).
fn setup(tree: impl Fn(Duration) -> AppTree + 'static) -> (Engine, Script, FakeClock) {
    let clock = FakeClock::default();
    let world = World {
        clock: clock.clone(),
        tree: Box::new(tree),
        act: Box::new(|_, a, _| {
            Ok(Delivered {
                route: if matches!(a, Action::Fill(_)) { Route::Value } else { Route::Invoke },
                proof: None,
            })
        }),
        state: Box::new(|_, _, _| Ok(StateValue::Missing)),
        busy_until: Duration::ZERO,
        reads: vec![],
        acts: vec![],
        running: HashMap::from([(100, true)]),
        window_at: HashMap::new(),
        polite: vec![],
        closes: vec![],
        kills: vec![],
        next_pid: 200,
    };
    let script = Script(Rc::new(RefCell::new(world)));
    let mut engine = Engine::new(Box::new(script.clone()), Box::new(clock.clone()));
    let attached = engine.attach(spike_model::AttachParams { pid: 100 }).unwrap();
    assert_eq!(attached.app_id, "app-1");
    (engine, script, clock)
}

fn by_test_id(t: &str) -> Selector {
    Selector { test_id: Some(t.into()), ..Default::default() }
}

fn click(e: &mut Engine, sel: Selector, timeout_ms: u64) -> Result<spike_model::ActionResult, Failure> {
    e.click(ClickParams { app_id: "app-1".into(), selector: sel, timeout_ms })
}

fn kind(r: Result<impl std::fmt::Debug, Failure>) -> ErrorKind {
    match r {
        Err(Failure::Domain(d)) => d.kind,
        other => panic!("expected a domain error, got {other:?}"),
    }
}

#[test]
fn one_match_clicks_at_once() {
    let (mut e, s, clock) = setup(|_| window(vec![button(1, "save", true), button(2, "cancel", true)]));
    let r = click(&mut e, by_test_id("save"), 5000).unwrap();
    assert_eq!((r.route, r.effect), (Route::Invoke, Effect::Unverified));
    assert_eq!(clock.now(), Duration::ZERO);
    assert_eq!(s.0.borrow().acts, vec![(id(1), Action::Click)]);
}

#[test]
fn two_matches_fail_strict_without_waiting() {
    let (mut e, s, clock) = setup(|_| window(vec![button(1, "save", true), button(2, "cancel", true)]));
    let r = click(&mut e, Selector { role: Some(Role::Button), ..Default::default() }, 5000);
    let Err(Failure::Domain(d)) = r else { panic!("{r:?}") };
    assert_eq!(d.kind, ErrorKind::Strict);
    assert_eq!(clock.now(), Duration::ZERO);
    assert!(s.0.borrow().acts.is_empty());
    // The lean read had no names; one more read (failure path only) names the candidates.
    let reads = s.0.borrow().reads.clone();
    assert_eq!(reads.len(), 2);
    assert!(!reads[0].props.contains(Prop::Name));
    assert!(reads[1].props.contains(Prop::Name) && reads[1].props.contains(Prop::TestId));
    let c = d.candidates.unwrap();
    assert_eq!(c.len(), 2);
    assert_eq!((c[0].name.as_deref(), c[0].test_id.as_deref()), (Some("SAVE"), Some("save")));
}

#[test]
fn zero_matches_wait_until_the_deadline() {
    let (mut e, s, clock) = setup(|_| window(vec![]));
    let r = click(&mut e, by_test_id("nope"), 1000);
    let Err(Failure::Domain(d)) = r else { panic!("{r:?}") };
    assert_eq!(d.kind, ErrorKind::Timeout);
    assert_eq!(clock.now(), MS(1000));
    let last = d.last.unwrap();
    assert_eq!(last.matches, 0);
    // A read every 50 ms, from 0 to 1000 inclusive.
    assert_eq!(s.0.borrow().reads.len(), 21);
    assert_eq!(last.reads, 21);
}

#[test]
fn disabled_then_enabled_within_the_deadline() {
    let (mut e, s, clock) = setup(|t| window(vec![button(1, "publish", t >= MS(800))]));
    let r = click(&mut e, by_test_id("publish"), 5000).unwrap();
    assert_eq!(r.route, Route::Invoke);
    assert_eq!(clock.now(), MS(800));
    assert_eq!(s.0.borrow().acts.len(), 1);
}

#[test]
fn disabled_until_the_deadline_times_out_with_the_last_observation() {
    let (mut e, s, clock) = setup(|_| window(vec![button(1, "cancel", false)]));
    let r = click(&mut e, by_test_id("cancel"), 1000);
    let Err(Failure::Domain(d)) = r else { panic!("{r:?}") };
    assert_eq!(d.kind, ErrorKind::Timeout);
    assert_eq!(clock.now(), MS(1000));
    let last = d.last.unwrap();
    assert_eq!(last.matches, 1);
    assert_eq!(last.element.unwrap().enabled, Some(false));
    assert!(last.waiting_for.contains("enabled"));
    assert!(s.0.borrow().acts.is_empty());
}

#[test]
fn a_deadline_that_is_not_a_poll_multiple_is_kept() {
    let (mut e, _s, clock) = setup(|_| window(vec![]));
    let _ = click(&mut e, by_test_id("nope"), 130);
    assert_eq!(clock.now(), MS(130));
}

#[test]
fn reads_ask_only_for_what_the_selector_and_action_need() {
    let (mut e, s, _) = setup(|_| window(vec![button(1, "save", true)]));
    e.count(CountParams {
        app_id: "app-1".into(),
        selector: Selector { role: Some(Role::Button), ..Default::default() },
    })
    .unwrap();
    click(&mut e, by_test_id("save"), 1000).unwrap();
    let reads = s.0.borrow().reads.clone();
    assert!(reads[0].props.is_empty(), "a role-only count reads roles only");
    assert_eq!(reads[0].keep, Keep::Probe);
    let p = reads[1].props;
    assert!(p.contains(Prop::TestId) && p.contains(Prop::Enabled) && p.contains(Prop::Offscreen));
    assert!(!p.contains(Prop::Name) && !p.contains(Prop::Value) && !p.contains(Prop::Bounds));
}

#[test]
fn busy_reads_are_retried_not_reported_as_not_found() {
    let (mut e, s, clock) = setup(|_| window(vec![button(1, "save", true)]));
    s.0.borrow_mut().busy_until = MS(300);
    click(&mut e, by_test_id("save"), 5000).unwrap();
    assert_eq!(clock.now(), MS(300));

    let (mut e, s, _) = setup(|_| window(vec![button(1, "save", true)]));
    s.0.borrow_mut().busy_until = MS(10_000);
    let r = click(&mut e, by_test_id("save"), 500);
    let Err(Failure::Domain(d)) = r else { panic!("{r:?}") };
    assert_eq!(d.kind, ErrorKind::Timeout);
    assert!(d.last.unwrap().waiting_for.contains("answer"));
}

#[test]
fn proof_confirmed_when_the_state_flips() {
    let (mut e, s, clock) = setup(|_| window(vec![button(1, "wrap", true)]));
    {
        let mut w = s.0.borrow_mut();
        w.act = Box::new(|_, _, _| Ok(Delivered { route: Route::Toggle, proof: Some(Proof::Checked(true)) }));
        // The app flips the state 120 ms after the action.
        w.state = Box::new(|_, k, t| {
            assert_eq!(k, StateKind::Checked);
            Ok(StateValue::Bool(t >= MS(120)))
        });
    }
    let r = click(&mut e, by_test_id("wrap"), 5000).unwrap();
    assert_eq!((r.route, r.effect), (Route::Toggle, Effect::Confirmed));
    assert_eq!(clock.now(), MS(150));
}

#[test]
fn proof_not_confirmed_within_the_effect_window() {
    let (mut e, s, clock) = setup(|_| window(vec![button(1, "wrap", true)]));
    {
        let mut w = s.0.borrow_mut();
        w.act = Box::new(|_, _, _| Ok(Delivered { route: Route::Toggle, proof: Some(Proof::Checked(true)) }));
        w.state = Box::new(|_, _, _| Ok(StateValue::Bool(false)));
    }
    let r = click(&mut e, by_test_id("wrap"), 5000).unwrap();
    assert_eq!((r.route, r.effect), (Route::Toggle, Effect::Unverified));
    assert_eq!(clock.now(), spike_engine::EFFECT_WINDOW);
}

#[test]
fn effect_window_is_cut_by_the_deadline() {
    let (mut e, s, clock) = setup(|t| window(vec![button(1, "wrap", t >= MS(700))]));
    {
        let mut w = s.0.borrow_mut();
        w.act = Box::new(|_, _, _| Ok(Delivered { route: Route::Toggle, proof: Some(Proof::Checked(true)) }));
        w.state = Box::new(|_, _, _| Ok(StateValue::Bool(false)));
    }
    let r = click(&mut e, by_test_id("wrap"), 1000).unwrap();
    assert_eq!(r.effect, Effect::Unverified);
    assert_eq!(clock.now(), MS(1000));
}

#[test]
fn fill_proves_the_value() {
    let (mut e, s, _) = setup(|_| window(vec![button(1, "editor", true)]));
    {
        let mut w = s.0.borrow_mut();
        w.act = Box::new(|_, a, _| {
            let Action::Fill(v) = a else { panic!() };
            Ok(Delivered { route: Route::Value, proof: Some(Proof::Value(v.clone())) })
        });
        w.state = Box::new(|_, _, _| Ok(StateValue::Text("hello".into())));
    }
    let r = e
        .fill(FillParams {
            app_id: "app-1".into(),
            selector: by_test_id("editor"),
            value: "hello".into(),
            timeout_ms: 5000,
        })
        .unwrap();
    assert_eq!((r.route, r.effect), (Route::Value, Effect::Confirmed));
}

#[test]
fn no_semantic_route_is_reported() {
    let (mut e, s, _) = setup(|_| window(vec![button(1, "tile", true)]));
    s.0.borrow_mut().act = Box::new(|_, _, _| Err(PlatformError::new(PlatformErrorKind::NoRoute, "no pattern")));
    assert_eq!(kind(click(&mut e, by_test_id("tile"), 1000)), ErrorKind::NoSemanticRoute);
}

#[test]
fn an_element_gone_before_the_action_is_looked_for_again() {
    let (mut e, s, clock) = setup(|_| window(vec![button(1, "save", true)]));
    let calls = Rc::new(Cell::new(0));
    let c = calls.clone();
    s.0.borrow_mut().act = Box::new(move |_, _, _| {
        c.set(c.get() + 1);
        if c.get() == 1 {
            Err(PlatformError::new(PlatformErrorKind::ElementGone, "gone"))
        } else {
            Ok(Delivered { route: Route::Invoke, proof: None })
        }
    });
    click(&mut e, by_test_id("save"), 1000).unwrap();
    assert_eq!(calls.get(), 2);
    assert_eq!(clock.now(), MS(50));
}

fn expect(e: &mut Engine, sel: Selector, condition: Condition, expected: Option<&str>, t: u64) -> Result<u64, Failure> {
    e.expect(ExpectParams {
        app_id: "app-1".into(),
        selector: sel,
        condition,
        expected: expected.map(Into::into),
        timeout_ms: t,
    })
    .map(|r| r.elapsed_ms)
}

#[test]
fn expect_conditions() {
    let (mut e, _, clock) = setup(|t| {
        let mut status = RawNode::bare(id(5), Role::Text);
        status.test_id = Some("status".into());
        status.name = Some(if t >= MS(400) { "Published".into() } else { "Ready".into() });
        window(vec![button(1, "save", true), status])
    });
    assert_eq!(expect(&mut e, by_test_id("nope"), Condition::Hidden, None, 2000).unwrap(), 0);
    assert_eq!(kind(expect(&mut e, by_test_id("nope"), Condition::Visible, None, 500)), ErrorKind::Timeout);
    assert_eq!(clock.now(), MS(500));
    assert_eq!(expect(&mut e, by_test_id("status"), Condition::Text, Some("Published"), 5000).unwrap(), 0);
    let buttons = Selector { role: Some(Role::Button), ..Default::default() };
    expect(&mut e, buttons.clone(), Condition::Count, Some("1"), 100).unwrap();
    let roles = Selector { role: Some(Role::Window), ..Default::default() };
    expect(&mut e, roles, Condition::Enabled, None, 100).unwrap();
    assert!(matches!(expect(&mut e, buttons, Condition::Count, Some("x"), 100), Err(Failure::InvalidParams(_))));
}

#[test]
fn expect_text_waits_for_the_change() {
    let (mut e, _, clock) = setup(|t| {
        let mut status = RawNode::bare(id(5), Role::Text);
        status.test_id = Some("status".into());
        status.value = Some(if t >= MS(400) { "Published".into() } else { "Ready".into() });
        window(vec![status])
    });
    assert_eq!(expect(&mut e, by_test_id("status"), Condition::Text, Some("Published"), 5000).unwrap(), 400);
    assert_eq!(clock.now(), MS(400));
}

#[test]
fn expect_strict_fails_at_once() {
    let (mut e, _, clock) = setup(|_| window(vec![button(1, "a", true), button(2, "b", true)]));
    let buttons = Selector { role: Some(Role::Button), ..Default::default() };
    assert_eq!(kind(expect(&mut e, buttons, Condition::Visible, None, 3000)), ErrorKind::Strict);
    assert_eq!(clock.now(), Duration::ZERO);
}

#[test]
fn snapshot_refs_and_stale_refs() {
    let (mut e, s, _) = setup(|_| window(vec![button(1, "save", true)]));
    let snap = e.snapshot(SnapshotParams { app_id: "app-1".into(), ..Default::default() }).unwrap();
    assert_eq!(snap.node_count, 3);
    assert_eq!(snap.tree.role, Role::Application);
    assert_eq!(snap.tree.name.as_deref(), Some("fixture"));
    let save_ref = snap.tree.children[0].children[0].ref_.clone();
    assert_eq!(save_ref, "e3");
    assert_eq!(s.0.borrow().reads[0].keep, Keep::Snapshot);
    e.click_ref("app-1", &save_ref).unwrap();
    assert_eq!(s.0.borrow().acts[0].0, id(1));
    assert_eq!(kind(e.click_ref("app-1", "e1")), ErrorKind::NotActionable);

    let snap2 = e.snapshot(SnapshotParams { app_id: "app-1".into(), ..Default::default() }).unwrap();
    assert_eq!(snap2.tree.ref_, "e4");
    assert_eq!(kind(e.click_ref("app-1", &save_ref)), ErrorKind::StaleRef);
    assert_eq!(kind(e.click_ref("app-1", "e99")), ErrorKind::NotFound);
    e.click_ref("app-1", "e6").unwrap();

    s.0.borrow_mut().act = Box::new(|_, _, _| Err(PlatformError::new(PlatformErrorKind::StaleNode, "old table")));
    assert_eq!(kind(e.click_ref("app-1", "e6")), ErrorKind::StaleRef);
}

#[test]
fn snapshot_props_reach_the_read_spec() {
    let (mut e, s, _) = setup(|_| window(vec![]));
    e.snapshot(SnapshotParams { app_id: "app-1".into(), props: Some(vec![]), depth: Some(3), max_nodes: Some(10) })
        .unwrap();
    let spec = s.0.borrow().reads[0];
    assert!(spec.props.is_empty());
    assert_eq!(spec.max_depth, Some(2));
    assert_eq!(spec.max_nodes, Some(9));
}

#[test]
fn unknown_apps_and_empty_selectors() {
    let (mut e, _, _) = setup(|_| window(vec![]));
    let r = e.click(ClickParams { app_id: "app-9".into(), selector: by_test_id("x"), timeout_ms: 10 });
    assert_eq!(kind(r), ErrorKind::AppNotFound);
    let r = click(&mut e, Selector::default(), 10);
    assert!(matches!(r, Err(Failure::InvalidParams(_))));
}

#[test]
fn launch_waits_for_a_window_then_close_is_graceful() {
    let (mut e, s, clock) = setup(|_| window(vec![]));
    s.0.borrow_mut().window_at.insert(200, MS(600));
    s.0.borrow_mut().polite.push(200);
    let r = e.launch(LaunchParams { path: "app.exe".into(), args: vec![], timeout_ms: 5000 }).unwrap();
    assert_eq!((r.app_id.as_str(), r.pid), ("app-2", 200));
    assert_eq!(clock.now(), MS(600));
    e.close(CloseParams { app_id: r.app_id.clone(), timeout_ms: 5000 }).unwrap();
    assert_eq!(s.0.borrow().closes, vec![200]);
    assert!(s.0.borrow().kills.is_empty());
    assert_eq!(kind(e.close(CloseParams { app_id: r.app_id, timeout_ms: 5000 })), ErrorKind::AppNotFound);
}

#[test]
fn close_kills_after_the_timeout() {
    let (mut e, s, clock) = setup(|_| window(vec![]));
    s.0.borrow_mut().window_at.insert(200, Duration::ZERO);
    let r = e.launch(LaunchParams { path: "stubborn.exe".into(), args: vec![], timeout_ms: 5000 }).unwrap();
    e.close(CloseParams { app_id: r.app_id, timeout_ms: 700 }).unwrap();
    assert_eq!(clock.now(), MS(700));
    assert_eq!(s.0.borrow().kills, vec![200]);
}

#[test]
fn launch_without_a_window_times_out_and_kills() {
    let (mut e, s, clock) = setup(|_| window(vec![]));
    let r = e.launch(LaunchParams { path: "headless".into(), args: vec![], timeout_ms: 1000 });
    assert_eq!(kind(r), ErrorKind::Timeout);
    assert_eq!(clock.now(), MS(1000));
    assert_eq!(s.0.borrow().kills, vec![200]);
}

#[test]
fn attached_apps_are_not_closed() {
    let (mut e, s, _) = setup(|_| window(vec![]));
    assert_eq!(kind(e.close(CloseParams { app_id: "app-1".into(), timeout_ms: 100 })), ErrorKind::NotOwned);
    assert!(s.0.borrow().closes.is_empty());
    assert_eq!(kind(e.attach(spike_model::AttachParams { pid: 4242 })), ErrorKind::AppNotFound);
}

#[test]
fn shutdown_closes_launched_apps_only() {
    let (mut e, s, _) = setup(|_| window(vec![]));
    s.0.borrow_mut().window_at.insert(200, Duration::ZERO);
    s.0.borrow_mut().window_at.insert(201, Duration::ZERO);
    s.0.borrow_mut().polite.push(200);
    e.launch(LaunchParams { path: "a".into(), args: vec![], timeout_ms: 1000 }).unwrap();
    e.launch(LaunchParams { path: "b".into(), args: vec![], timeout_ms: 1000 }).unwrap();
    e.shutdown();
    let w = s.0.borrow();
    assert_eq!(w.closes, vec![200, 201]);
    assert_eq!(w.kills, vec![201]);
    assert_eq!(w.running.get(&100), Some(&true), "the attached app keeps running");
}
