//! Params and results of the driver's methods.
//!
//! Every method's params are one of these structs, so the driver, the schema and the
//! clients agree on field names and on which fields are required. `schema.rs` lists which
//! method takes which.

use std::collections::BTreeMap;

use schemars::JsonSchema;
use serde::{Deserialize, Serialize};

use crate::{ElementInfo, MouseButton};

/// A selector, for methods that only read (`locator.count`) or take no other input
/// (`locator.select`, `locator.hover`, screenshots, ...).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct LocatorParams {
    pub selector: String,
    /// How long to wait for exactly one actionable match (default 5000). `locator.count` ignores it.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub timeout_ms: Option<u64>,
}

/// `locator.click`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct ClickParams {
    pub selector: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub timeout_ms: Option<u64>,
    /// Default `left`. Any other button, or more than one click, uses pointer input.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub button: Option<MouseButton>,
    /// 1 to 3 (default 1); 2 is a double click.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub click_count: Option<u32>,
}

/// `locator.fill`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct FillParams {
    pub selector: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub timeout_ms: Option<u64>,
    /// Replaces the element's value. On a slider, a number such as `"75"`.
    pub text: String,
}

/// `locator.press`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct PressParams {
    pub selector: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub timeout_ms: Option<u64>,
    /// A key or chord such as `Enter` or `Mod+S` (`Mod` is Ctrl, or Cmd on macOS).
    pub key: String,
}

/// `locator.selectOption`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct SelectOptionParams {
    pub selector: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub timeout_ms: Option<u64>,
    /// The exact name of the option to select.
    pub option: String,
}

/// `locator.scroll`: wheel notches; give at least one of the two.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct ScrollParams {
    pub selector: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub timeout_ms: Option<u64>,
    /// Positive scrolls right, at most 100 per call.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub delta_x: Option<i32>,
    /// Positive scrolls down, at most 100 per call.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub delta_y: Option<i32>,
}

/// `locator.dragTo`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct DragToParams {
    pub selector: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub timeout_ms: Option<u64>,
    /// Selector of the element to drop on.
    pub target: String,
}

/// What `locator.waitFor` waits for.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "lowercase")]
pub enum WaitForState {
    /// At least one match exists.
    Attached,
    /// No match exists.
    Detached,
    /// At least one match is visible.
    #[default]
    Visible,
    /// No match is visible.
    Hidden,
}

/// `locator.waitFor`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct WaitForParams {
    pub selector: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub timeout_ms: Option<u64>,
    /// Default `visible`.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub state: Option<WaitForState>,
}

/// `snapshot`.
#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct SnapshotParams {
    /// Only this element's subtree.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub scope: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub depth: Option<usize>,
}

/// `inspect`.
#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct InspectParams {
    /// Inspect this element instead of the focused window.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub scope: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub depth: Option<usize>,
    /// Never pick a window of these processes (such as the terminal running the CLI).
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub ignore_pids: Vec<u32>,
}

/// `recorder.start`.
#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct RecorderStartParams {
    /// Don't record what happens in these processes.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub ignore_pids: Vec<u32>,
}

/// `app.launch`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct LaunchParams {
    /// Executable path or a name looked up on `PATH`.
    pub path: String,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub args: Vec<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub cwd: Option<String>,
    /// Extra environment variables, added to the driver's own.
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    pub env: BTreeMap<String, String>,
    /// How long to wait for the first window (default 30000).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub timeout_ms: Option<u64>,
    /// Wait for a visible top-level window owned by the new process (default true).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub wait_for_window: Option<bool>,
    /// Leave the app running, and out of the driver's hands, when the driver exits.
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub detach: bool,
}

/// `app.close`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct PidParams {
    pub pid: u32,
}

/// What `app.launch` returns.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct Launched {
    pub pid: u32,
    /// The first visible window of the process, unless launched with `waitForWindow: false`.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub window: Option<ElementInfo>,
    /// The launcher handed off to another process (`calc.exe` starting the Store Calculator):
    /// `pid` is that process. When it showed no window before the launch, the driver treats it as
    /// its own: `app.close` and shutdown end it (politely, then forcibly after 2 s). When it was
    /// already running (the user's Store Notepad), it is left alone and `app.close` refuses it.
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub handed_off: bool,
}

/// What `app.close` returns.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct Closed {
    /// `null` when the platform reports no code, e.g. the app was killed by a signal.
    pub exit_code: Option<i32>,
}
