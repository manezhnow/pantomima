//! Pantomima backend for Windows UI Automation (IUIAutomation over COM).
//!
//! - Tree: the UIA control view, walked with a tree walker from the desktop root.
//!   Elements are identified by their UIA runtime id.
//! - Actions: the Invoke, Toggle, SelectionItem and ExpandCollapse patterns for clicks and
//!   the Value pattern for fills, all semantic routes that need no focus. Key presses use
//!   `SendInput` after focusing the element, so they are foreground input. Elements with
//!   none of those patterns are clicked at their centre with `SendInput` mouse events.
//!   A common file dialog's name box is filled by typing, since Windows 11 ignores its Value.
//! - Screenshots: `PrintWindow` of the element's top-level window, cut to the element's
//!   bounds; `BitBlt` from the screen when PrintWindow fails. The driver is per-monitor DPI
//!   aware, so bounds and pixels are both physical pixels.
//! - Uses the `uiautomation` crate, which wraps windows-rs.
//!
//! Next: a CacheRequest per query so one cross-process call fetches every property.

use pantomima_core::{Backend, BackendError};

#[cfg(target_os = "windows")]
mod capture;
#[cfg(target_os = "windows")]
mod record;
mod roles;
#[cfg(target_os = "windows")]
mod uia;

pub use roles::map_control_type;

pub const NAME: &str = "windows-uia";

/// Connect to UI Automation.
pub fn connect() -> Result<Box<dyn Backend>, BackendError> {
    #[cfg(target_os = "windows")]
    {
        Ok(Box::new(uia::UiaBackend::connect()?))
    }
    #[cfg(not(target_os = "windows"))]
    {
        Err(BackendError::Unsupported(format!("the {NAME} backend only runs on Windows")))
    }
}
