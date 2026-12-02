//! Pantomima backend for the macOS Accessibility API (AXUIElement).
//!
//! Status: not implemented yet; this crate fixes the seam so the driver can
//! select it. Implementation is milestone M1.
//!
//! Plan:
//! - Tree: `AXUIElementCopyAttributeValue` batched with `AXUIElementCopyMultipleAttributeValues`; AXObserver for change events.
//! - Actions: `AXPress` and attribute writes first; scoped CGEvents for background input; ScreenCaptureKit for screenshots.
//! - Permissions: Accessibility and Screen Recording belong to a signed `Pantomima.app` helper that hosts the driver.
//! - Crates to evaluate: `objc2`, `accessibility`, `accessibility-sys`, `core-graphics`.

use pantomima_core::{Backend, BackendError};

pub const NAME: &str = "macos-ax";

/// Connect to the platform accessibility tree.
pub fn connect() -> Result<Box<dyn Backend>, BackendError> {
    if cfg!(target_os = "macos") {
        Err(BackendError::Unsupported(format!("the {NAME} backend is not implemented yet (milestone M1)")))
    } else {
        Err(BackendError::Unsupported(format!("the {NAME} backend only runs on macos")))
    }
}
