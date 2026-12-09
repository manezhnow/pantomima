//! The macOS adapter: AX (`AXUIElementCopyMultipleAttributeValues`, one call per element) for trees
//! and semantic actions, signals for processes, ScreenCaptureKit for screenshots. It never waits for
//! an effect; the engine does.

pub mod label;
mod roles;

pub use roles::role_of;

#[cfg(target_os = "macos")]
mod ax;
#[cfg(target_os = "macos")]
mod capture;
#[cfg(target_os = "macos")]
mod platform;
#[cfg(target_os = "macos")]
mod process;

#[cfg(target_os = "macos")]
pub use platform::MacPlatform;
