//! Wire types for the Pantomima driver protocol.
//!
//! Clients (the TypeScript and Python libraries, the CLI, the MCP server) talk to
//! the driver with JSON-RPC 2.0, one JSON message per line over stdio.
//! `docs/protocol.md` describes every method; this crate is the source of truth
//! for the shapes.

use schemars::JsonSchema;
use serde::{Deserialize, Serialize};

mod methods;
mod schema;

pub use methods::*;
pub use schema::{method_names, schema, SCHEMA_PATH};

/// Bumped on any breaking change to methods or shapes.
pub const PROTOCOL_VERSION: u32 = 1;

/// Normalized role vocabulary, shared by every platform.
///
/// Backends map native roles (UIA control types, AX roles, AT-SPI roles,
/// Android and iOS classes later) onto this list. Names follow ARIA where an
/// ARIA role exists.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "lowercase")]
pub enum Role {
    Application,
    Window,
    Dialog,
    Button,
    Checkbox,
    Radio,
    Textbox,
    Combobox,
    List,
    Listitem,
    Menu,
    Menubar,
    Menuitem,
    Tab,
    Tablist,
    Tree,
    Treeitem,
    Table,
    Row,
    Cell,
    Slider,
    Progressbar,
    Scrollbar,
    Statusbar,
    Toolbar,
    Text,
    Image,
    Link,
    Group,
    Pane,
    Unknown,
}

impl Role {
    pub fn as_str(&self) -> &'static str {
        match self {
            Role::Application => "application",
            Role::Window => "window",
            Role::Dialog => "dialog",
            Role::Button => "button",
            Role::Checkbox => "checkbox",
            Role::Radio => "radio",
            Role::Textbox => "textbox",
            Role::Combobox => "combobox",
            Role::List => "list",
            Role::Listitem => "listitem",
            Role::Menu => "menu",
            Role::Menubar => "menubar",
            Role::Menuitem => "menuitem",
            Role::Tab => "tab",
            Role::Tablist => "tablist",
            Role::Tree => "tree",
            Role::Treeitem => "treeitem",
            Role::Table => "table",
            Role::Row => "row",
            Role::Cell => "cell",
            Role::Slider => "slider",
            Role::Progressbar => "progressbar",
            Role::Scrollbar => "scrollbar",
            Role::Statusbar => "statusbar",
            Role::Toolbar => "toolbar",
            Role::Text => "text",
            Role::Image => "image",
            Role::Link => "link",
            Role::Group => "group",
            Role::Pane => "pane",
            Role::Unknown => "unknown",
        }
    }

    pub fn parse(s: &str) -> Option<Role> {
        serde_json::from_value(serde_json::Value::String(s.to_ascii_lowercase())).ok()
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize, JsonSchema)]
pub struct Rect {
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
}

#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct States {
    pub visible: bool,
    pub enabled: bool,
    #[serde(default)]
    pub focused: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub checked: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub expanded: Option<bool>,
    #[serde(default)]
    pub selected: bool,
}

/// What a client learns about one element.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct ElementInfo {
    pub role: Role,
    pub name: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub value: Option<String>,
    /// AutomationId on Windows, AXIdentifier on macOS, accessible-id on Linux.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub test_id: Option<String>,
    /// The role as the platform reports it, for debugging and native selectors.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub native_role: Option<String>,
    /// Id of the process that owns the element, when the platform reports one.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub pid: Option<u32>,
    pub states: States,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub bounds: Option<Rect>,
}

/// How an action reached the app, from least to most intrusive.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "snake_case")]
pub enum ActionRoute {
    /// An accessibility pattern or action (UIA Invoke, AXPress, AT-SPI Action).
    Semantic,
    /// Synthesized input delivered to the app without taking focus or moving the cursor
    /// (macOS key presses posted to the app's process).
    BackgroundInput,
    /// Real input the user would notice: keys sent to the focused element, or pointer
    /// input that moves the cursor (Windows SendInput, macOS HID events, X11 XTest).
    ForegroundInput,
}

/// A pointer button, for `locator.click`.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "lowercase")]
pub enum MouseButton {
    #[default]
    Left,
    Right,
    Middle,
}

/// Whether the driver could confirm the action had an effect.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "snake_case")]
pub enum Effect {
    /// Read back from the accessibility tree.
    Confirmed,
    /// Delivered, but nothing in the tree can prove it worked.
    Unverifiable,
    /// Delivered, and the tree shows no change where one was expected.
    SuspectedNoop,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct ActionResult {
    pub route: ActionRoute,
    pub effect: Effect,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct Snapshot {
    /// Refs in `text` look like `s3e12`; they only resolve while `s3` is the
    /// latest snapshot of the session.
    pub snapshot_id: String,
    pub text: String,
}

/// A PNG of an element or a window, from `element.screenshot` or `window.screenshot`.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct Screenshot {
    /// Always `image/png` for now.
    pub mime_type: String,
    /// The image, base64-encoded.
    pub data: String,
    /// Size of the image in pixels.
    pub width: u32,
    pub height: u32,
    /// Image pixels per unit of `bounds`: 2 on a Retina display, where bounds are in points.
    pub scale: f64,
    /// The area captured, in the same screen coordinates as `ElementInfo.bounds`. Parts of an
    /// element outside its window or the screen are cut off.
    pub bounds: Rect,
}

/// One element of an [`Inspection`].
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct InspectedElement {
    /// A ref like `s3e12`, valid while this inspection is the latest snapshot.
    #[serde(rename = "ref")]
    pub reference: String,
    /// 0 for the window (or scope), 1 for its children, and so on.
    pub depth: usize,
    /// A selector that matches this element and nothing else right now, starting
    /// from the window, for tests and scripts.
    pub selector: String,
    pub info: ElementInfo,
}

/// The tree of one window, with refs and suggested selectors (`inspect`).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct Inspection {
    /// Inspections are snapshots: their refs replace the previous snapshot's.
    pub snapshot_id: String,
    /// The inspected window, or `None` when no window could be found.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub window: Option<ElementInfo>,
    /// Visible elements in tree order, the window first.
    pub elements: Vec<InspectedElement>,
    /// The same, as an outline with a selector on every line.
    pub text: String,
}

/// What a recorded action does, in the client's terms.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "snake_case")]
pub enum RecordedKind {
    Click,
    Fill,
}

/// One thing a person did while recording (`recorder.poll`).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct RecordedAction {
    pub action: RecordedKind,
    /// A selector that matched the element, and only it, when the action was seen.
    pub selector: String,
    /// The text, for `fill`.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub value: Option<String>,
    pub info: ElementInfo,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct Hello {
    pub protocol_version: u32,
    pub driver_version: String,
    pub backend: String,
    pub platform: String,
}

/// Machine-readable error kinds, sent in `error.data.kind`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "snake_case")]
pub enum ErrorKind {
    InvalidSelector,
    Timeout,
    StrictModeViolation,
    StaleRef,
    NotActionable,
    Unsupported,
    Backend,
    InvalidParams,
    MethodNotFound,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct ErrorData {
    pub kind: ErrorKind,
    /// Elements that matched, for strict mode violations and timeouts.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub candidates: Vec<ElementInfo>,
    /// A short hint an agent or a person can act on.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub hint: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize, JsonSchema)]
pub struct Request {
    pub jsonrpc: String,
    pub id: serde_json::Value,
    pub method: String,
    #[serde(default)]
    pub params: serde_json::Value,
}

#[derive(Debug, Clone, Serialize, Deserialize, JsonSchema)]
pub struct RpcError {
    pub code: i64,
    pub message: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub data: Option<ErrorData>,
}

#[derive(Debug, Clone, Serialize, Deserialize, JsonSchema)]
pub struct Response {
    pub jsonrpc: String,
    pub id: serde_json::Value,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub result: Option<serde_json::Value>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub error: Option<RpcError>,
}

impl Response {
    pub fn ok(id: serde_json::Value, result: serde_json::Value) -> Self {
        Response { jsonrpc: "2.0".into(), id, result: Some(result), error: None }
    }

    pub fn err(id: serde_json::Value, error: RpcError) -> Self {
        Response { jsonrpc: "2.0".into(), id, result: None, error: Some(error) }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn role_round_trips_through_its_name() {
        for role in [Role::Button, Role::Textbox, Role::Menuitem, Role::Statusbar] {
            assert_eq!(Role::parse(role.as_str()), Some(role));
        }
        assert_eq!(Role::parse("Button"), Some(Role::Button));
        assert_eq!(Role::parse("nope"), None);
    }
}
