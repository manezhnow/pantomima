//! An in-memory backend built from a JSON fixture.
//!
//! It lets the engine, the driver and every client be tested on any machine,
//! including CI runners with no desktop. See `fixtures/notepad.json`.

use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::Arc;
use std::time::{Duration, Instant};

use pantomima_core::{
    Action, Backend, BackendError, CaptureKind, Image, NodeId, Pointer, TreeNode, UserEvent, UserEventKind,
};
use pantomima_protocol::{ActionResult, ActionRoute, Effect, ElementInfo, Rect, Role, States};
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
    #[serde(default)]
    pub selected: bool,
    /// `Some` makes the element expandable.
    #[serde(default)]
    pub expanded: Option<bool>,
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
    /// Screen bounds; screenshots need them.
    #[serde(default)]
    pub bounds: Option<Rect>,
    /// Scrolled out of its list: not visible until `scroll_into_view`, and a pointer gesture
    /// on it is refused as off-screen.
    #[serde(default)]
    pub scrolled_out: bool,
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
    selected: bool,
    expanded: Option<bool>,
    focused: bool,
    appear_after: Option<Duration>,
    enable_after: Option<Duration>,
    on_click: Option<OnClick>,
    pid: Option<u32>,
    bounds: Option<Rect>,
    scrolled_out: bool,
    parent: Option<usize>,
    children: Vec<usize>,
}

/// How often the engine asked the mock for tree data, so tests can check that it reads
/// trees with [`Backend::subtree`] instead of node by node.
#[derive(Debug, Default)]
pub struct Reads {
    pub children: AtomicUsize,
    pub info: AtomicUsize,
    pub subtree: AtomicUsize,
}

impl Reads {
    /// `(children, info, subtree)` calls so far.
    pub fn counts(&self) -> (usize, usize, usize) {
        (self.children.load(Ordering::Relaxed), self.info.load(Ordering::Relaxed), self.subtree.load(Ordering::Relaxed))
    }
}

pub struct MockBackend {
    nodes: Vec<Node>,
    roots: Vec<usize>,
    started: Instant,
    /// Every action performed, for assertions in tests.
    pub log: Vec<String>,
    /// While recording, actions are reported back as if a person had done them.
    recording: Option<Vec<UserEvent>>,
    /// Shared with tests; clone it before handing the backend to a session.
    pub reads: Arc<Reads>,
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
            reads: Arc::default(),
        };
        for w in fixture.windows {
            let id = backend.add(w, None, None);
            backend.roots.push(id);
        }
        Ok(backend)
    }

    fn add(&mut self, n: FixtureNode, parent: Option<usize>, parent_pid: Option<u32>) -> usize {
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
            selected: n.selected,
            expanded: n.expanded,
            focused: n.focused,
            appear_after: n.appear_after_ms.map(Duration::from_millis),
            enable_after: n.enable_after_ms.map(Duration::from_millis),
            on_click: n.on_click,
            pid,
            bounds: n.bounds,
            scrolled_out: n.scrolled_out,
            parent,
            children: Vec::new(),
        });
        let children: Vec<usize> = n.children.into_iter().map(|c| self.add(c, Some(id), pid)).collect();
        self.nodes[id].children = children;
        id
    }

    fn idx(&self, node: &NodeId) -> Result<usize, BackendError> {
        node.0.parse::<usize>().ok().filter(|i| *i < self.nodes.len()).ok_or(BackendError::Gone)
    }

    /// Select one item and deselect its siblings; a combobox shows the selected option as its value.
    fn select(&mut self, item: usize) {
        if let Some(parent) = self.nodes[item].parent {
            for sibling in self.nodes[parent].children.clone() {
                self.nodes[sibling].selected = false;
            }
            // Options of a combobox may sit in a list inside it.
            let owner = [Some(parent), self.nodes[parent].parent]
                .into_iter()
                .flatten()
                .find(|p| self.nodes[*p].role == Role::Combobox);
            if let Some(combo) = owner {
                self.nodes[combo].value = Some(self.nodes[item].name.clone());
            }
        }
        self.nodes[item].selected = true;
    }

    fn element(&self, i: usize) -> ElementInfo {
        let n = &self.nodes[i];
        ElementInfo {
            role: n.role,
            name: n.name.clone(),
            value: n.value.clone(),
            test_id: n.test_id.clone(),
            native_role: Some(format!("mock:{}", n.role.as_str())),
            pid: n.pid,
            states: States {
                visible: n.visible && !n.scrolled_out && self.elapsed_past(n.appear_after),
                enabled: n.enabled && self.elapsed_past(n.enable_after),
                checked: n.checked,
                selected: n.selected,
                expanded: n.expanded,
                focused: n.focused,
            },
            bounds: n.bounds,
        }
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
        self.reads.children.fetch_add(1, Ordering::Relaxed);
        let i = self.idx(node)?;
        Ok(self.nodes[i].children.iter().map(|c| NodeId(c.to_string())).collect())
    }

    fn info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError> {
        self.reads.info.fetch_add(1, Ordering::Relaxed);
        let i = self.idx(node)?;
        Ok(self.element(i))
    }

    /// One read for the whole subtree, as a platform with batched reads does it.
    fn subtree(&mut self, node: &NodeId, max_depth: Option<usize>) -> Result<Vec<TreeNode>, BackendError> {
        self.reads.subtree.fetch_add(1, Ordering::Relaxed);
        let root = self.idx(node)?;
        let mut out = Vec::new();
        let mut stack = vec![(root, 0)];
        while let Some((i, depth)) = stack.pop() {
            out.push(TreeNode { node: NodeId(i.to_string()), info: self.element(i), depth });
            if max_depth.is_none_or(|d| depth < d) {
                stack.extend(self.nodes[i].children.iter().rev().map(|&c| (c, depth + 1)));
            }
        }
        Ok(out)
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
                Action::Select => &[UserEventKind::Selected],
                Action::Press(_) | Action::SelectOption(_) | Action::Expand | Action::Collapse | Action::Pointer(_) => {
                    &[]
                }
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
                Role::Slider => {
                    let n: f64 = text
                        .trim()
                        .parse()
                        .map_err(|_| BackendError::Unsupported(format!("a slider takes a number, not `{text}`")))?;
                    self.nodes[i].value = Some(n.to_string());
                    Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::Confirmed })
                }
                other => Err(BackendError::Unsupported(format!("cannot fill a {}", other.as_str()))),
            },
            Action::Press(_) => Ok(ActionResult { route: ActionRoute::BackgroundInput, effect: Effect::Unverifiable }),
            Action::Pointer(_) if self.nodes[i].scrolled_out => {
                Err(BackendError::OffScreen("the element's centre is off-screen".into()))
            }
            // No screen to point at: gestures are only logged.
            Action::Pointer(pointer) => {
                if let Pointer::DragTo(to) = pointer {
                    let to = self.idx(to)?;
                    let entry = format!("drag {} onto {}", self.nodes[i].name, self.nodes[to].name);
                    self.log.push(entry);
                }
                Ok(ActionResult { route: ActionRoute::ForegroundInput, effect: Effect::Unverifiable })
            }
            Action::Select => {
                self.select(i);
                Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::Confirmed })
            }
            Action::SelectOption(option) => {
                // Options are children, or grandchildren (a combobox's popup list).
                let mut candidates = self.nodes[i].children.clone();
                for c in self.nodes[i].children.clone() {
                    candidates.extend(self.nodes[c].children.iter().copied());
                }
                let found = candidates.iter().copied().find(|c| &self.nodes[*c].name == option);
                let Some(item) = found else {
                    let names: Vec<&str> = candidates.iter().map(|c| self.nodes[*c].name.as_str()).collect();
                    return Err(BackendError::NoSuchOption {
                        option: option.to_string(),
                        options: names.iter().map(|n| n.to_string()).collect(),
                    });
                };
                self.select(item);
                Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::Confirmed })
            }
            Action::Expand | Action::Collapse => {
                if self.nodes[i].expanded.is_none() {
                    return Err(BackendError::Unsupported(format!(
                        "a {} cannot expand or collapse",
                        self.nodes[i].role.as_str()
                    )));
                }
                self.nodes[i].expanded = Some(matches!(action, Action::Expand));
                Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::Confirmed })
            }
        }
    }

    fn scroll_into_view(&mut self, node: &NodeId) -> Result<(), BackendError> {
        let i = self.idx(node)?;
        self.log.push(format!("scroll {} into view", self.nodes[i].name));
        self.nodes[i].scrolled_out = false;
        Ok(())
    }

    /// A flat picture: the element's colour (from its index) inside a one-pixel dark border.
    fn capture(&mut self, node: &NodeId, kind: CaptureKind) -> Result<Image, BackendError> {
        let i = self.idx(node)?;
        self.log.push(format!("capture {kind:?} of {}", self.nodes[i].name));
        let bounds = self.nodes[i].bounds.ok_or_else(|| BackendError::Other("the fixture gives no bounds".into()))?;
        let (width, height) = (bounds.width.round() as u32, bounds.height.round() as u32);
        let fill = [(40 * i % 256) as u8, 160, 200, 255];
        let border = [20, 20, 20, 255];
        let mut rgba = Vec::with_capacity(width as usize * height as usize * 4);
        for y in 0..height {
            for x in 0..width {
                let edge = x == 0 || y == 0 || x + 1 == width || y + 1 == height;
                rgba.extend_from_slice(if edge { &border } else { &fill });
            }
        }
        Ok(Image { width, height, rgba, scale: 1.0, bounds })
    }
}
