//! Pantomima backend for the macOS Accessibility API (AXUIElement).
//!
//! - Tree: apps are found from the window server's window list (CGWindowListCopyWindowInfo),
//!   then each app's `AXWindows` and every element's `AXChildren`.
//! - Actions: `AXPress` (or `AXPick`, `AXConfirm`, `AXOpen`) for clicks and a settable
//!   `AXValue` for fills, semantic routes that need no focus. Key presses focus the element
//!   (`AXFocused`) and post CGEvents to the app's process only (`CGEventPostToPid`).
//! - Pointer: elements without a press action are clicked, and right and double clicks and
//!   drags made, with mouse events posted to their app (`CGEventPostToPid`). Hover and the
//!   wheel are posted to the HID stream, so the cursor moves.
//! - Permissions: the process that runs the driver must be trusted for Accessibility
//!   (System Settings > Privacy & Security > Accessibility). A signed `Pantomima.app`
//!   helper that owns this permission is planned.

use pantomima_core::{Backend, BackendError};

#[cfg(target_os = "macos")]
mod ax;
#[cfg_attr(not(target_os = "macos"), allow(dead_code))]
mod keys;
mod roles;

pub use roles::map_role;

pub const NAME: &str = "macos-ax";

/// Connect to the Accessibility API.
pub fn connect() -> Result<Box<dyn Backend>, BackendError> {
    #[cfg(target_os = "macos")]
    {
        Ok(Box::new(ax::AxBackend::connect()?))
    }
    #[cfg(not(target_os = "macos"))]
    {
        Err(BackendError::Unsupported(format!("the {NAME} backend only runs on macOS")))
    }
}
