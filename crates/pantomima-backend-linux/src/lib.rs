//! Pantomima backend for Linux AT-SPI2, spoken directly over D-Bus.
//!
//! - Tree: the AT-SPI `Accessible` interface (children, role name, name, state set),
//!   plus `Text` for values and `Component` for bounds.
//! - Actions: the AT-SPI `Action` interface for clicks and `EditableText` for fills, both
//!   semantic routes that need no focus. Key presses, and clicks on elements without an
//!   action, go through the registry's DeviceEventController, which injects them with XTest
//!   on X11 (Wayland needs the RemoteDesktop portal or libei, not implemented yet).
//! - Screenshots: `GetImage` of the element's (or window's) screen extents on X11.
//!
//! Any toolkit with an AT-SPI bridge works: GTK, Qt, Electron and Chromium with
//! accessibility on, Firefox, LibreOffice, Java with the ATK wrapper.

use pantomima_core::{Backend, BackendError};

#[cfg(target_os = "linux")]
mod atspi;
#[cfg_attr(not(target_os = "linux"), allow(dead_code))]
mod keys;
#[cfg(target_os = "linux")]
mod record;
mod roles;
#[cfg(target_os = "linux")]
mod x11;

pub use roles::map_role;

pub const NAME: &str = "linux-atspi";

/// Connect to the accessibility bus of the current session.
pub fn connect() -> Result<Box<dyn Backend>, BackendError> {
    #[cfg(target_os = "linux")]
    {
        Ok(Box::new(atspi::AtspiBackend::connect()?))
    }
    #[cfg(not(target_os = "linux"))]
    {
        Err(BackendError::Unsupported(format!("the {NAME} backend only runs on Linux")))
    }
}
