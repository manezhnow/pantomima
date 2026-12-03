//! The platform-neutral Pantomima engine.
//!
//! Selectors, strictness, auto-waiting and snapshots live here, next to the
//! accessibility tree, so retry loops never cross a process boundary.
//! Platform backends implement [`Backend`].

pub mod backend;
pub mod engine;
pub mod inspect;
pub mod keys;
pub mod pointer;
pub mod record;
pub mod selector;
pub mod text;
pub mod trace;

pub use backend::{
    read_subtree, Action, Backend, BackendError, CaptureKind, Image, NodeId, Pointer, TreeNode, UserEvent,
    UserEventKind,
};
pub use engine::{Capture, EngineError, Session, SnapshotOptions, WaitState, DEFAULT_TIMEOUT};
pub use inspect::InspectOptions;
pub use keys::{Chord, Key, ModKey, Modifiers, NamedKey};
pub use pantomima_protocol::MouseButton;
pub use record::RecordOptions;
pub use selector::{Selector, SelectorError};
