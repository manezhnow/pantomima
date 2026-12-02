//! Pantomima backend for the Linux AT-SPI2 (over D-Bus).
//!
//! Status: not implemented yet; this crate fixes the seam so the driver can
//! select it. Implementation is milestone M1.
//!
//! Plan:
//! - Tree: AT-SPI2 Accessible and Component interfaces over D-Bus.
//! - Actions: the AT-SPI Action and EditableText interfaces first; XTest on X11; the RemoteDesktop portal or libei on Wayland, refusing background raw input where it is not possible.
//! - Crates to evaluate: `atspi` and `zbus`.

use pantomima_core::{Backend, BackendError};

pub const NAME: &str = "linux-atspi";

/// Connect to the platform accessibility tree.
pub fn connect() -> Result<Box<dyn Backend>, BackendError> {
    if cfg!(target_os = "linux") {
        Err(BackendError::Unsupported(format!("the {NAME} backend is not implemented yet (milestone M1)")))
    } else {
        Err(BackendError::Unsupported(format!("the {NAME} backend only runs on linux")))
    }
}
