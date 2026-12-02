//! The platform-neutral Pantomima engine.
//!
//! Selectors, strictness, auto-waiting and snapshots live here, next to the
//! accessibility tree, so retry loops never cross a process boundary.
//! Platform backends implement [`Backend`].

pub mod backend;
pub mod engine;
pub mod inspect;
pub mod record;
pub mod selector;

pub use backend::{Action, Backend, BackendError, NodeId, UserEvent, UserEventKind};
pub use engine::{EngineError, Session, SnapshotOptions, WaitState, DEFAULT_TIMEOUT};
pub use inspect::InspectOptions;
pub use record::RecordOptions;
pub use selector::{Selector, SelectorError};
