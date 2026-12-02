//! An in-memory backend built from a JSON fixture.
//!
//! It lets the engine, the driver and every client be tested on any machine,
//! including CI runners with no desktop. See `fixtures/notepad.json`.

use std::time::{Duration, Instant};

use pantomima_core::{Action, Backend, BackendError, NodeId, UserEvent, UserEventKind};
use pantomima_protocol::{ActionResult, ActionRoute, Effect, ElementInfo, Role, States};
use serde::Deserialize;

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Fixture {
    pub windows: Vec<FixtureNode>,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct FixtureNode {
    pub role: Role,
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub value: Option<String>,
    #[serde(default)]
    pub test_id: Option<String>,
    #[serde(default = "yes")]
    pub visible: bool,
    #[serde(default = "yes")]
    pub enabled: bool,
    #[serde(default)]
    pub checked: Option<bool>,
    /// Has keyboard focus. A window with this set is the focused window.
    #[serde(default)]
    pub focused: bool,
    /// Hidden until this many milliseconds after the backend starts.
    #[serde(default)]
    pub appear_after_ms: Option<u64>,
    /// Disabled until this many milliseconds after the backend starts.
    #[serde(default)]
    pub enable_after_ms: Option<u64>,
    #[serde(default)]
    pub on_click: Option<OnClick>,
    /// Owning process id; children inherit it from their window.
    #[serde(default)]
    pub pid: Option<u32>,
    #[serde(default)]
    pub children: Vec<FixtureNode>,
}

fn yes() -> bool {
    true
}

#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct OnClick {
    /// Rename the element with this test id.
    pub set_name: Option<SetName>,
    /// Toggle the clicked element's `checked` state.
    #[serde(default)]
    pub toggle: bool,
}

#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SetName {
    pub test_id: String,
    pub name: String,
}

struct Node {
    role: Role,
    name: String,
    value: Option<String>,
    test_id: Option<String>,
    visible: bool,
    enabled: bool,
    checked: Option<bool>,
    focused: bool,
    appear_after: Option<Duration>,
    enable_after: Option<Duration>,
    on_click: Option<OnClick>,
    pid: Option<u32>,
    children: Vec<usize>,
}

pub struct MockBackend {
    nodes: Vec<Node>,
    roots: Vec<usize>,
    started: Instant,
    /// Every action performed, for assertions in tests.
    pub log: Vec<String>,
    /// While recording, actions are reported back as if a person had done them.
    recording: Option<Vec<UserEvent>>,
}

impl MockBackend {
    pub fn from_json(json: &str) -> Result<Self, String> {
        let fixture: Fixture = serde_json::from_str(json).map_err(|e| format!("invalid fixture: {e}"))?;
        let mut backend = MockBackend {
            nodes: Vec::new(),
            roots: Vec::new(),
            started: Instant::now(),
            log: Vec::new(),
            recording: None,
        };
        for w in fixture.windows {
            let id = backend.add(w, None);
            backend.roots.push(id);
        }
        Ok(backend)
    }

    fn add(&mut self, n: FixtureNode, parent_pid: Option<u32>) -> usize {
        let id = self.nodes.len();
        let pid = n.pid.or(parent_pid);
        self.nodes.push(Node {
            role: n.role,
            name: n.name,
            value: n.value,
            test_id: n.test_id,
            visible: n.visible,
            enabled: n.enabled,
            checked: n.checked,
            focused: n.focused,
            appear_after: n.appear_after_ms.map(Duration::from_millis),
            enable_after: n.enable_after_ms.map(Duration::from_millis),
            on_click: n.on_click,
            pid,
            children: Vec::new(),
        });
        let children: Vec<usize> = n.children.into_iter().map(|c| self.add(c, pid)).collect();
        self.nodes[id].children = children;
        id
    }

    fn idx(&self, node: &NodeId) -> Result<usize, BackendError> {
        node.0.parse::<usize>().ok().filter(|i| *i < self.nodes.len()).ok_or(BackendError::Gone)
    }

    fn elapsed_past(&self, d: Option<Duration>) -> bool {
        d.is_none_or(|d| self.started.elapsed() >= d)
    }
}

impl Backend for MockBackend {
    fn name(&self) -> &'static str {
        "mock"
    }

    fn roots(&mut self) -> Result<Vec<NodeId>, BackendError> {
        Ok(self.roots.iter().map(|i| NodeId(i.to_string())).collect())
    }

    fn children(&mut self, node: &NodeId) -> Result<Vec<NodeId>, BackendError> {
        let i = self.idx(node)?;
        Ok(self.nodes[i].children.iter().map(|c| NodeId(c.to_string())).collect())
    }

    fn info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError> {
        let i = self.idx(node)?;
        let n = &self.nodes[i];
        Ok(ElementInfo {
            role: n.role,
            name: n.name.clone(),
            value: n.value.clone(),
            test_id: n.test_id.clone(),
            native_role: Some(format!("mock:{}", n.role.as_str())),
            pid: n.pid,
            states: States {
                visible: n.visible && self.elapsed_past(n.appear_after),
                enabled: n.enabled && self.elapsed_past(n.enable_after),
                checked: n.checked,
                focused: n.focused,
                ..States::default()
            },
            bounds: None,
        })
    }

    fn start_recording(&mut self) -> Result<(), BackendError> {
        self.recording = Some(Vec::new());
        Ok(())
    }

    fn user_events(&mut self) -> Result<Vec<UserEvent>, BackendError> {
        Ok(self.recording.as_mut().map(std::mem::take).unwrap_or_default())
    }

    fn stop_recording(&mut self) {
        self.recording = None;
    }

    fn perform(&mut self, node: &NodeId, action: &Action) -> Result<ActionResult, BackendError> {
        let i = self.idx(node)?;
        self.log.push(format!("{action:?} on {}", self.nodes[i].name));
        if let Some(events) = &mut self.recording {
            let toggles = self.nodes[i].on_click.as_ref().is_some_and(|c| c.toggle);
            let kinds: &[UserEventKind] = match action {
                Action::Click if toggles => &[UserEventKind::Clicked, UserEventKind::Toggled],
                Action::Click => &[UserEventKind::Clicked],
                // One change per character, like a person typing.
                Action::Fill(_) => &[UserEventKind::ValueChanged, UserEventKind::ValueChanged],
                Action::Press(_) => &[],
            };
            events.extend(kinds.iter().map(|&kind| UserEvent { node: node.clone(), kind }));
        }
        match action {
            Action::Click => {
                if let Some(on_click) = self.nodes[i].on_click.clone() {
                    if on_click.toggle {
                        let c = self.nodes[i].checked.unwrap_or(false);
                        self.nodes[i].checked = Some(!c);
                    }
                    if let Some(set) = on_click.set_name {
                        if let Some(t) = self.nodes.iter_mut().find(|n| n.test_id.as_deref() == Some(&set.test_id)) {
                            t.name = set.name;
                        }
                    }
                    return Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::Confirmed });
                }
                Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::Unverifiable })
            }
            Action::Fill(text) => match self.nodes[i].role {
                Role::Textbox | Role::Combobox => {
                    self.nodes[i].value = Some(text.clone());
                    Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::Confirmed })
                }
                other => Err(BackendError::Unsupported(format!("cannot fill a {}", other.as_str()))),
            },
            Action::Press(_) => Ok(ActionResult { route: ActionRoute::BackgroundInput, effect: Effect::Unverifiable }),
        }
    }
}
