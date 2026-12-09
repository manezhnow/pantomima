//! The ports of the engine: what it needs from a platform (UIA, AX, a fake) and from time.
//! Data and traits only: no I/O, no clock, no OS.

#![forbid(unsafe_code)]

mod table;

use std::time::Duration;

pub use spike_model::{Bounds, Pid, Prop, Role, Route};
pub use table::NodeTable;

/// A native element read by a platform, valid until that platform's next read of the same kind
/// (`Keep`) for the same app. Opaque to the engine.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub struct NodeId {
    pub generation: u32,
    pub index: u32,
}

/// A set of `Prop`s.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct PropSet(u16);

impl PropSet {
    pub const EMPTY: PropSet = PropSet(0);

    fn bit(p: Prop) -> u16 {
        1 << Prop::ALL.iter().position(|q| *q == p).expect("every Prop is in Prop::ALL")
    }

    pub fn all() -> PropSet {
        Prop::ALL.iter().copied().collect()
    }

    pub fn with(mut self, p: Prop) -> PropSet {
        self.0 |= Self::bit(p);
        self
    }

    pub fn contains(self, p: Prop) -> bool {
        self.0 & Self::bit(p) != 0
    }

    pub fn is_empty(self) -> bool {
        self.0 == 0
    }

    pub fn union(self, other: PropSet) -> PropSet {
        PropSet(self.0 | other.0)
    }
}

impl FromIterator<Prop> for PropSet {
    fn from_iter<I: IntoIterator<Item = Prop>>(iter: I) -> Self {
        iter.into_iter().fold(PropSet::EMPTY, PropSet::with)
    }
}

/// Which handle table a read fills: a snapshot's refs live until the next snapshot; a probe (the
/// reads of a wait loop, a count) lives until the next probe. Neither invalidates the other.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum Keep {
    Probe,
    Snapshot,
}

/// What a tree read fetches from the OS. Properties not in `props` must not be read at all.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct ReadSpec {
    pub props: PropSet,
    /// Levels below each top-level window to read; `Some(0)` reads the windows only.
    pub max_depth: Option<u32>,
    /// Stop after this many elements (windows included).
    pub max_nodes: Option<usize>,
    pub keep: Keep,
}

/// One element as a platform read it. Fields outside the ReadSpec are `None`.
#[derive(Debug, Clone, PartialEq)]
pub struct RawNode {
    pub id: NodeId,
    pub role: Role,
    pub name: Option<String>,
    pub test_id: Option<String>,
    pub value: Option<String>,
    pub enabled: Option<bool>,
    pub checked: Option<bool>,
    pub bounds: Option<Bounds>,
    pub focused: Option<bool>,
    pub offscreen: Option<bool>,
    pub children: Vec<RawNode>,
}

impl RawNode {
    /// A node with only its id and role, the rest to be filled in.
    pub fn bare(id: NodeId, role: Role) -> RawNode {
        RawNode {
            id,
            role,
            name: None,
            test_id: None,
            value: None,
            enabled: None,
            checked: None,
            bounds: None,
            focused: None,
            offscreen: None,
            children: Vec::new(),
        }
    }
}

/// Every top-level window of one app.
#[derive(Debug, Clone, PartialEq)]
pub struct AppTree {
    /// The process name, for the synthetic `application` root.
    pub app_name: String,
    pub windows: Vec<RawNode>,
}

/// An action the engine asks a platform to perform on one element, through a semantic route.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Action {
    Click,
    Fill(String),
}

/// A piece of element state a proof is about.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum StateKind {
    Checked,
    Selected,
    Expanded,
    Value,
}

/// A fresh reading of one `StateKind`.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum StateValue {
    Bool(bool),
    Text(String),
    /// The element does not have this state (any more).
    Missing,
}

/// What should be true once an action has landed. The engine re-reads until it holds.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Proof {
    Checked(bool),
    Selected(bool),
    Expanded(bool),
    Value(String),
}

impl Proof {
    pub fn kind(&self) -> StateKind {
        match self {
            Proof::Checked(_) => StateKind::Checked,
            Proof::Selected(_) => StateKind::Selected,
            Proof::Expanded(_) => StateKind::Expanded,
            Proof::Value(_) => StateKind::Value,
        }
    }
}

/// An action the platform delivered, and how to prove it landed (`None`: no generic proof).
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Delivered {
    pub route: Route,
    pub proof: Option<Proof>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Png {
    pub bytes: Vec<u8>,
    pub width: u32,
    pub height: u32,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Foreground {
    pub pid: Pid,
    pub title: String,
    pub cursor_x: i32,
    pub cursor_y: i32,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ProcessStats {
    pub rss_bytes: u64,
    pub handle_count: Option<u32>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum PlatformErrorKind {
    /// The app did not answer in time (UIA timeout, kAXErrorCannotComplete): retry until the deadline.
    Busy,
    /// The element went away between the read and this call.
    ElementGone,
    /// The NodeId belongs to a table that a newer read replaced.
    StaleNode,
    /// The process is not running.
    AppGone,
    /// The element has no semantic route for this action.
    NoRoute,
    /// The element exists but refuses the action (read-only value, disabled).
    NotActionable,
    Unsupported,
    /// The OS does not let this process do it (Accessibility or Screen Recording not granted).
    NotPermitted,
    Failed,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct PlatformError {
    pub kind: PlatformErrorKind,
    pub message: String,
    pub hint: Option<String>,
}

impl PlatformError {
    pub fn new(kind: PlatformErrorKind, message: impl Into<String>) -> Self {
        PlatformError { kind, message: message.into(), hint: None }
    }

    pub fn with_hint(mut self, hint: impl Into<String>) -> Self {
        self.hint = Some(hint.into());
        self
    }

    /// Worth another try within the deadline.
    pub fn is_transient(&self) -> bool {
        matches!(self.kind, PlatformErrorKind::Busy | PlatformErrorKind::ElementGone)
    }
}

impl std::fmt::Display for PlatformError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "{:?}: {}", self.kind, self.message)
    }
}

pub type PResult<T> = Result<T, PlatformError>;

/// An OS accessibility layer. Every call is one bounded unit of work: adapters never wait for an
/// effect (the engine does). `budget` is what is left of the caller's deadline; adapters set their
/// IPC timeouts (UIA connection/transaction timeout, AX messaging timeout) from it.
pub trait Platform {
    /// `"windows"`, `"macos"`, or the name of a fake.
    fn name(&self) -> &'static str;
    /// The JSON-RPC methods that work on this platform.
    fn capabilities(&self) -> Vec<&'static str>;

    /// Start a process (an `.exe`, an `.app` bundle or an executable). Does not wait for it.
    fn spawn(&mut self, path: &str, args: &[String]) -> PResult<Pid>;
    fn is_running(&mut self, pid: Pid) -> bool;
    /// Whether the process shows a top-level window now.
    fn has_window(&mut self, pid: Pid, budget: Duration) -> PResult<bool>;
    /// Ask the app to quit (WM_CLOSE, SIGTERM). Does not wait.
    fn request_close(&mut self, pid: Pid) -> PResult<()>;
    fn kill(&mut self, pid: Pid) -> PResult<()>;
    /// Drop whatever the platform keeps for this process (handles, element tables).
    fn forget(&mut self, pid: Pid);

    /// Every top-level window of the app, with what `spec` asks for, in one bounded read.
    fn read(&mut self, pid: Pid, spec: &ReadSpec, budget: Duration) -> PResult<AppTree>;
    /// A fresh (uncached) reading of one piece of state of one element.
    fn read_state(&mut self, node: NodeId, kind: StateKind, budget: Duration) -> PResult<StateValue>;
    /// Deliver an action through the first semantic route the element offers.
    fn act(&mut self, node: NodeId, action: &Action, budget: Duration) -> PResult<Delivered>;

    /// The app's frontmost window, captured without bringing it forward.
    fn screenshot(&mut self, pid: Pid, budget: Duration) -> PResult<Png>;
    fn foreground(&mut self) -> PResult<Foreground>;
    /// The driver process's own resources.
    fn stats(&mut self) -> PResult<ProcessStats>;
}

/// The only source of time for the engine.
pub trait Clock {
    /// Monotonic time since an arbitrary origin.
    fn now(&self) -> Duration;
    fn sleep(&self, d: Duration);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn prop_set_holds_what_was_put_in() {
        let s: PropSet = [Prop::Name, Prop::Offscreen].into_iter().collect();
        assert!(s.contains(Prop::Name) && s.contains(Prop::Offscreen));
        assert!(!s.contains(Prop::Value));
        assert!(PropSet::EMPTY.is_empty());
        assert!(Prop::ALL.iter().all(|p| PropSet::all().contains(*p)));
    }
}
