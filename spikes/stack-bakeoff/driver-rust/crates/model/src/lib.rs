//! Wire types of the spike driver: what goes over JSON-RPC and what the engine decides about.
//! Depends on serde only: no I/O, no clock, no OS.

#![forbid(unsafe_code)]

mod error;
mod node;
mod role;
mod selector;
mod wire;

pub use error::{Candidate, DomainError, ErrorKind, Failure, Observation, ObservedNode};
pub use node::{Bounds, Node, Prop};
pub use role::Role;
pub use selector::{Condition, Selector};
pub use wire::*;

/// The default of every `timeoutMs`.
pub const DEFAULT_TIMEOUT_MS: u64 = 5000;
