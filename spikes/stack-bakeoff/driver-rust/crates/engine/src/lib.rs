//! The engine: pure decisions (`decide`, `tree`) and the shell that owns waiting (`Engine`).
//! Synchronous; time comes only through the `Clock` port.

#![forbid(unsafe_code)]

mod base64;
pub mod decide;
mod shell;
pub mod tree;

pub use shell::{platform_error, Engine, EFFECT_WINDOW, POLL};
