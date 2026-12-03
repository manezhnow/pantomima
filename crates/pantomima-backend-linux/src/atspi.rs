use std::time::{Duration, Instant};

use pantomima_core::{
    Action, Backend, BackendError, CaptureKind, Chord, Image, Key, MouseButton, NamedKey, NodeId, Pointer, TreeNode,
    UserEvent,
};
use pantomima_protocol::{ActionResult, ActionRoute, Effect, ElementInfo, Rect, Role, States};
use zbus::blocking::Connection;
use zbus::zvariant::{OwnedObjectPath, OwnedValue};

use crate::roles::map_role;

const REGISTRY: &str = "org.a11y.atspi.Registry";
const ROOT_PATH: &str = "/org/a11y/atspi/accessible/root";
const ACCESSIBLE: &str = "org.a11y.atspi.Accessible";
const ACTION: &str = "org.a11y.atspi.Action";
const TEXT: &str = "org.a11y.atspi.Text";
const EDITABLE_TEXT: &str = "org.a11y.atspi.EditableText";
const COMPONENT: &str = "org.a11y.atspi.Component";
const SELECTION: &str = "org.a11y.atspi.Selection";
const VALUE: &str = "org.a11y.atspi.Value";
const PROPERTIES: &str = "org.freedesktop.DBus.Properties";
const DEVICE_EVENT_CONTROLLER: &str = "org.a11y.atspi.DeviceEventController";
const DEVICE_EVENT_CONTROLLER_PATH: &str = "/org/a11y/atspi/registry/deviceeventcontroller";
const NULL_PATH: &str = "/org/a11y/atspi/null";
/// AT-SPI coordinate types.
const SCREEN_COORDS: u32 = 0;
const WINDOW_COORDS: u32 = 1;
/// Deeper than any real widget tree; stops a cycle in a broken tree.
const MAX_DEPTH: usize = 64;

/// Pause between the pointer moves of a drag.
const DRAG_STEP_DELAY: Duration = Duration::from_millis(15);

/// How long to wait for an element to take focus before pressing keys.
const FOCUS_TIMEOUT: Duration = Duration::from_secs(2);

/// Apps that hang must not hang the driver.
const CALL_TIMEOUT: Duration = Duration::from_secs(2);

// AT-SPI state bits (AtspiStateType).
const STATE_ACTIVE: u32 = 1;
const STATE_CHECKED: u32 = 4;
const STATE_ENABLED: u32 = 8;
const STATE_EXPANDABLE: u32 = 9;
const STATE_EXPANDED: u32 = 10;
const STATE_FOCUSED: u32 = 12;
const STATE_SELECTED: u32 = 23;
const STATE_SENSITIVE: u32 = 24;
const STATE_SHOWING: u32 = 25;
const STATE_VISIBLE: u32 = 30;

/// Roles that report a checked state in AT-SPI.
const CHECKABLE: &[&str] =
    &["check box", "switch", "radio button", "toggle button", "check menu item", "radio menu item"];

/// Action names, in order of preference, that mean "click".
const CLICK_ACTIONS: &[&str] = &["click", "press", "activate", "toggle", "jump", "open"];

/// Action names, in order of preference, that open or close an expandable element.
const EXPAND_ACTIONS: &[&str] = &["expand or contract", "expand or collapse", "toggle", "activate"];

/// Menu entries that run a command. GTK 3 runs their command inside DoAction, so one that
/// opens a modal dialog (File > Save As...) never answers, and the app stops answering every
/// AT-SPI call until the dialog closes. A showing one is clicked with the pointer instead.
const MENU_ITEMS: &[&str] = &["menu item", "check menu item", "radio menu item"];

/// Roles that GTK 4 leaves without a name, showing a label inside instead.
const NAMED_BY_CONTENT: &[Role] = &[Role::Listitem, Role::Treeitem, Role::Menuitem, Role::Tab, Role::Row, Role::Cell];

/// Roles whose popup (a combobox's menu, a menu's items) is their first child:
/// they are expanded while that child is showing.
const POPUP_OWNERS: &[&str] = &["combo box", "menu"];

/// A GTK button's AT-SPI click shows the button pressed and emits `clicked` 250 ms later
/// (`ACTIVATE_TIMEOUT` in GTK 3 and 4), so a key sent right after a click lands before the
/// click does. GTK's file chooser also checks a typed name from its main loop, and Enter
/// right after a fill did not save. Keys wait this long after a click or a fill.
const INPUT_AFTER_ACTION: Duration = Duration::from_millis(300);

/// How long to wait for a selection, value or popup to change after an action.
const SETTLE_TIMEOUT: Duration = Duration::from_millis(1000);

/// Prefetched info younger than this is reused, unless an action ran since.
/// Every selector query re-walks the tree, so this only matters for refs.
const CACHE_TTL: Duration = Duration::from_millis(250);

/// Elements whose calls a subtree read sends together before waiting for the replies (each
/// costs up to five calls), so a big level doesn't flood the accessibility bus.
const BATCH: usize = 128;

struct Prefetched {
    info: ElementInfo,
    fetched: Instant,
}

pub struct AtspiBackend {
    conn: Connection,
    prefetched: std::collections::HashMap<NodeId, Prefetched>,
    last_action: Instant,
    /// When the last AT-SPI action ran (see `INPUT_AFTER_ACTION`).
    last_do_action: Instant,
    /// Interfaces of each node; they are fixed for the life of an object.
    interfaces: std::collections::HashMap<NodeId, Vec<String>>,
    /// Process id of each app's bus name; it never changes while the name exists.
    pids: std::collections::HashMap<String, Option<u32>>,
    address: String,
    recorder: Option<crate::record::Recorder>,
    /// The X server, connected on the first screenshot or GTK 4 window.
    screen: Option<crate::x11::Screen>,
    /// Apps (by bus name) whose screen extents are useless: GTK 4 answers (0, 0) for every
    /// element, so their window extents are read and moved by the window's place on screen.
    window_relative: std::collections::HashMap<String, bool>,
    /// The top-level window of each node a walk reached, for GTK 4 apps.
    top_levels: std::collections::HashMap<NodeId, NodeId>,
    /// Where each GTK 4 window's content starts on screen, read from X11.
    origins: std::collections::HashMap<NodeId, (Instant, Option<(f64, f64)>)>,
}

/// A node is the D-Bus name of the app that owns it plus its object path.
pub(crate) fn node_id(bus: &str, path: &str) -> NodeId {
    NodeId(format!("{bus}|{path}"))
}

fn split(node: &NodeId) -> Result<(&str, &str), BackendError> {
    node.0.split_once('|').ok_or(BackendError::Gone)
}

fn err(e: zbus::Error) -> BackendError {
    match &e {
        zbus::Error::MethodError(name, _, _)
            if name.as_str() == "org.freedesktop.DBus.Error.UnknownObject"
                || name.as_str() == "org.freedesktop.DBus.Error.ServiceUnknown"
                || name.as_str() == "org.freedesktop.DBus.Error.UnknownMethod" =>
        {
            BackendError::Gone
        }
        _ => BackendError::Other(format!("AT-SPI: {e}")),
    }
}

fn has_state(state: &[u32], bit: u32) -> bool {
    state.get((bit / 32) as usize).is_some_and(|w| w & (1 << (bit % 32)) != 0)
}

/// `20` rather than `20.0` for whole numbers.
fn format_number(n: f64) -> String {
    if n.fract() == 0.0 && n.abs() < 1e15 {
        format!("{}", n as i64)
    } else {
        n.to_string()
    }
}

impl AtspiBackend {
    pub fn connect() -> Result<Self, BackendError> {
        let address = Self::a11y_bus_address()?;
        let conn = zbus::blocking::connection::Builder::address(address.as_str())
            .and_then(|b| b.method_timeout(CALL_TIMEOUT).build())
            .map_err(|e| BackendError::Other(format!("cannot connect to the accessibility bus at {address}: {e}")))?;
        Ok(AtspiBackend {
            conn,
            prefetched: Default::default(),
            last_action: Instant::now(),
            last_do_action: Instant::now(),
            interfaces: Default::default(),
            pids: Default::default(),
            address,
            recorder: None,
            screen: None,
            window_relative: Default::default(),
            top_levels: Default::default(),
            origins: Default::default(),
        })
    }

    /// `AT_SPI_BUS_ADDRESS` if set, otherwise ask `org.a11y.Bus` on the session bus.
    fn a11y_bus_address() -> Result<String, BackendError> {
        if let Ok(a) = std::env::var("AT_SPI_BUS_ADDRESS") {
            if !a.is_empty() {
                return Ok(a);
            }
        }
        let session = Connection::session().map_err(|e| {
            BackendError::Unsupported(format!("no D-Bus session bus ({e}); run inside a desktop session"))
        })?;
        let reply = session
            .call_method(Some("org.a11y.Bus"), "/org/a11y/bus", Some("org.a11y.Bus"), "GetAddress", &())
            .map_err(|e| {
                BackendError::Unsupported(format!(
                    "the AT-SPI bus is not running ({e}); install at-spi2-core or enable accessibility"
                ))
            })?;
        reply.body().deserialize::<String>().map_err(|e| BackendError::Other(e.to_string()))
    }

    fn call<B, R>(&self, node: &NodeId, iface: &str, method: &str, body: &B) -> Result<R, BackendError>
    where
        B: serde::Serialize + zbus::zvariant::DynamicType,
        R: for<'de> serde::Deserialize<'de> + zbus::zvariant::Type,
    {
        let (bus, path) = split(node)?;
        let reply = self.conn.call_method(Some(bus), path, Some(iface), method, body).map_err(err)?;
        reply.body().deserialize::<R>().map_err(|e| BackendError::Other(format!("AT-SPI {method}: {e}")))
    }

    /// The async twin of `call`, for sending several calls before waiting for any reply.
    async fn call_async<B, R>(&self, node: &NodeId, iface: &str, method: &str, body: &B) -> Result<R, BackendError>
    where
        B: serde::Serialize + zbus::zvariant::DynamicType,
        R: for<'de> serde::Deserialize<'de> + zbus::zvariant::Type,
    {
        let (bus, path) = split(node)?;
        let reply = self.conn.inner().call_method(Some(bus), path, Some(iface), method, body).await.map_err(err)?;
        reply.body().deserialize::<R>().map_err(|e| BackendError::Other(format!("AT-SPI {method}: {e}")))
    }

    fn pid(&mut self, node: &NodeId) -> Option<u32> {
        let (bus, _) = split(node).ok()?;
        if let Some(pid) = self.pids.get(bus) {
            return *pid;
        }
        let pid = self
            .conn
            .call_method(
                Some("org.freedesktop.DBus"),
                "/org/freedesktop/DBus",
                Some("org.freedesktop.DBus"),
                "GetConnectionUnixProcessID",
                &(bus,),
            )
            .ok()
            .and_then(|r| r.body().deserialize::<u32>().ok());
        self.pids.insert(bus.to_string(), pid);
        pid
    }

    /// Everything `info` needs, in one round trip: every call goes out before we
    /// wait for the first reply. GetExtents is sent on spec; elements without
    /// Component just answer with an error. Text is a second trip, for textboxes only.
    async fn fetch(
        &self,
        node: &NodeId,
        known: Option<Vec<String>>,
    ) -> Result<(ElementInfo, Vec<String>), BackendError> {
        let coords = match split(node) {
            Ok((bus, _)) if self.window_relative.get(bus) == Some(&true) => WINDOW_COORDS,
            _ => SCREEN_COORDS,
        };
        use futures_util::future::join5;
        type Props = std::collections::HashMap<String, OwnedValue>;
        let (role_name, props, state, interfaces, extents) = join5(
            self.call_async::<_, String>(node, ACCESSIBLE, "GetRoleName", &()),
            self.call_async::<_, Props>(node, "org.freedesktop.DBus.Properties", "GetAll", &(ACCESSIBLE,)),
            self.call_async::<_, Vec<u32>>(node, ACCESSIBLE, "GetState", &()),
            async {
                match known {
                    Some(i) => Ok(i),
                    None => self.call_async::<_, Vec<String>>(node, ACCESSIBLE, "GetInterfaces", &()).await,
                }
            },
            self.call_async::<_, (i32, i32, i32, i32)>(node, COMPONENT, "GetExtents", &(coords,)),
        )
        .await;
        let role_name = role_name?;
        let state = state?;
        let interfaces = interfaces.unwrap_or_default();
        let props = props.unwrap_or_default();
        let prop = |key: &str| props.get(key).and_then(|v| v.try_clone().ok()).and_then(|v| String::try_from(v).ok());

        let has = |bit: u32| state.get((bit / 32) as usize).is_some_and(|w| w & (1 << (bit % 32)) != 0);
        let has_iface = |name: &str| interfaces.iter().any(|i| i == name);
        // GTK reports a menu bar entry or menu item that opens a submenu as "menu";
        // the popup menus themselves have no actions.
        let role = match map_role(&role_name) {
            Role::Menu if has_iface(ACTION) => Role::Menuitem,
            r => r,
        };
        let popup_owner = POPUP_OWNERS.contains(&role_name.as_str());
        let value = if has_iface(TEXT) && role == Role::Textbox {
            self.all_text(node).await
        } else if has_iface(VALUE) && matches!(role, Role::Slider | Role::Progressbar | Role::Scrollbar) {
            self.current_value(node).await.map(format_number)
        } else if has_iface(SELECTION) && role == Role::Combobox {
            self.selected_name(node).await
        } else if role == Role::Combobox {
            self.dropdown_value(node).await
        } else {
            None
        };
        let popup_showing = if popup_owner { self.first_child_showing(node).await } else { None };
        let bounds = extents.ok().filter(|_| interfaces.iter().any(|i| i == COMPONENT)).map(|(x, y, w, h)| Rect {
            x: x as f64,
            y: y as f64,
            width: w as f64,
            height: h as f64,
        });
        let mut name = prop("Name").unwrap_or_default();
        if name.is_empty() && !matches!(role, Role::Group | Role::Pane | Role::Text | Role::Unknown) {
            name = self.labelled_by_name(node).await;
        }
        if name.is_empty() && NAMED_BY_CONTENT.contains(&role) {
            name = self.content_name(node, 3).await;
        }
        let info = ElementInfo {
            role,
            name,
            value,
            test_id: prop("AccessibleId").filter(|s| !s.is_empty()),
            native_role: Some(role_name.clone()),
            pid: None, // filled in by `store`, from a per-app cache
            states: States {
                visible: has(STATE_VISIBLE) && has(STATE_SHOWING),
                enabled: has(STATE_ENABLED) || has(STATE_SENSITIVE),
                focused: has(STATE_FOCUSED),
                checked: CHECKABLE.contains(&role_name.as_str()).then(|| has(STATE_CHECKED)),
                expanded: if has(STATE_EXPANDABLE) { Some(has(STATE_EXPANDED)) } else { popup_showing },
                selected: has(STATE_SELECTED),
            },
            bounds,
        };
        Ok((info, interfaces))
    }

    /// The Value interface's current value.
    async fn current_value(&self, node: &NodeId) -> Option<f64> {
        let v: OwnedValue = self.call_async(node, PROPERTIES, "Get", &(VALUE, "CurrentValue")).await.ok()?;
        f64::try_from(v).ok()
    }

    /// What a GTK 4 drop-down shows: the label on its toggle button.
    async fn dropdown_value(&self, node: &NodeId) -> Option<String> {
        let kids: Vec<(String, OwnedObjectPath)> = self.call_async(node, ACCESSIBLE, "GetChildren", &()).await.ok()?;
        for (bus, path) in kids {
            let kid = node_id(&bus, path.as_str());
            if self.call_async::<_, String>(&kid, ACCESSIBLE, "GetRoleName", &()).await.as_deref()
                == Ok("toggle button")
            {
                return Some(self.content_name(&kid, 8).await).filter(|v| !v.is_empty());
            }
        }
        None
    }

    /// The name of what labels an element (the LABELLED_BY relation), for elements without
    /// a name of their own, such as GTK 4 popover menu items.
    async fn labelled_by_name(&self, node: &NodeId) -> String {
        const LABELLED_BY: u32 = 2;
        type Relations = Vec<(u32, Vec<(String, OwnedObjectPath)>)>;
        let Ok(relations) = self.call_async::<_, Relations>(node, ACCESSIBLE, "GetRelationSet", &()).await else {
            return String::new();
        };
        let mut names = Vec::new();
        for (bus, path) in relations.into_iter().filter(|(kind, _)| *kind == LABELLED_BY).flat_map(|(_, t)| t) {
            let label = node_id(&bus, path.as_str());
            let name = self
                .call_async::<_, OwnedValue>(&label, PROPERTIES, "Get", &(ACCESSIBLE, "Name"))
                .await
                .ok()
                .and_then(|v| String::try_from(v).ok())
                .filter(|n| !n.is_empty());
            let name = match name {
                Some(n) => Some(n),
                None => self.all_text(&label).await,
            };
            names.extend(name.filter(|n| !n.is_empty()));
        }
        names.join(" ")
    }

    /// The labels inside an element, for GTK 4 list rows and the like, which have no name
    /// of their own: what a person reads on them.
    async fn content_name(&self, node: &NodeId, depth: usize) -> String {
        const MAX_LABELS: usize = 4;
        let mut labels = Vec::new();
        let mut level = vec![node.clone()];
        for _ in 0..depth {
            let mut next = Vec::new();
            for n in &level {
                let Ok(kids) =
                    self.call_async::<_, Vec<(String, OwnedObjectPath)>>(n, ACCESSIBLE, "GetChildren", &()).await
                else {
                    continue;
                };
                for (bus, path) in kids {
                    if path.as_str() == NULL_PATH {
                        continue;
                    }
                    let kid = node_id(&bus, path.as_str());
                    if self.call_async::<_, String>(&kid, ACCESSIBLE, "GetRoleName", &()).await.as_deref()
                        == Ok("label")
                    {
                        let name: Option<String> = self
                            .call_async::<_, OwnedValue>(&kid, PROPERTIES, "Get", &(ACCESSIBLE, "Name"))
                            .await
                            .ok()
                            .and_then(|v| String::try_from(v).ok());
                        labels.extend(name.filter(|n| !n.is_empty()));
                        if labels.len() >= MAX_LABELS {
                            return labels.join(" ");
                        }
                    } else {
                        next.push(kid);
                    }
                }
            }
            level = next;
        }
        labels.join(" ")
    }

    /// All of an element's text. GTK 4 answers `GetText(0, -1)` with nothing, so the end
    /// is the character count there.
    async fn all_text(&self, node: &NodeId) -> Option<String> {
        let text = self.call_async::<_, String>(node, TEXT, "GetText", &(0i32, -1i32)).await.ok()?;
        if !text.is_empty() {
            return Some(text);
        }
        let count: OwnedValue = self.call_async(node, PROPERTIES, "Get", &(TEXT, "CharacterCount")).await.ok()?;
        match i32::try_from(count) {
            Ok(n) if n > 0 => self.call_async::<_, String>(node, TEXT, "GetText", &(0i32, n)).await.ok(),
            _ => Some(text),
        }
    }

    /// The name of the first selected child, such as a combobox's chosen option.
    async fn selected_name(&self, node: &NodeId) -> Option<String> {
        let (bus, path): (String, OwnedObjectPath) =
            self.call_async(node, SELECTION, "GetSelectedChild", &(0i32,)).await.ok()?;
        if path.as_str() == "/org/a11y/atspi/null" {
            return None;
        }
        let name: OwnedValue =
            self.call_async(&node_id(&bus, path.as_str()), PROPERTIES, "Get", &(ACCESSIBLE, "Name")).await.ok()?;
        String::try_from(name).ok()
    }

    /// Whether the first child is on screen: a combobox's menu or a menu's items.
    async fn first_child_showing(&self, node: &NodeId) -> Option<bool> {
        let (bus, path): (String, OwnedObjectPath) =
            self.call_async(node, ACCESSIBLE, "GetChildAtIndex", &(0i32,)).await.ok()?;
        if path.as_str() == "/org/a11y/atspi/null" {
            return None;
        }
        let state: Vec<u32> = self.call_async(&node_id(&bus, path.as_str()), ACCESSIBLE, "GetState", &()).await.ok()?;
        Some(has_state(&state, STATE_SHOWING))
    }

    fn state(&self, node: &NodeId) -> Result<Vec<u32>, BackendError> {
        self.call(node, ACCESSIBLE, "GetState", &())
    }

    fn role_name(&self, node: &NodeId) -> Result<String, BackendError> {
        self.call(node, ACCESSIBLE, "GetRoleName", &())
    }

    fn name_of(&self, node: &NodeId) -> String {
        self.call::<_, OwnedValue>(node, PROPERTIES, "Get", &(ACCESSIBLE, "Name"))
            .ok()
            .and_then(|v| String::try_from(v).ok())
            .unwrap_or_default()
    }

    fn parent_node(&self, node: &NodeId) -> Result<NodeId, BackendError> {
        let v: OwnedValue = self.call(node, PROPERTIES, "Get", &(ACCESSIBLE, "Parent"))?;
        let (bus, path): (String, OwnedObjectPath) =
            v.try_into().map_err(|e| BackendError::Other(format!("AT-SPI Parent: {e}")))?;
        if path.as_str() == "/org/a11y/atspi/null" {
            return Err(BackendError::Gone);
        }
        Ok(node_id(&bus, path.as_str()))
    }

    /// Index of the action whose name is the first of `wanted` the element offers.
    fn action_named(&self, node: &NodeId, wanted: &[&str]) -> Result<Option<i32>, BackendError> {
        let actions: Vec<(String, String, String)> = match self.call(node, ACTION, "GetActions", &()) {
            Ok(a) => a,
            Err(BackendError::Gone) => return Ok(None),
            Err(e) => return Err(e),
        };
        Ok(wanted
            .iter()
            .find_map(|w| actions.iter().position(|(name, _, _)| name.eq_ignore_ascii_case(w)))
            .map(|i| i as i32))
    }

    /// Poll `check` until it holds or SETTLE_TIMEOUT passes: apps apply changes asynchronously.
    fn settles(&self, mut check: impl FnMut(&Self) -> bool) -> bool {
        let deadline = Instant::now() + SETTLE_TIMEOUT;
        loop {
            if check(self) {
                return true;
            }
            if Instant::now() >= deadline {
                return false;
            }
            std::thread::sleep(Duration::from_millis(20));
        }
    }

    fn is_selected(&self, node: &NodeId) -> bool {
        self.state(node).is_ok_and(|s| has_state(&s, STATE_SELECTED))
    }

    /// Select `index` through the Selection interface of `container`.
    fn select_child(&self, container: &NodeId, index: i32) -> Result<(), BackendError> {
        let ok: bool = self.call(container, SELECTION, "SelectChild", &(index,))?;
        if ok {
            Ok(())
        } else {
            Err(BackendError::Other("the app refused to select this item".into()))
        }
    }

    fn select(&mut self, node: &NodeId) -> Result<ActionResult, BackendError> {
        if self.is_selected(node) {
            return Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::Confirmed });
        }
        let parent = self.parent_node(node)?;
        if !self.interfaces(&parent).iter().any(|i| i == SELECTION) {
            return Err(BackendError::Unsupported(
                "this element's parent has no AT-SPI Selection interface; try click instead".into(),
            ));
        }
        let index: i32 = self.call(node, ACCESSIBLE, "GetIndexInParent", &())?;
        let was_selected: bool = self.call(&parent, SELECTION, "IsChildSelected", &(index,)).unwrap_or(true);
        self.select_child(&parent, index)?;
        if self.settles(|b| b.is_selected(node)) {
            return Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::Confirmed });
        }
        // A GTK 4 list view selects by the place in its whole model, not among the rows it
        // has created, so a row scrolled into view selects another one. Undo that and click
        // the row with the pointer, as a user would.
        if !was_selected {
            let _: Result<bool, _> = self.call(&parent, SELECTION, "DeselectChild", &(index,));
        }
        let info = self.fresh_info(node)?;
        if !info.states.visible {
            return Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::SuspectedNoop });
        }
        let route = self.pointer_click(node)?.route;
        let effect = if self.settles(|b| b.is_selected(node)) { Effect::Confirmed } else { Effect::SuspectedNoop };
        Ok(ActionResult { route, effect })
    }

    /// Select the child (or grandchild, for a combobox's menu) named `option`.
    fn select_option(&mut self, node: &NodeId, option: &str) -> Result<ActionResult, BackendError> {
        if self.role_name(node)? == "combo box" && !self.interfaces(node).iter().any(|i| i == SELECTION) {
            if let Some(toggle) = self.find_child(node, "toggle button") {
                return self.select_in_dropdown(node, &toggle, option);
            }
        }
        let kids = self.children_of(node)?;
        let mut seen = Vec::new();
        let mut target = None;
        for (i, k) in kids.iter().enumerate() {
            let name = self.name_of(k);
            if name == option {
                target = Some((node.clone(), k.clone(), i as i32));
                break;
            }
            seen.push(name);
        }
        if target.is_none() {
            'outer: for k in &kids {
                for (j, g) in self.children_of(k)?.iter().enumerate() {
                    let name = self.name_of(g);
                    if name == option {
                        // A GTK combobox selects by the index in its menu; other containers select their own children.
                        let combo = self.role_name(node).is_ok_and(|r| r == "combo box");
                        target = Some((if combo { node.clone() } else { k.clone() }, g.clone(), j as i32));
                        break 'outer;
                    }
                    seen.push(name);
                }
            }
        }
        let Some((container, item, index)) = target else {
            seen.retain(|n| !n.is_empty());
            return Err(BackendError::NoSuchOption {
                option: option.to_string(),
                options: seen.iter().map(|n| n.to_string()).collect(),
            });
        };
        if !self.interfaces(&container).iter().any(|i| i == SELECTION) {
            return Err(BackendError::Unsupported("this element has no AT-SPI Selection interface".into()));
        }
        self.select_child(&container, index)?;
        // A list item reports itself selected; a combobox reports its selected option.
        let confirmed = self
            .settles(|b| b.is_selected(&item) || async_io::block_on(b.selected_name(node)).as_deref() == Some(option));
        Ok(ActionResult {
            route: ActionRoute::Semantic,
            effect: if confirmed { Effect::Confirmed } else { Effect::SuspectedNoop },
        })
    }

    /// The first child of `node` with AT-SPI role `role`.
    fn find_child(&self, node: &NodeId, role: &str) -> Option<NodeId> {
        self.children_of(node).ok()?.into_iter().find(|k| self.role_name(k).is_ok_and(|r| r == role))
    }

    /// The rows of a GTK 4 drop-down's popup list: combo box > list box > ... > list.
    fn dropdown_items(&self, combo: &NodeId) -> Option<Vec<NodeId>> {
        let mut level = vec![self.find_child(combo, "list box")?];
        for _ in 0..8 {
            let mut next = Vec::new();
            for n in &level {
                let kids = self.children_of(n).ok()?;
                if self.role_name(n).is_ok_and(|r| r == "list") {
                    return Some(kids);
                }
                next.extend(kids);
            }
            level = next;
        }
        None
    }

    /// Choose an option of a GTK 4 drop-down (GtkDropDown), which has no Selection
    /// interface: open its popup with its toggle button, then move to the option with the
    /// arrow keys and press Enter, as a person would. Selecting a row of the popup's list
    /// through its Selection interface does not change the drop-down.
    fn select_in_dropdown(
        &mut self,
        combo: &NodeId,
        toggle: &NodeId,
        option: &str,
    ) -> Result<ActionResult, BackendError> {
        const DOWN: u32 = 0xff54;
        const UP: u32 = 0xff52;
        const RETURN: u32 = 0xff0d;
        let shown = |b: &Self| {
            b.dropdown_items(combo).is_some_and(|items| {
                items.first().is_some_and(|i| b.state(i).is_ok_and(|s| has_state(&s, STATE_SHOWING)))
            })
        };
        if !shown(self) {
            // The keys go to the popup through the active window. Once the popup is open
            // the window no longer reports itself active, and activating it would close it.
            let window = self.top_level(combo);
            self.activate(&window)?;
            let index = self.action_named(toggle, &["click", "press", "activate"])?.unwrap_or(0);
            let _: bool = self.call(toggle, ACTION, "DoAction", &(index,))?;
            self.last_do_action = Instant::now();
            if !self.settles(shown) {
                return Err(BackendError::NotActionable("the drop-down's list did not open".into()));
            }
        }
        let items = self.dropdown_items(combo).unwrap_or_default();
        let names: Vec<String> = items.iter().map(|i| async_io::block_on(self.content_name(i, 3))).collect();
        let Some(target) = names.iter().position(|n| n == option) else {
            return Err(BackendError::NoSuchOption {
                option: option.to_string(),
                options: names.into_iter().filter(|n| !n.is_empty()).collect(),
            });
        };
        std::thread::sleep(INPUT_AFTER_ACTION.saturating_sub(self.last_do_action.elapsed()));
        // Where the keyboard is in the list is not always where a row reports focus (on a
        // popup opened again, the first Down only moves into the list), so watch the
        // focused row move after every key.
        let focused_row = |b: &Self| items.iter().position(|i| b.focused(i).unwrap_or(false));
        for _ in 0..items.len() * 2 + 2 {
            let at = focused_row(self);
            if at == Some(target) {
                break;
            }
            let key = if at.is_some_and(|a| a > target) { UP } else { DOWN };
            self.generate_key(key, 0)?;
            let deadline = Instant::now() + Duration::from_millis(300);
            while focused_row(self) == at && Instant::now() < deadline {
                std::thread::sleep(Duration::from_millis(20));
            }
        }
        self.generate_key(RETURN, 0)?;
        self.last_action = Instant::now();
        let confirmed = self.settles(|b| async_io::block_on(b.content_name(toggle, 8)) == option);
        Ok(ActionResult {
            route: ActionRoute::ForegroundInput,
            effect: if confirmed { Effect::Confirmed } else { Effect::SuspectedNoop },
        })
    }

    fn expanded(&self, node: &NodeId) -> Result<Option<bool>, BackendError> {
        let state = self.state(node)?;
        if has_state(&state, STATE_EXPANDABLE) {
            return Ok(Some(has_state(&state, STATE_EXPANDED)));
        }
        if POPUP_OWNERS.contains(&self.role_name(node)?.as_str()) {
            return Ok(async_io::block_on(self.first_child_showing(node)));
        }
        Ok(None)
    }

    fn expand(&mut self, node: &NodeId, open: bool) -> Result<ActionResult, BackendError> {
        let Some(now) = self.expanded(node)? else {
            return Err(BackendError::Unsupported("this element cannot expand or collapse".into()));
        };
        if now == open {
            return Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::Confirmed });
        }
        let popup = POPUP_OWNERS.contains(&self.role_name(node)?.as_str());
        let mut route = ActionRoute::Semantic;
        match self.action_named(node, EXPAND_ACTIONS)? {
            Some(i) if !popup => {
                let _: bool = self.call(node, ACTION, "DoAction", &(i,))?;
            }
            // A combobox's "press" toggles its menu; a menu's "click" only opens it.
            _ if popup && (open || self.role_name(node)? == "combo box") => {
                let i = self.click_action(node)?.ok_or_else(|| {
                    BackendError::Unsupported("this element exposes no AT-SPI action to open it".into())
                })?;
                let _: bool = self.call(node, ACTION, "DoAction", &(i,))?;
            }
            _ if popup => {
                // An open menu holds the keyboard grab: Escape closes it.
                let escape = Chord { modifiers: Default::default(), key: Key::Named(NamedKey::Escape) };
                let (mods, keysym) = crate::keys::x11_key(&escape);
                self.generate_key(keysym, mods)?;
                route = ActionRoute::ForegroundInput;
            }
            _ => return Err(BackendError::Unsupported("this element exposes no AT-SPI action to expand it".into())),
        }
        let effect = if self.settles(|b| b.expanded(node).ok().flatten() == Some(open)) {
            Effect::Confirmed
        } else {
            Effect::SuspectedNoop
        };
        Ok(ActionResult { route, effect })
    }

    /// Set a slider's (or any Value element's) current value.
    fn set_value(&mut self, node: &NodeId, text: &str) -> Result<ActionResult, BackendError> {
        let wanted: f64 = text
            .trim()
            .parse()
            .map_err(|_| BackendError::Unsupported(format!("a slider takes a number, not `{text}`")))?;
        let value = zbus::zvariant::Value::from(wanted);
        let _: () = self.call(node, PROPERTIES, "Set", &(VALUE, "CurrentValue", value))?;
        // Apps clamp and round to their step, so read back what they settled on.
        let confirmed =
            self.settles(|b| async_io::block_on(b.current_value(node)).is_some_and(|v| (v - wanted).abs() < 1e-6));
        let effect = if confirmed { Effect::Confirmed } else { Effect::SuspectedNoop };
        Ok(ActionResult { route: ActionRoute::Semantic, effect })
    }

    fn store(
        &mut self,
        node: &NodeId,
        fetched: Result<(ElementInfo, Vec<String>), BackendError>,
    ) -> Result<ElementInfo, BackendError> {
        let (mut info, interfaces) = match fetched {
            Ok(f) => f,
            Err(e) => {
                self.prefetched.remove(node);
                return Err(e);
            }
        };
        info.pid = self.pid(node);
        if let Some(b) = info.bounds.as_mut() {
            if let Some((dx, dy)) = self.window_offset(node, info.pid) {
                b.x += dx;
                b.y += dy;
            }
        }
        self.interfaces.entry(node.clone()).or_insert(interfaces);
        self.prefetched.insert(node.clone(), Prefetched { info: info.clone(), fetched: Instant::now() });
        Ok(info)
    }

    /// Synthesize a key through the registry daemon's DeviceEventController,
    /// which injects it with XTest on X11. Modifiers are locked around the key.
    fn generate_key(&self, keysym: u32, mods: u32) -> Result<(), BackendError> {
        const KEY_SYM: u32 = 3;
        const LOCK_MODIFIERS: u32 = 5;
        const UNLOCK_MODIFIERS: u32 = 6;
        let dec = node_id(REGISTRY, DEVICE_EVENT_CONTROLLER_PATH);
        let send = |code: u32, kind: u32| -> Result<(), BackendError> {
            self.call::<_, ()>(&dec, DEVICE_EVENT_CONTROLLER, "GenerateKeyboardEvent", &(code as i32, "", kind))
                .map_err(|e| match e {
                    BackendError::Gone => BackendError::Unsupported(
                        "the AT-SPI registry cannot synthesize keys here (it needs X11 with XTest)".into(),
                    ),
                    other => other,
                })
        };
        if mods != 0 {
            send(mods, LOCK_MODIFIERS)?;
        }
        let result = send(keysym, KEY_SYM);
        if mods != 0 {
            send(mods, UNLOCK_MODIFIERS)?;
        }
        result
    }

    /// Whether the app owning `node` reports extents relative to its window (GTK 4), asked of
    /// its Application interface once per app.
    fn note_toolkit(&mut self, node: &NodeId) {
        let Ok((bus, _)) = split(node) else { return };
        if self.window_relative.contains_key(bus) {
            return;
        }
        let app = node_id(bus, ROOT_PATH);
        let prop = |name: &str| {
            self.call::<_, OwnedValue>(&app, PROPERTIES, "Get", &("org.a11y.atspi.Application", name))
                .ok()
                .and_then(|v| String::try_from(v).ok())
                .unwrap_or_default()
        };
        let gtk4 = prop("ToolkitName").eq_ignore_ascii_case("gtk") && prop("Version").starts_with("4.");
        self.window_relative.insert(bus.to_string(), gtk4);
    }

    /// What to add to window extents of `node` to get screen coordinates: `None` for apps
    /// that report screen extents, or when the window cannot be found on X11 (Wayland).
    fn window_offset(&mut self, node: &NodeId, pid: Option<u32>) -> Option<(f64, f64)> {
        let (bus, _) = split(node).ok()?;
        if self.window_relative.get(bus) != Some(&true) {
            return None;
        }
        let window = match self.top_levels.get(node) {
            Some(w) => w.clone(),
            None => {
                let w = self.top_level(node);
                self.top_levels.insert(node.clone(), w.clone());
                w
            }
        };
        if let Some((at, origin)) = self.origins.get(&window) {
            if at.elapsed() < CACHE_TTL && *at > self.last_action {
                return *origin;
            }
        }
        let origin = self.find_origin(&window, pid?);
        self.origins.insert(window, (Instant::now(), origin));
        origin
    }

    /// The screen position of a GTK 4 window's (0, 0), from X11.
    fn find_origin(&mut self, window: &NodeId, pid: u32) -> Option<(f64, f64)> {
        let (x, y, w, h): (i32, i32, i32, i32) = self.call(window, COMPONENT, "GetExtents", &(WINDOW_COORDS,)).ok()?;
        let title = self.name_of(window);
        if self.screen.is_none() {
            self.screen = crate::x11::Screen::connect().ok();
        }
        let (sx, sy) = self.screen.as_ref()?.content_origin(pid, &title, (w, h))?;
        Some((f64::from(sx - x), f64::from(sy - y)))
    }

    /// Whether `node` has the keyboard focus.
    fn focused(&self, node: &NodeId) -> Result<bool, BackendError> {
        let state: Vec<u32> = self.call(node, ACCESSIBLE, "GetState", &())?;
        Ok(has_state(&state, STATE_FOCUSED))
    }

    /// Wait for focus to land on `node`: it moves asynchronously, and a key sent before it
    /// lands goes elsewhere.
    fn wait_focused(&self, node: &NodeId) -> Result<(), BackendError> {
        let deadline = Instant::now() + FOCUS_TIMEOUT;
        while !self.focused(node)? {
            if Instant::now() >= deadline {
                return Err(BackendError::Other(
                    "the element did not take keyboard focus; is its window active?".into(),
                ));
            }
            std::thread::sleep(Duration::from_millis(20));
        }
        Ok(())
    }

    /// Get keys sent next to `node`. Keys go to the focused widget, so focus it first, and
    /// only when needed: grabbing focus again can select the whole field (GTK entries do),
    /// and the next key would replace the text.
    ///
    /// GTK 4 has no `GrabFocus`. There the element's window is made active, an editable text
    /// is clicked to focus it, and keys for anything else go to whatever has the focus in
    /// that window, as they would for a person typing at it.
    fn focus_for_keys(&mut self, node: &NodeId) -> Result<(), BackendError> {
        // An open menu holds the keyboard grab, and its items are never focused, only
        // selected: keys for an item go to the menu.
        if matches!(map_role(&self.role_name(node)?), Role::Menu | Role::Menuitem) {
            return Ok(());
        }
        // A focused widget only has the focus within its window: the keys go to the active
        // window. A dialog the app opened is not always made active by the window manager.
        let window = self.top_level(node);
        let activated = self.activate(&window);
        if self.focused(node)? {
            return Ok(());
        }
        match self.call::<_, bool>(node, COMPONENT, "GrabFocus", &()) {
            Ok(_) => return self.wait_focused(node),
            Err(BackendError::Other(e)) if e.contains("NotSupported") => {}
            Err(e) => return Err(e),
        }
        activated?;
        if self.interfaces(node).iter().any(|i| i == EDITABLE_TEXT) {
            self.pointer_click(node)?;
            return self.wait_focused(node);
        }
        Ok(())
    }

    /// Make a top-level window the active one, through X11, and wait until the X input
    /// focus is in it. GTK 4 does not always report the active state again after a popover
    /// closes, so X11 decides; AT-SPI's state is the fallback without X11.
    fn activate(&mut self, window: &NodeId) -> Result<(), BackendError> {
        let pid = self
            .pid(window)
            .ok_or_else(|| BackendError::NotActionable("cannot tell which process owns the window".into()))?;
        let (_, _, w, h): (i32, i32, i32, i32) = self.call(window, COMPONENT, "GetExtents", &(WINDOW_COORDS,))?;
        let title = self.name_of(window);
        if self.screen.is_none() {
            self.screen = Some(crate::x11::Screen::connect()?);
        }
        let active = |b: &Self| -> bool {
            match b.screen.as_ref().and_then(|s| s.has_focus(pid, &title, (w, h))) {
                Some(focused) => focused,
                None => b
                    .call::<_, Vec<u32>>(window, ACCESSIBLE, "GetState", &())
                    .is_ok_and(|s| has_state(&s, STATE_ACTIVE)),
            }
        };
        if active(self) {
            return Ok(());
        }
        self.screen.as_ref().expect("connected above").activate(pid, &title, (w, h))?;
        let deadline = Instant::now() + FOCUS_TIMEOUT;
        while !active(self) && Instant::now() < deadline {
            std::thread::sleep(Duration::from_millis(20));
        }
        // The key is sent anyway: the window manager may have its reasons.
        Ok(())
    }

    /// Info read now, never from the prefetch.
    fn fresh_info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError> {
        self.note_toolkit(node);
        let fetched = async_io::block_on(self.fetch(node, self.interfaces.get(node).cloned()));
        self.store(node, fetched)
    }

    fn children_of(&self, node: &NodeId) -> Result<Vec<NodeId>, BackendError> {
        let kids: Vec<(String, OwnedObjectPath)> = self.call(node, ACCESSIBLE, "GetChildren", &())?;
        Ok(child_ids(kids))
    }

    /// The async twin of `children_of`.
    async fn children_async(&self, node: &NodeId) -> Result<Vec<NodeId>, BackendError> {
        let kids: Vec<(String, OwnedObjectPath)> = self.call_async(node, ACCESSIBLE, "GetChildren", &()).await?;
        Ok(child_ids(kids))
    }

    /// Remember the top-level window of `kids` (whose parent is `parent`) for apps that report
    /// window-relative extents, so their bounds can be moved onto the screen.
    fn note_top_level(&mut self, parent: &NodeId, kids: &[NodeId]) {
        let Ok((bus, _)) = split(parent) else { return };
        if self.window_relative.get(bus) == Some(&true) {
            let top = self.top_levels.get(parent).cloned().unwrap_or_else(|| self.top_level(parent));
            for k in kids {
                self.top_levels.insert(k.clone(), top.clone());
            }
        }
    }

    fn interfaces(&self, node: &NodeId) -> Vec<String> {
        self.call(node, ACCESSIBLE, "GetInterfaces", &()).unwrap_or_default()
    }

    fn text(&self, node: &NodeId) -> Option<String> {
        async_io::block_on(self.all_text(node))
    }

    fn parent(&self, node: &NodeId) -> Option<NodeId> {
        let (bus, path) = split(node).ok()?;
        let reply = self
            .conn
            .call_method(Some(bus), path, Some("org.freedesktop.DBus.Properties"), "Get", &(ACCESSIBLE, "Parent"))
            .ok()?;
        let value: OwnedValue = reply.body().deserialize().ok()?;
        let (bus, path) = <(String, OwnedObjectPath)>::try_from(value).ok()?;
        (path.as_str() != NULL_PATH).then(|| node_id(&bus, path.as_str()))
    }

    /// The node's top-level window: its last ancestor below the application.
    fn top_level(&self, node: &NodeId) -> NodeId {
        let mut current = node.clone();
        for _ in 0..MAX_DEPTH {
            match self.parent(&current) {
                Some(p) if !p.0.ends_with(ROOT_PATH) => current = p,
                _ => break,
            }
        }
        current
    }

    /// Where pointer input for `node` goes: the centre of its bounds, which must lie inside
    /// its window.
    fn pointer_target(&mut self, node: &NodeId) -> Result<(i32, i32), BackendError> {
        let info = self.fresh_info(node)?;
        // The registry's own desktop extents are a fixed 1024x768, not the X screen, so
        // the screen check is left to the window: the point must hit inside it.
        let (x, y) = pantomima_core::pointer::click_point(info.bounds.as_ref(), &[])?;
        let (x, y) = (x.round() as i32, y.round() as i32);
        // Only the window is checked: AT-SPI hit tests ignore z-order (a GTK overlay
        // reports the widget underneath), so they cannot tell whether something covers it.
        let window = self.top_level(node);
        if let Some(b) = self.fresh_info(&window).ok().and_then(|i| i.bounds) {
            let (wx, wy, ww, wh) = (b.x as i32, b.y as i32, b.width as i32, b.height as i32);
            if ww > 0 && wh > 0 && (x < wx || y < wy || x >= wx + ww || y >= wy + wh) {
                return Err(BackendError::NotActionable(format!(
                    "the element's centre ({x}, {y}) is outside its window; scroll it into view"
                )));
            }
        }
        Ok((x, y))
    }

    /// One pointer event that the registry daemon injects through XTest: `abs` moves the
    /// pointer to (x, y); `b<n>p`, `b<n>r` and `b<n>c` move there, then press, release or
    /// click button n. The real pointer moves.
    fn mouse_event(&self, x: i32, y: i32, name: &str) -> Result<(), BackendError> {
        let dec = node_id(REGISTRY, DEVICE_EVENT_CONTROLLER_PATH);
        self.call::<_, ()>(&dec, DEVICE_EVENT_CONTROLLER, "GenerateMouseEvent", &(x, y, name)).map_err(|e| match e {
            BackendError::Gone => BackendError::Unsupported(
                "the AT-SPI registry cannot synthesize pointer input here (it needs X11 with XTest)".into(),
            ),
            other => other,
        })
    }

    /// A GTK 4 drop-down and the rows of its popup. The drop-down itself has no action:
    /// clicking it clicks its toggle button. A row of the popup lies on a surface of its own,
    /// whose screen position AT-SPI does not tell, so it is chosen as `selectOption` would.
    /// `None` for anything else.
    fn click_in_dropdown(&mut self, node: &NodeId) -> Option<Result<ActionResult, BackendError>> {
        let role = self.role_name(node).ok()?;
        if role == "combo box" && !self.interfaces(node).iter().any(|i| i == SELECTION) {
            let toggle = self.find_child(node, "toggle button")?;
            // The popup takes keys through the active window, and activating the window
            // later would close it (see `select_in_dropdown`).
            let window = self.top_level(node);
            if let Err(e) = self.activate(&window) {
                return Some(Err(e));
            }
            let index = self.action_named(&toggle, &["click", "press", "activate"]).ok()?.unwrap_or(0);
            return Some(self.call::<_, bool>(&toggle, ACTION, "DoAction", &(index,)).map(|ok| {
                self.last_do_action = Instant::now();
                ActionResult {
                    route: ActionRoute::Semantic,
                    effect: if ok { Effect::Unverifiable } else { Effect::SuspectedNoop },
                }
            }));
        }
        if role != "list item" {
            return None;
        }
        let mut current = node.clone();
        for _ in 0..8 {
            current = self.parent(&current)?;
            if self.role_name(&current).ok()? == "combo box" {
                let toggle = self.find_child(&current, "toggle button")?;
                let name = async_io::block_on(self.content_name(node, 3));
                return Some(self.select_in_dropdown(&current, &toggle, &name));
            }
        }
        None
    }

    /// Click a showing menu item with the pointer, as a person would, so that a command that
    /// opens a modal dialog does not block the app's accessibility bridge (see `MENU_ITEMS`).
    /// `None` when this is not a showing menu item with bounds: the caller uses its action.
    ///
    /// The window check of `pointer_target` is skipped: a menu pops up outside its window.
    fn click_menu_item(&mut self, node: &NodeId) -> Option<Result<ActionResult, BackendError>> {
        if !MENU_ITEMS.contains(&self.role_name(node).ok()?.as_str()) {
            return None;
        }
        let info = self.fresh_info(node).ok()?;
        let b = info.bounds.filter(|b| info.states.visible && b.width > 0.0 && b.height > 0.0)?;
        let (x, y) = ((b.x + b.width / 2.0).round() as i32, (b.y + b.height / 2.0).round() as i32);
        Some(
            self.mouse_event(x, y, "b1c")
                .map(|()| ActionResult { route: ActionRoute::ForegroundInput, effect: Effect::Unverifiable }),
        )
    }

    /// Click the centre of an element that has no AT-SPI action.
    fn pointer_click(&mut self, node: &NodeId) -> Result<ActionResult, BackendError> {
        self.pointer(node, &Pointer::Click { button: MouseButton::Left, count: 1 })
    }

    /// A pointer gesture at the centre of `node`, as X11 core pointer events.
    fn pointer(&mut self, node: &NodeId, gesture: &Pointer) -> Result<ActionResult, BackendError> {
        let (x, y) = self.pointer_target(node)?;
        match gesture {
            Pointer::Click { button, count } => {
                let name = format!("b{}c", x11_button(*button));
                for _ in 0..*count {
                    self.mouse_event(x, y, &name)?;
                }
            }
            Pointer::Hover => self.mouse_event(x, y, "abs")?,
            Pointer::Scroll { dx, dy } => {
                // X11 has no wheel axis: buttons 4 and 5 turn it up and down, 6 and 7 left
                // and right, one notch per click.
                self.mouse_event(x, y, "abs")?;
                let notches = [(*dy, "b5c", "b4c"), (*dx, "b7c", "b6c")];
                for (delta, forward, back) in notches {
                    let name = if delta > 0 { forward } else { back };
                    for _ in 0..delta.unsigned_abs() {
                        self.mouse_event(x, y, name)?;
                    }
                }
            }
            Pointer::DragTo(to) => {
                let (tx, ty) = self.pointer_target(to)?;
                self.mouse_event(x, y, "b1p")?;
                let path =
                    pantomima_core::pointer::drag_path((f64::from(x), f64::from(y)), (f64::from(tx), f64::from(ty)));
                let moved = path.iter().try_for_each(|(px, py)| {
                    // Give the toolkit time to see each motion with the button down.
                    std::thread::sleep(DRAG_STEP_DELAY);
                    self.mouse_event(px.round() as i32, py.round() as i32, "abs")
                });
                std::thread::sleep(DRAG_STEP_DELAY);
                // Release even when a move failed, so the button is never left down.
                let released = self.mouse_event(tx, ty, "b1r");
                moved.and(released)?;
            }
        }
        Ok(ActionResult { route: ActionRoute::ForegroundInput, effect: Effect::Unverifiable })
    }

    fn click_action(&self, node: &NodeId) -> Result<Option<i32>, BackendError> {
        // Asking an object without the interface makes ATK log a critical warning.
        let has_action = match self.interfaces.get(node) {
            Some(i) => i.iter().any(|i| i == ACTION),
            None => self.interfaces(node).iter().any(|i| i == ACTION),
        };
        if !has_action {
            return Ok(None);
        }
        let actions: Vec<(String, String, String)> = match self.call(node, ACTION, "GetActions", &()) {
            Ok(a) => a,
            Err(BackendError::Gone) => return Ok(None),
            Err(e) => return Err(e),
        };
        for wanted in CLICK_ACTIONS {
            if let Some(i) = actions.iter().position(|(name, _, _)| name.eq_ignore_ascii_case(wanted)) {
                return Ok(Some(i as i32));
            }
        }
        Ok(if actions.is_empty() { None } else { Some(0) })
    }
}

impl Backend for AtspiBackend {
    fn name(&self) -> &'static str {
        crate::NAME
    }

    /// Top-level windows of every application on the bus.
    fn roots(&mut self) -> Result<Vec<NodeId>, BackendError> {
        // Each walk starts here: drop prefetched info no walk can use any more.
        self.prefetched.retain(|_, c| c.fetched.elapsed() < CACHE_TTL);
        if self.top_levels.len() > 100_000 {
            self.top_levels.clear();
        }
        let root = node_id(REGISTRY, ROOT_PATH);
        let apps = self.children_of(&root)?;
        // Ask every app at once; a dead or hung app should not break the whole desktop.
        let replies = async_io::block_on(futures_util::future::join_all(
            apps.iter()
                .map(|app| self.call_async::<_, Vec<(String, OwnedObjectPath)>>(app, ACCESSIBLE, "GetChildren", &())),
        ));
        Ok(replies
            .into_iter()
            .filter_map(Result::ok)
            .flatten()
            .filter(|(_, p)| p.as_str() != "/org/a11y/atspi/null")
            .map(|(b, p)| node_id(&b, p.as_str()))
            .collect())
    }

    /// Children, with their info fetched for all of them at once: the walk that
    /// asked for them reads it next, so a parent costs two round trips in total.
    fn children(&mut self, node: &NodeId) -> Result<Vec<NodeId>, BackendError> {
        let kids = self.children_of(node)?;
        self.note_toolkit(node);
        self.note_top_level(node, &kids);
        let fetched = async_io::block_on(futures_util::future::join_all(
            kids.iter().map(|k| self.fetch(k, self.interfaces.get(k).cloned())),
        ));
        for (k, f) in kids.iter().zip(fetched) {
            // A child that vanished meanwhile is reported by the walk when it asks.
            let _ = self.store(k, f);
        }
        Ok(kids)
    }

    /// The window whose state set has ACTIVE: the one the window manager focused.
    fn focused_window(&mut self) -> Result<Option<NodeId>, BackendError> {
        let roots = self.roots()?;
        let states = async_io::block_on(futures_util::future::join_all(
            roots.iter().map(|r| self.call_async::<_, Vec<u32>>(r, ACCESSIBLE, "GetState", &())),
        ));
        Ok(roots
            .into_iter()
            .zip(states)
            .find(|(_, s)| s.as_ref().is_ok_and(|s| s.first().is_some_and(|w| w & (1 << STATE_ACTIVE) != 0)))
            .map(|(r, _)| r))
    }

    fn start_recording(&mut self) -> Result<(), BackendError> {
        if self.recorder.is_none() {
            self.recorder = Some(crate::record::Recorder::start(&self.address)?);
        }
        Ok(())
    }

    fn user_events(&mut self) -> Result<Vec<UserEvent>, BackendError> {
        let events = self.recorder.as_ref().map(|r| r.take()).unwrap_or_default();
        if !events.is_empty() {
            // The app changed under us; what we prefetched may be stale.
            self.last_action = Instant::now();
        }
        Ok(events)
    }

    fn stop_recording(&mut self) {
        self.recorder = None;
    }

    fn info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError> {
        if let Some(c) = self.prefetched.get(node) {
            if c.fetched > self.last_action && c.fetched.elapsed() < CACHE_TTL {
                return Ok(c.info.clone());
            }
        }
        self.fresh_info(node)
    }

    /// Level by level: the children of every element on a level, then the info of every
    /// element on the next, each batch sent before waiting for any reply. A tree costs two
    /// round trips per level instead of two per parent, and nothing is fetched twice because
    /// a prefetch got older than `CACHE_TTL` while the walk was elsewhere.
    fn subtree(&mut self, node: &NodeId, max_depth: Option<usize>) -> Result<Vec<TreeNode>, BackendError> {
        struct Read {
            node: NodeId,
            info: ElementInfo,
            depth: usize,
            children: Vec<usize>,
        }
        let info = self.info(node)?;
        let mut read = vec![Read { node: node.clone(), info, depth: 0, children: Vec::new() }];
        let mut level = vec![0];
        let mut depth = 0;
        while !level.is_empty() && max_depth.is_none_or(|d| depth < d) {
            let mut next: Vec<(usize, NodeId)> = Vec::new();
            for batch in level.chunks(BATCH) {
                for &i in batch {
                    self.note_toolkit(&read[i].node);
                }
                let lists = async_io::block_on(futures_util::future::join_all(
                    batch.iter().map(|&i| self.children_async(&read[i].node)),
                ));
                for (&i, kids) in batch.iter().zip(lists) {
                    let kids = match kids {
                        Ok(k) => k,
                        Err(BackendError::Gone) => continue,
                        Err(e) => return Err(e),
                    };
                    let parent = read[i].node.clone();
                    self.note_top_level(&parent, &kids);
                    next.extend(kids.into_iter().map(|k| (i, k)));
                }
            }
            let mut next_level = Vec::with_capacity(next.len());
            for batch in next.chunks(BATCH) {
                let fetched = async_io::block_on(futures_util::future::join_all(
                    batch.iter().map(|(_, k)| self.fetch(k, self.interfaces.get(k).cloned())),
                ));
                for ((parent, k), f) in batch.iter().zip(fetched) {
                    match self.store(k, f) {
                        Ok(info) => {
                            let at = read.len();
                            read[*parent].children.push(at);
                            next_level.push(at);
                            read.push(Read { node: k.clone(), info, depth: depth + 1, children: Vec::new() });
                        }
                        Err(BackendError::Gone) => {}
                        Err(e) => return Err(e),
                    }
                }
            }
            level = next_level;
            depth += 1;
        }
        // Back into tree order.
        let mut out = Vec::with_capacity(read.len());
        let mut stack = vec![0];
        while let Some(i) = stack.pop() {
            out.push(TreeNode { node: read[i].node.clone(), info: read[i].info.clone(), depth: read[i].depth });
            stack.extend(read[i].children.iter().rev());
        }
        Ok(out)
    }

    fn perform(&mut self, node: &NodeId, action: &Action) -> Result<ActionResult, BackendError> {
        // Whatever we prefetched before the action may no longer be true.
        self.last_action = Instant::now();
        match action {
            Action::Click => {
                if let Some(result) = self.click_menu_item(node) {
                    return result;
                }
                if let Some(result) = self.click_in_dropdown(node) {
                    return result;
                }
                // A click on a table row selects it, as a single click does. The row's own
                // action (GTK 4 column view) leaves the selection as it was, and Selection
                // can pick another row (see `select`), so a row on screen gets a real click.
                if matches!(self.role_name(node)?.as_str(), "row" | "table row")
                    && self.parent_node(node).is_ok_and(|p| self.interfaces(&p).iter().any(|i| i == SELECTION))
                {
                    if self.is_selected(node) || !self.fresh_info(node)?.states.visible {
                        return self.select(node);
                    }
                    let route = self.pointer_click(node)?.route;
                    let effect =
                        if self.settles(|b| b.is_selected(node)) { Effect::Confirmed } else { Effect::SuspectedNoop };
                    return Ok(ActionResult { route, effect });
                }
                // A GTK 3 menu's "click" only opens it, but a click on an open menu's title
                // closes it.
                if self.role_name(node)? == "menu" && self.expanded(node)? == Some(true) {
                    return self.expand(node, false);
                }
                let Some(index) = self.click_action(node)? else {
                    return self.pointer_click(node);
                };
                let ok: bool = self.call(node, ACTION, "DoAction", &(index,))?;
                self.last_do_action = Instant::now();
                let effect = if ok { Effect::Unverifiable } else { Effect::SuspectedNoop };
                Ok(ActionResult { route: ActionRoute::Semantic, effect })
            }
            Action::Pointer(gesture) => self.pointer(node, gesture),
            Action::Fill(text) => {
                let interfaces = self.interfaces(node);
                if !interfaces.iter().any(|i| i == EDITABLE_TEXT) && interfaces.iter().any(|i| i == VALUE) {
                    return self.set_value(node, text);
                }
                if !interfaces.iter().any(|i| i == EDITABLE_TEXT) {
                    return Err(BackendError::Unsupported("this element is not editable text".into()));
                }
                let _: bool = self.call(node, EDITABLE_TEXT, "SetTextContents", &(text.as_str(),))?;
                self.last_do_action = Instant::now();
                let effect = match self.text(node) {
                    Some(now) if &now == text => Effect::Confirmed,
                    Some(_) => Effect::SuspectedNoop,
                    None => Effect::Unverifiable,
                };
                Ok(ActionResult { route: ActionRoute::Semantic, effect })
            }
            Action::Press(chord) => {
                let (mods, keysym) = crate::keys::x11_key(chord);
                self.focus_for_keys(node)?;
                std::thread::sleep(INPUT_AFTER_ACTION.saturating_sub(self.last_do_action.elapsed()));
                self.generate_key(keysym, mods)?;
                Ok(ActionResult { route: ActionRoute::ForegroundInput, effect: Effect::Unverifiable })
            }
            Action::Select => self.select(node),
            Action::SelectOption(option) => self.select_option(node, option),
            Action::Expand => self.expand(node, true),
            Action::Collapse => self.expand(node, false),
        }
    }

    /// Elements and windows alike are their screen extents, cut out of the root window.
    /// Component.ScrollTo(ANYWHERE). GTK 3 and 4 scroll their scrolled windows and tree views.
    fn scroll_into_view(&mut self, node: &NodeId) -> Result<(), BackendError> {
        const SCROLL_ANYWHERE: u32 = 6;
        let scrolled: bool = self.call(node, COMPONENT, "ScrollTo", &(SCROLL_ANYWHERE,))?;
        if scrolled {
            Ok(())
        } else {
            Err(BackendError::Unsupported("the app does not scroll this element into view".into()))
        }
    }

    fn capture(&mut self, node: &NodeId, _kind: CaptureKind) -> Result<Image, BackendError> {
        let bounds = self
            .fresh_info(node)?
            .bounds
            .ok_or_else(|| BackendError::NotActionable("the element reports no bounds".into()))?;
        if self.screen.is_none() {
            self.screen = Some(crate::x11::Screen::connect()?);
        }
        self.screen.as_ref().expect("connected above").capture(bounds)
    }
}

/// Node ids of the children `GetChildren` returned, without null references.
fn child_ids(kids: Vec<(String, OwnedObjectPath)>) -> Vec<NodeId> {
    kids.into_iter().filter(|(_, p)| p.as_str() != NULL_PATH).map(|(b, p)| node_id(&b, p.as_str())).collect()
}

/// X11 button numbers.
fn x11_button(button: MouseButton) -> u8 {
    match button {
        MouseButton::Left => 1,
        MouseButton::Middle => 2,
        MouseButton::Right => 3,
    }
}
