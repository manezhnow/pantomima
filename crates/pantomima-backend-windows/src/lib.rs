//! Pantomima backend for the Windows UI Automation (IUIAutomation over COM).
//!
//! Status: not implemented yet; this crate fixes the seam so the driver can
//! select it. Implementation is milestone M1.
//!
//! Plan:
//! - Tree: `IUIAutomation` with a CacheRequest per query, so one cross-process call fetches every property the engine needs.
//! - Actions: Invoke, Value, Toggle, ExpandCollapse, SelectionItem patterns first; window messages for background input; `SendInput` last.
//! - Crates to evaluate: `windows` (windows-rs) and `uiautomation`.

use pantomima_core::{Backend, BackendError};

pub const NAME: &str = "windows-uia";

/// Connect to the platform accessibility tree.
pub fn connect() -> Result<Box<dyn Backend>, BackendError> {
    if cfg!(target_os = "windows") {
        Err(BackendError::Unsupported(format!("the {NAME} backend is not implemented yet (milestone M1)")))
    } else {
        Err(BackendError::Unsupported(format!("the {NAME} backend only runs on windows")))
    }
}
