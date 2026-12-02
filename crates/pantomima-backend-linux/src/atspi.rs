use std::time::Duration;

use pantomima_core::{Action, Backend, BackendError, NodeId};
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

/// Apps that hang must not hang the driver.
const CALL_TIMEOUT: Duration = Duration::from_secs(2);

// AT-SPI state bits (AtspiStateType).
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

pub struct AtspiBackend {
    conn: Connection,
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
        Ok(AtspiBackend { conn, pids: Default::default() })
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

    fn property(&self, node: &NodeId, iface: &str, name: &str) -> Result<OwnedValue, BackendError> {
        self.call(node, "org.freedesktop.DBus.Properties", "Get", &(iface, name))
    }

    fn string_property(&self, node: &NodeId, iface: &str, name: &str) -> Option<String> {
        self.property(node, iface, name).ok().and_then(|v| String::try_from(v).ok())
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

    fn click_action(&self, node: &NodeId) -> Result<Option<i32>, BackendError> {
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
        let root = node_id(REGISTRY, ROOT_PATH);
        let mut windows = Vec::new();
        for app in self.children_of(&root)? {
            // A dead or hung app should not break the whole desktop.
            if let Ok(kids) = self.children_of(&app) {
                windows.extend(kids);
            }
        }
        Ok(windows)
    }

    fn children(&mut self, node: &NodeId) -> Result<Vec<NodeId>, BackendError> {
        self.children_of(node)
    }

    fn info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError> {
        let role_name: String = self.call(node, ACCESSIBLE, "GetRoleName", &())?;
        let name = self.string_property(node, ACCESSIBLE, "Name").unwrap_or_default();
        let state: Vec<u32> = self.call(node, ACCESSIBLE, "GetState", &())?;
        let has = |bit: u32| state.get((bit / 32) as usize).is_some_and(|w| w & (1 << (bit % 32)) != 0);
        let role = map_role(&role_name);
        let interfaces = self.interfaces(node);
        let value = if interfaces.iter().any(|i| i == TEXT) && role == pantomima_protocol::Role::Textbox {
            self.text(node)
        } else {
            None
        };
        let bounds = if interfaces.iter().any(|i| i == COMPONENT) {
            self.call::<_, (i32, i32, i32, i32)>(node, COMPONENT, "GetExtents", &(0u32,))
                .ok()
                .map(|(x, y, w, h)| Rect { x: x as f64, y: y as f64, width: w as f64, height: h as f64 })
        } else {
            None
        };
        let test_id = self.string_property(node, ACCESSIBLE, "AccessibleId").filter(|s| !s.is_empty());
        Ok(ElementInfo {
            role,
            name,
            value,
            test_id,
            native_role: Some(role_name.clone()),
            pid: self.pid(node),
            states: States {
                visible: has(STATE_VISIBLE) && has(STATE_SHOWING),
                enabled: has(STATE_ENABLED) || has(STATE_SENSITIVE),
                focused: has(STATE_FOCUSED),
                checked: CHECKABLE.contains(&role_name.as_str()).then(|| has(STATE_CHECKED)),
                expanded: has(STATE_EXPANDABLE).then(|| has(STATE_EXPANDED)),
                selected: has(STATE_SELECTED),
            },
            bounds,
        })
    }

    fn perform(&mut self, node: &NodeId, action: &Action) -> Result<ActionResult, BackendError> {
        match action {
            Action::Click => {
                let index = self.click_action(node)?.ok_or_else(|| {
                    BackendError::Unsupported(
                        "this element exposes no AT-SPI action; pointer input is not implemented yet".into(),
                    )
                })?;
                let ok: bool = self.call(node, ACTION, "DoAction", &(index,))?;
                let effect = if ok { Effect::Unverifiable } else { Effect::SuspectedNoop };
                Ok(ActionResult { route: ActionRoute::Semantic, effect })
            }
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
            Action::Press(_) => Err(BackendError::Unsupported(
                "key presses need input injection (XTest or libei), which the Linux backend does not have yet".into(),
            )),
        }
    }
}
