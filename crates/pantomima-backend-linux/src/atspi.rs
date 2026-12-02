use std::time::{Duration, Instant};

use pantomima_core::{Action, Backend, BackendError, MouseButton, NodeId, Pointer};
use pantomima_protocol::{ActionResult, ActionRoute, Effect, ElementInfo, Rect, States};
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
const DEVICE_EVENT_CONTROLLER: &str = "org.a11y.atspi.DeviceEventController";
const DEVICE_EVENT_CONTROLLER_PATH: &str = "/org/a11y/atspi/registry/deviceeventcontroller";
const NULL_PATH: &str = "/org/a11y/atspi/null";
/// AT-SPI coordinate type for screen coordinates.
const SCREEN_COORDS: u32 = 0;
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

/// Prefetched info younger than this is reused, unless an action ran since.
/// Every selector query re-walks the tree, so this only matters for refs.
const CACHE_TTL: Duration = Duration::from_millis(250);

struct Prefetched {
    info: ElementInfo,
    fetched: Instant,
}

pub struct AtspiBackend {
    conn: Connection,
    prefetched: std::collections::HashMap<NodeId, Prefetched>,
    last_action: Instant,
    /// Interfaces of each node; they are fixed for the life of an object.
    interfaces: std::collections::HashMap<NodeId, Vec<String>>,
    /// Process id of each app's bus name; it never changes while the name exists.
    pids: std::collections::HashMap<String, Option<u32>>,
}

/// A node is the D-Bus name of the app that owns it plus its object path.
fn node_id(bus: &str, path: &str) -> NodeId {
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
            interfaces: Default::default(),
            pids: Default::default(),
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
            self.call_async::<_, (i32, i32, i32, i32)>(node, COMPONENT, "GetExtents", &(0u32,)),
        )
        .await;
        let role_name = role_name?;
        let state = state?;
        let interfaces = interfaces.unwrap_or_default();
        let props = props.unwrap_or_default();
        let prop = |key: &str| props.get(key).and_then(|v| v.try_clone().ok()).and_then(|v| String::try_from(v).ok());

        let has = |bit: u32| state.get((bit / 32) as usize).is_some_and(|w| w & (1 << (bit % 32)) != 0);
        let role = map_role(&role_name);
        let value = if interfaces.iter().any(|i| i == TEXT) && role == pantomima_protocol::Role::Textbox {
            self.call_async::<_, String>(node, TEXT, "GetText", &(0i32, -1i32)).await.ok()
        } else {
            None
        };
        let bounds = extents.ok().filter(|_| interfaces.iter().any(|i| i == COMPONENT)).map(|(x, y, w, h)| Rect {
            x: x as f64,
            y: y as f64,
            width: w as f64,
            height: h as f64,
        });
        let info = ElementInfo {
            role,
            name: prop("Name").unwrap_or_default(),
            value,
            test_id: prop("AccessibleId").filter(|s| !s.is_empty()),
            native_role: Some(role_name.clone()),
            pid: None, // filled in by `store`, from a per-app cache
            states: States {
                visible: has(STATE_VISIBLE) && has(STATE_SHOWING),
                enabled: has(STATE_ENABLED) || has(STATE_SENSITIVE),
                focused: has(STATE_FOCUSED),
                checked: CHECKABLE.contains(&role_name.as_str()).then(|| has(STATE_CHECKED)),
                expanded: has(STATE_EXPANDABLE).then(|| has(STATE_EXPANDED)),
                selected: has(STATE_SELECTED),
            },
            bounds,
        };
        Ok((info, interfaces))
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

    fn children_of(&self, node: &NodeId) -> Result<Vec<NodeId>, BackendError> {
        let kids: Vec<(String, OwnedObjectPath)> = self.call(node, ACCESSIBLE, "GetChildren", &())?;
        Ok(kids
            .into_iter()
            .filter(|(_, p)| p.as_str() != "/org/a11y/atspi/null")
            .map(|(b, p)| node_id(&b, p.as_str()))
            .collect())
    }

    fn interfaces(&self, node: &NodeId) -> Vec<String> {
        self.call(node, ACCESSIBLE, "GetInterfaces", &()).unwrap_or_default()
    }

    fn text(&self, node: &NodeId) -> Option<String> {
        self.call::<_, String>(node, TEXT, "GetText", &(0i32, -1i32)).ok()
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
        let info = async_io::block_on(self.fetch(node, self.interfaces.get(node).cloned()))?.0;
        // The registry's own desktop extents are a fixed 1024x768, not the X screen, so
        // the screen check is left to the window: the point must hit inside it.
        let (x, y) = pantomima_core::pointer::click_point(info.bounds.as_ref(), &[])?;
        let (x, y) = (x.round() as i32, y.round() as i32);
        // Only the window is checked: AT-SPI hit tests ignore z-order (a GTK overlay
        // reports the widget underneath), so they cannot tell whether something covers it.
        let window = self.top_level(node);
        let extents: Result<(i32, i32, i32, i32), _> = self.call(&window, COMPONENT, "GetExtents", &(SCREEN_COORDS,));
        if let Ok((wx, wy, ww, wh)) = extents {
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

    fn info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError> {
        if let Some(c) = self.prefetched.get(node) {
            if c.fetched > self.last_action && c.fetched.elapsed() < CACHE_TTL {
                return Ok(c.info.clone());
            }
        }
        let fetched = async_io::block_on(self.fetch(node, self.interfaces.get(node).cloned()));
        self.store(node, fetched)
    }

    fn perform(&mut self, node: &NodeId, action: &Action) -> Result<ActionResult, BackendError> {
        // Whatever we prefetched before the action may no longer be true.
        self.last_action = Instant::now();
        match action {
            Action::Click => {
                let Some(index) = self.click_action(node)? else {
                    return self.pointer_click(node);
                };
                let ok: bool = self.call(node, ACTION, "DoAction", &(index,))?;
                let effect = if ok { Effect::Unverifiable } else { Effect::SuspectedNoop };
                Ok(ActionResult { route: ActionRoute::Semantic, effect })
            }
            Action::Pointer(gesture) => self.pointer(node, gesture),
            Action::Fill(text) => {
                if !self.interfaces(node).iter().any(|i| i == EDITABLE_TEXT) {
                    return Err(BackendError::Unsupported("this element is not editable text".into()));
                }
                let _: bool = self.call(node, EDITABLE_TEXT, "SetTextContents", &(text.as_str(),))?;
                let effect = match self.text(node) {
                    Some(now) if &now == text => Effect::Confirmed,
                    Some(_) => Effect::SuspectedNoop,
                    None => Effect::Unverifiable,
                };
                Ok(ActionResult { route: ActionRoute::Semantic, effect })
            }
            Action::Press(chord) => {
                let (mods, keysym) = crate::keys::parse_chord(chord).map_err(BackendError::Unsupported)?;
                // Keys go to the focused widget, so focus the element first.
                // Only when needed: grabbing focus again can select the whole field
                // (GTK entries do), and the next key would replace the text.
                let focused = |b: &Self| -> Result<bool, BackendError> {
                    let state: Vec<u32> = b.call(node, ACCESSIBLE, "GetState", &())?;
                    Ok(state.first().is_some_and(|w| w & (1 << STATE_FOCUSED) != 0))
                };
                if !focused(self)? {
                    let _: bool = self.call(node, COMPONENT, "GrabFocus", &())?;
                    // Focus moves asynchronously; a key sent before it lands goes elsewhere.
                    let deadline = Instant::now() + FOCUS_TIMEOUT;
                    while !focused(self)? {
                        if Instant::now() >= deadline {
                            return Err(BackendError::Other(
                                "the element did not take keyboard focus; is its window active?".into(),
                            ));
                        }
                        std::thread::sleep(Duration::from_millis(20));
                    }
                }
                self.generate_key(keysym, mods)?;
                Ok(ActionResult { route: ActionRoute::ForegroundInput, effect: Effect::Unverifiable })
            }
        }
    }
}

/// X11 button numbers.
fn x11_button(button: MouseButton) -> u8 {
    match button {
        MouseButton::Left => 1,
        MouseButton::Middle => 2,
        MouseButton::Right => 3,
    }
}
