//! Params and results of the JSON-RPC methods (SPEC section 3). Unknown fields are refused, so a
//! misspelt parameter is a -32602 instead of a silently ignored option.

use serde::{Deserialize, Serialize};

use crate::{Condition, Node, Prop, Selector};

/// The pid of a process on the platform.
pub type Pid = u32;

fn default_timeout() -> u64 {
    crate::DEFAULT_TIMEOUT_MS
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Empty {}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct HelloResult {
    pub name: String,
    pub version: String,
    pub stack: String,
    pub platform: String,
    pub capabilities: Vec<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct LaunchParams {
    pub path: String,
    #[serde(default)]
    pub args: Vec<String>,
    #[serde(default = "default_timeout")]
    pub timeout_ms: u64,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LaunchResult {
    pub app_id: String,
    pub pid: Pid,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct AttachParams {
    pub pid: Pid,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AttachResult {
    pub app_id: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct CloseParams {
    pub app_id: String,
    #[serde(default = "default_timeout")]
    pub timeout_ms: u64,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct SnapshotParams {
    pub app_id: String,
    #[serde(default)]
    pub depth: Option<u32>,
    #[serde(default)]
    pub props: Option<Vec<Prop>>,
    #[serde(default)]
    pub max_nodes: Option<usize>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SnapshotResult {
    pub tree: Node,
    pub node_count: usize,
    pub elapsed_ms: u64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct CountParams {
    pub app_id: String,
    pub selector: Selector,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct CountResult {
    pub count: usize,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct ClickParams {
    pub app_id: String,
    pub selector: Selector,
    #[serde(default = "default_timeout")]
    pub timeout_ms: u64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct FillParams {
    pub app_id: String,
    pub selector: Selector,
    pub value: String,
    #[serde(default = "default_timeout")]
    pub timeout_ms: u64,
}

/// How an action reached the element.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum Route {
    Invoke,
    Toggle,
    Select,
    Expand,
    Press,
    Value,
}

impl Route {
    pub fn as_str(self) -> &'static str {
        match self {
            Route::Invoke => "invoke",
            Route::Toggle => "toggle",
            Route::Select => "select",
            Route::Expand => "expand",
            Route::Press => "press",
            Route::Value => "value",
        }
    }
}

/// Whether the engine saw the action's proof hold.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum Effect {
    Confirmed,
    Unverified,
}

impl Effect {
    pub fn as_str(self) -> &'static str {
        match self {
            Effect::Confirmed => "confirmed",
            Effect::Unverified => "unverified",
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub struct ActionResult {
    pub route: Route,
    pub effect: Effect,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct ExpectParams {
    pub app_id: String,
    pub selector: Selector,
    pub condition: Condition,
    #[serde(default)]
    pub expected: Option<String>,
    #[serde(default = "default_timeout")]
    pub timeout_ms: u64,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ExpectResult {
    pub elapsed_ms: u64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct AppParams {
    pub app_id: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ScreenshotResult {
    pub png_base64: String,
    pub width: u32,
    pub height: u32,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ForegroundResult {
    pub pid: Pid,
    pub title: String,
    pub cursor_x: i32,
    pub cursor_y: i32,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct StatsResult {
    pub rss_bytes: u64,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub handle_count: Option<u32>,
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn timeouts_default_to_5000() {
        let p: ClickParams =
            serde_json::from_value(serde_json::json!({"appId": "a1", "selector": {"testId": "x"}})).unwrap();
        assert_eq!(p.timeout_ms, 5000);
    }

    #[test]
    fn unknown_params_are_refused() {
        let r = serde_json::from_value::<ClickParams>(
            serde_json::json!({"appId": "a1", "selector": {"testId": "x"}, "timeout": 3}),
        );
        assert!(r.is_err());
    }
}
