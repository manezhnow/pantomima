//! Pantomima backend for the macOS Accessibility API (AXUIElement).
//!
//! - Tree: apps are found from the window server's window list (CGWindowListCopyWindowInfo),
//!   then each app's `AXWindows` and every element's `AXChildren`.
//! - Actions: `AXPress` (or `AXPick`, `AXConfirm`, `AXOpen`) for clicks and a settable
//!   `AXValue` for fills, semantic routes that need no focus. Key presses focus the element
//!   (`AXFocused`) and post CGEvents to the app's process only (`CGEventPostToPid`).
//! - Pointer: clicks on elements without a press action, and hover, right and double clicks,
//!   the wheel and drags, are events posted to the HID stream (`CGEventPost`) after raising
//!   the app, so the cursor moves. AppKit does not act on mouse events posted to a process.
//! - Screenshots: ScreenCaptureKit (macOS 14+) captures the element's window, even when it is
//!   covered, cropped to the element. This needs the Screen Recording permission.
//! - Permissions: the process that runs the driver must be trusted for Accessibility
//!   (System Settings > Privacy & Security > Accessibility). A signed `Pantomima.app`
//!   helper that owns this permission is planned.

use pantomima_core::{Backend, BackendError};

#[cfg(target_os = "macos")]
mod ax;
#[cfg(target_os = "macos")]
mod capture;
#[cfg_attr(not(target_os = "macos"), allow(dead_code))]
mod keys;
#[cfg(target_os = "macos")]
mod record;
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
