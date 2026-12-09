//! The imperative shell: owns the apps, the deadlines and every wait. One loop shape everywhere:
//! read -> decide (pure) -> act or sleep through the Clock -> repeat until the deadline.

use std::time::Duration;

use spike_model::{
    ActionResult, AppParams, AttachParams, AttachResult, ClickParams, CloseParams, CountParams, CountResult,
    DomainError, Effect, Empty, ErrorKind, ExpectParams, ExpectResult, Failure, FillParams, ForegroundResult,
    HelloResult, LaunchParams, LaunchResult, Observation, Pid, Prop, Selector, SnapshotParams, SnapshotResult,
    StatsResult, DEFAULT_TIMEOUT_MS,
};
use spike_ports::{
    Action, AppTree, Clock, Delivered, Keep, NodeId, Platform, PlatformError, PlatformErrorKind, PropSet, RawNode,
    ReadSpec,
};

use crate::decide::{self, Expectation, Step};
use crate::tree::{self, RefLookup, RefMap};

/// How long a wait loop sleeps between reads.
pub const POLL: Duration = Duration::from_millis(50);
/// The longest an action waits for its proof.
pub const EFFECT_WINDOW: Duration = Duration::from_millis(1000);
/// The least time a platform call is given, so a call made at the deadline can still answer.
pub const MIN_BUDGET: Duration = Duration::from_millis(100);
/// How long apps get to quit on their own when the driver shuts down.
pub const SHUTDOWN_GRACE: Duration = Duration::from_millis(2000);
/// How long a kill gets to take effect.
pub const KILL_WAIT: Duration = Duration::from_millis(400);

struct App {
    id: String,
    pid: Pid,
    /// Launched by this driver: it may be closed, and is closed at shutdown.
    owned: bool,
    refs: RefMap,
}

pub struct Engine {
    platform: Box<dyn Platform>,
    clock: Box<dyn Clock>,
    apps: Vec<App>,
    next_app: u32,
}

fn invalid(message: impl Into<String>) -> Failure {
    Failure::InvalidParams(message.into())
}

fn ms(d: Duration) -> u64 {
    u64::try_from(d.as_millis()).unwrap_or(u64::MAX)
}

/// A platform failure in the vocabulary of the wire.
pub fn platform_error(e: PlatformError) -> DomainError {
    let kind = match e.kind {
        PlatformErrorKind::AppGone => ErrorKind::AppNotFound,
        PlatformErrorKind::NoRoute => ErrorKind::NoSemanticRoute,
        PlatformErrorKind::NotActionable => ErrorKind::NotActionable,
        PlatformErrorKind::Unsupported => ErrorKind::Unsupported,
        PlatformErrorKind::StaleNode => ErrorKind::StaleRef,
        PlatformErrorKind::ElementGone => ErrorKind::NotFound,
        PlatformErrorKind::Busy => ErrorKind::Timeout,
        PlatformErrorKind::NotPermitted | PlatformErrorKind::Failed => ErrorKind::Platform,
    };
    let mut d = DomainError::new(kind, e.message);
    d.hint = e.hint;
    d
}

fn timeout_error(what: String, timeout_ms: u64, last: Observation) -> DomainError {
    let mut e = DomainError::new(
        ErrorKind::Timeout,
        format!("{what}: still waiting for {} after {timeout_ms} ms", last.waiting_for),
    );
    e.last = Some(Box::new(last));
    e
}

impl Engine {
    pub fn new(platform: Box<dyn Platform>, clock: Box<dyn Clock>) -> Engine {
        Engine { platform, clock, apps: Vec::new(), next_app: 1 }
    }

    // ---- time ----------------------------------------------------------------------------

    fn deadline(&self, timeout_ms: u64) -> Duration {
        self.clock.now() + Duration::from_millis(timeout_ms)
    }

    fn remaining(&self, end: Duration) -> Duration {
        end.saturating_sub(self.clock.now())
    }

    fn budget(&self, end: Duration) -> Duration {
        self.remaining(end).max(MIN_BUDGET)
    }

    /// Sleep one poll interval, or less when the deadline is nearer. False once it has passed.
    fn pause(&self, end: Duration) -> bool {
        let left = self.remaining(end);
        if left.is_zero() {
            return false;
        }
        self.clock.sleep(POLL.min(left));
        true
    }

    /// Poll `done` until it holds or `end` passes. Checks at least once.
    fn wait_until(&mut self, end: Duration, mut done: impl FnMut(&mut dyn Platform) -> bool) -> bool {
        loop {
            if done(self.platform.as_mut()) {
                return true;
            }
            if !self.pause(end) {
                return done(self.platform.as_mut());
            }
        }
    }

    // ---- apps ------------------------------------------------------------------------------

    fn app(&self, app_id: &str) -> Result<&App, Failure> {
        self.apps.iter().find(|a| a.id == app_id).ok_or_else(|| {
            DomainError::new(ErrorKind::AppNotFound, format!("no app {app_id:?}; launch or attach first")).into()
        })
    }

    fn app_mut(&mut self, app_id: &str) -> Result<&mut App, Failure> {
        self.apps.iter_mut().find(|a| a.id == app_id).ok_or_else(|| {
            DomainError::new(ErrorKind::AppNotFound, format!("no app {app_id:?}; launch or attach first")).into()
        })
    }

    fn register(&mut self, pid: Pid, owned: bool) -> String {
        let id = format!("app-{}", self.next_app);
        self.next_app += 1;
        self.apps.push(App { id: id.clone(), pid, owned, refs: RefMap { first: 1, ids: Vec::new() } });
        id
    }

    fn drop_app(&mut self, pid: Pid) {
        self.apps.retain(|a| a.pid != pid);
        self.platform.forget(pid);
    }

    // ---- methods ---------------------------------------------------------------------------

    pub fn hello(&self) -> HelloResult {
        HelloResult {
            name: "pantomima-spike".into(),
            version: env!("CARGO_PKG_VERSION").into(),
            stack: "rust".into(),
            platform: self.platform.name().into(),
            capabilities: self.platform.capabilities().into_iter().map(String::from).collect(),
        }
    }

    pub fn launch(&mut self, p: LaunchParams) -> Result<LaunchResult, Failure> {
        if p.path.is_empty() {
            return Err(invalid("path must not be empty"));
        }
        let end = self.deadline(p.timeout_ms);
        let pid = self.platform.spawn(&p.path, &p.args).map_err(platform_error)?;
        loop {
            if !self.platform.is_running(pid) {
                self.platform.forget(pid);
                return Err(DomainError::new(
                    ErrorKind::Platform,
                    format!("{} (pid {pid}) exited before it showed a window", p.path),
                )
                .into());
            }
            let budget = self.budget(end);
            match self.platform.has_window(pid, budget) {
                Ok(true) => break,
                Ok(false) => {}
                Err(e) if e.is_transient() => {}
                Err(e) => {
                    let _ = self.platform.kill(pid);
                    self.platform.forget(pid);
                    return Err(platform_error(e).into());
                }
            }
            if !self.pause(end) {
                let _ = self.platform.kill(pid);
                self.platform.forget(pid);
                let last = Observation { waiting_for: "a visible top-level window".into(), ..Default::default() };
                return Err(timeout_error(format!("launch {}", p.path), p.timeout_ms, last).into());
            }
        }
        let app_id = self.register(pid, true);
        Ok(LaunchResult { app_id, pid })
    }

    pub fn attach(&mut self, p: AttachParams) -> Result<AttachResult, Failure> {
        if let Some(a) = self.apps.iter().find(|a| a.pid == p.pid) {
            return Ok(AttachResult { app_id: a.id.clone() });
        }
        if !self.platform.is_running(p.pid) {
            return Err(DomainError::new(ErrorKind::AppNotFound, format!("no running process {}", p.pid)).into());
        }
        Ok(AttachResult { app_id: self.register(p.pid, false) })
    }

    pub fn close(&mut self, p: CloseParams) -> Result<Empty, Failure> {
        let app = self.app(&p.app_id)?;
        if !app.owned {
            return Err(DomainError::new(ErrorKind::NotOwned, format!("{} was attached, not launched", p.app_id))
                .with_hint("only apps this driver launched may be closed")
                .into());
        }
        let pid = app.pid;
        let end = self.deadline(p.timeout_ms);
        // A failed graceful request still ends in a kill below.
        let _ = self.platform.request_close(pid);
        if !self.wait_until(end, |pf| !pf.is_running(pid)) {
            let _ = self.platform.kill(pid);
            let kill_end = self.clock.now() + KILL_WAIT;
            if !self.wait_until(kill_end, |pf| !pf.is_running(pid)) {
                return Err(DomainError::new(ErrorKind::Platform, format!("pid {pid} survived a kill")).into());
            }
        }
        self.drop_app(pid);
        Ok(Empty {})
    }

    /// Close every app this driver launched: gracefully, then by force. Called when stdin closes.
    pub fn shutdown(&mut self) {
        let owned: Vec<Pid> = self.apps.iter().filter(|a| a.owned).map(|a| a.pid).collect();
        for pid in &owned {
            let _ = self.platform.request_close(*pid);
        }
        let end = self.clock.now() + SHUTDOWN_GRACE;
        self.wait_until(end, |pf| owned.iter().all(|pid| !pf.is_running(*pid)));
        for pid in &owned {
            if self.platform.is_running(*pid) {
                let _ = self.platform.kill(*pid);
            }
        }
        let end = self.clock.now() + KILL_WAIT;
        self.wait_until(end, |pf| owned.iter().all(|pid| !pf.is_running(*pid)));
        for pid in owned {
            self.drop_app(pid);
        }
    }

    /// One read, retried while the app is busy, until `end`.
    fn read_once(&mut self, pid: Pid, spec: &ReadSpec, end: Duration) -> Result<AppTree, DomainError> {
        loop {
            let budget = self.budget(end);
            match self.platform.read(pid, spec, budget) {
                Ok(t) => return Ok(t),
                Err(e) if e.is_transient() && !self.remaining(end).is_zero() => {
                    self.pause(end);
                }
                Err(e) => return Err(platform_error(e)),
            }
        }
    }

    pub fn snapshot(&mut self, p: SnapshotParams) -> Result<SnapshotResult, Failure> {
        let start = self.clock.now();
        let pid = self.app(&p.app_id)?.pid;
        let props = match &p.props {
            None => PropSet::all(),
            Some(list) => list.iter().copied().collect(),
        };
        let spec = ReadSpec {
            props,
            max_depth: p.depth.map(|d| d.saturating_sub(1)),
            max_nodes: p.max_nodes.map(|n| n.saturating_sub(1)),
            keep: Keep::Snapshot,
        };
        let end = self.deadline(DEFAULT_TIMEOUT_MS);
        let read = self.read_once(pid, &spec, end)?;
        let app = self.app_mut(&p.app_id)?;
        let (tree, refs) = tree::build(read, app.refs.next_first(), p.depth, p.max_nodes);
        app.refs = refs;
        let node_count = tree::count(&tree);
        Ok(SnapshotResult { tree, node_count, elapsed_ms: ms(self.clock.now().saturating_sub(start)) })
    }

    /// Read until `decide` is done or fails, or the deadline passes (then `timeout` with the last
    /// observation). Every read is fresh; busy apps are retried.
    fn read_until<T>(
        &mut self,
        pid: Pid,
        spec: &ReadSpec,
        sel: &Selector,
        (what, timeout_ms, end): (&str, u64, Duration),
        mut decide: impl FnMut(&[&RawNode]) -> Step<T>,
    ) -> Result<T, DomainError> {
        let mut reads = 0;
        loop {
            reads += 1;
            let budget = self.budget(end);
            let last = match self.platform.read(pid, spec, budget) {
                Ok(tree) => {
                    let found = decide::find(&tree, sel);
                    match decide(&found) {
                        Step::Done(t) => return Ok(t),
                        Step::Fail(e) => return Err(self.describe_candidates(pid, spec, sel, e)),
                        Step::Wait(why) => decide::observe(&found, why, reads),
                    }
                }
                Err(e) if e.is_transient() => Observation {
                    waiting_for: format!("the app to answer ({})", e.message),
                    reads,
                    ..Default::default()
                },
                Err(e) => return Err(platform_error(e)),
            };
            if !self.pause(end) {
                return Err(timeout_error(format!("{what} {sel}"), timeout_ms, last));
            }
        }
    }

    /// A strict error lists candidates by role, name and testId; when the lean read did not fetch
    /// names or testIds, read once more with them (failure path only).
    fn describe_candidates(&mut self, pid: Pid, spec: &ReadSpec, sel: &Selector, e: DomainError) -> DomainError {
        let wanted = PropSet::EMPTY.with(Prop::Name).with(Prop::TestId);
        if e.kind != ErrorKind::Strict || spec.props.union(wanted) == spec.props {
            return e;
        }
        let richer = ReadSpec { props: spec.props.union(wanted), ..*spec };
        match self.platform.read(pid, &richer, MIN_BUDGET * 10) {
            Ok(tree) => {
                let found = decide::find(&tree, sel);
                if found.len() > 1 {
                    decide::strict_error(sel, &found)
                } else {
                    e
                }
            }
            Err(_) => e,
        }
    }

    pub fn count(&mut self, p: CountParams) -> Result<CountResult, Failure> {
        p.selector.validate().map_err(invalid)?;
        let pid = self.app(&p.app_id)?.pid;
        let spec =
            ReadSpec { props: decide::props_for(&p.selector), max_depth: None, max_nodes: None, keep: Keep::Probe };
        let end = self.deadline(DEFAULT_TIMEOUT_MS);
        let tree = self.read_once(pid, &spec, end)?;
        Ok(CountResult { count: decide::find(&tree, &p.selector).len() })
    }

    pub fn click(&mut self, p: ClickParams) -> Result<ActionResult, Failure> {
        self.act_on(&p.app_id, &p.selector, Action::Click, p.timeout_ms, "click")
    }

    pub fn fill(&mut self, p: FillParams) -> Result<ActionResult, Failure> {
        self.act_on(&p.app_id, &p.selector, Action::Fill(p.value), p.timeout_ms, "fill")
    }

    fn act_on(
        &mut self,
        app_id: &str,
        sel: &Selector,
        action: Action,
        timeout_ms: u64,
        what: &str,
    ) -> Result<ActionResult, Failure> {
        sel.validate().map_err(invalid)?;
        let pid = self.app(app_id)?.pid;
        let end = self.deadline(timeout_ms);
        let spec = ReadSpec {
            props: decide::props_for(sel).union(decide::props_for_action()),
            max_depth: None,
            max_nodes: None,
            keep: Keep::Probe,
        };
        loop {
            let node = self.read_until(pid, &spec, sel, (what, timeout_ms, end), |f| decide::decide_action(sel, f))?;
            let budget = self.budget(end);
            match self.platform.act(node, &action, budget) {
                Ok(delivered) => return Ok(self.confirm(node, delivered, end)),
                // Gone between the read and the action: look again while there is time.
                Err(e) if e.kind == PlatformErrorKind::ElementGone && self.pause(end) => {}
                Err(e) => return Err(platform_error(e).into()),
            }
        }
    }

    /// Re-read the acted-on element until the proof holds or the effect window ends.
    fn confirm(&mut self, node: NodeId, delivered: Delivered, end: Duration) -> ActionResult {
        let route = delivered.route;
        let Some(proof) = delivered.proof else {
            return ActionResult { route, effect: Effect::Unverified };
        };
        let window_end = self.clock.now() + EFFECT_WINDOW.min(self.remaining(end));
        loop {
            let budget = self.budget(window_end);
            match self.platform.read_state(node, proof.kind(), budget) {
                Ok(seen) if decide::proof_holds(&proof, &seen) => {
                    return ActionResult { route, effect: Effect::Confirmed };
                }
                Ok(_) => {}
                Err(e) if e.is_transient() => {}
                // The element went away or cannot be read: the effect cannot be proven.
                Err(_) => return ActionResult { route, effect: Effect::Unverified },
            }
            if !self.pause(window_end) {
                return ActionResult { route, effect: Effect::Unverified };
            }
        }
    }

    pub fn expect(&mut self, p: ExpectParams) -> Result<ExpectResult, Failure> {
        let start = self.clock.now();
        p.selector.validate().map_err(invalid)?;
        let exp = Expectation::parse(p.condition, p.expected.as_deref()).map_err(invalid)?;
        let pid = self.app(&p.app_id)?.pid;
        let end = self.deadline(p.timeout_ms);
        let spec = ReadSpec {
            props: decide::props_for(&p.selector).union(exp.props()),
            max_depth: None,
            max_nodes: None,
            keep: Keep::Probe,
        };
        let sel = p.selector;
        self.read_until(pid, &spec, &sel, ("expect", p.timeout_ms, end), |f| decide::decide_expect(&sel, &exp, f))?;
        Ok(ExpectResult { elapsed_ms: ms(self.clock.now().saturating_sub(start)) })
    }

    pub fn screenshot(&mut self, p: AppParams) -> Result<spike_model::ScreenshotResult, Failure> {
        let pid = self.app(&p.app_id)?.pid;
        let end = self.deadline(DEFAULT_TIMEOUT_MS);
        let png = loop {
            let budget = self.budget(end);
            match self.platform.screenshot(pid, budget) {
                Ok(png) => break png,
                Err(e) if e.is_transient() && self.pause(end) => {}
                Err(e) => return Err(platform_error(e).into()),
            }
        };
        Ok(spike_model::ScreenshotResult {
            png_base64: crate::base64::encode(&png.bytes),
            width: png.width,
            height: png.height,
        })
    }

    pub fn foreground(&mut self) -> Result<ForegroundResult, Failure> {
        let f = self.platform.foreground().map_err(platform_error)?;
        Ok(ForegroundResult { pid: f.pid, title: f.title, cursor_x: f.cursor_x, cursor_y: f.cursor_y })
    }

    pub fn stats(&mut self) -> Result<StatsResult, Failure> {
        let s = self.platform.stats().map_err(platform_error)?;
        Ok(StatsResult { rss_bytes: s.rss_bytes, handle_count: s.handle_count })
    }

    // ---- refs (MCP) ------------------------------------------------------------------------

    fn resolve_ref(&self, app_id: &str, r: &str) -> Result<NodeId, Failure> {
        let app = self.app(app_id)?;
        match app.refs.lookup(r) {
            RefLookup::Node(id) => Ok(id),
            RefLookup::Root => Err(DomainError::new(
                ErrorKind::NotActionable,
                format!("{r} is the application root, which has no element to act on"),
            )
            .into()),
            RefLookup::Stale => Err(DomainError::new(ErrorKind::StaleRef, format!("{r} is from an older snapshot"))
                .with_hint("take a new snapshot and use its refs")
                .into()),
            RefLookup::Unknown => Err(DomainError::new(ErrorKind::NotFound, format!("no {r} in the last snapshot"))
                .with_hint("refs look like e12 and come from the latest snapshot")
                .into()),
        }
    }

    fn act_on_ref(&mut self, app_id: &str, r: &str, action: Action) -> Result<ActionResult, Failure> {
        let node = self.resolve_ref(app_id, r)?;
        let end = self.deadline(DEFAULT_TIMEOUT_MS);
        // An action is not retried: a busy app may still have received it.
        match self.platform.act(node, &action, self.budget(end)) {
            Ok(d) => Ok(self.confirm(node, d, end)),
            Err(e) if e.kind == PlatformErrorKind::ElementGone => {
                Err(DomainError::new(ErrorKind::StaleRef, format!("{r} no longer exists in the app"))
                    .with_hint("take a new snapshot")
                    .into())
            }
            Err(e) => Err(platform_error(e).into()),
        }
    }

    pub fn click_ref(&mut self, app_id: &str, r: &str) -> Result<ActionResult, Failure> {
        self.act_on_ref(app_id, r, Action::Click)
    }

    pub fn fill_ref(&mut self, app_id: &str, r: &str, value: &str) -> Result<ActionResult, Failure> {
        self.act_on_ref(app_id, r, Action::Fill(value.to_string()))
    }
}
