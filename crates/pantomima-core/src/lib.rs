//! The platform-neutral Pantomima engine.
//!
//! Selectors, strictness, auto-waiting and snapshots live here, next to the
//! accessibility tree, so retry loops never cross a process boundary.
//! Platform backends implement [`Backend`].

pub mod backend;
pub mod engine;
pub mod inspect;
pub mod pointer;
pub mod selector;

pub use backend::{Action, Backend, BackendError, NodeId, Pointer};
pub use engine::{EngineError, Session, SnapshotOptions, WaitState, DEFAULT_TIMEOUT};
pub use inspect::InspectOptions;
pub use pantomima_protocol::MouseButton;
pub use selector::{Selector, SelectorError};
