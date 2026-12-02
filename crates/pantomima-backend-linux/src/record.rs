//! Recording what a person does, from AT-SPI events.
//!
//! AT-SPI has no "clicked" event, so a click is a left button release (from the X
//! RECORD extension, or else the registry daemon's `mouse:button` events, which
//! only sample the pointer and can miss quick clicks) plus a hit test with
//! `Component.GetAccessibleAtPoint`, down from the window under the pointer. Text
//! edits come from `object:text-changed`. Events are read on threads of their own,
//! with their own connections, so the element under the pointer is found while it
//! is still there.

use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use pantomima_core::{BackendError, NodeId, UserEvent, UserEventKind};
use zbus::blocking::{Connection, MessageIterator};
use zbus::message::Type;
use zbus::zvariant::{OwnedObjectPath, OwnedValue};
use zbus::MatchRule;

const REGISTRY: &str = "org.a11y.atspi.Registry";
const REGISTRY_PATH: &str = "/org/a11y/atspi/registry";
const ROOT_PATH: &str = "/org/a11y/atspi/accessible/root";
const NULL_PATH: &str = "/org/a11y/atspi/null";
const ACCESSIBLE: &str = "org.a11y.atspi.Accessible";
const COMPONENT: &str = "org.a11y.atspi.Component";
/// Clicks come from here when X RECORD is not available.
const MOUSE_EVENT: &str = "mouse:button";
const TEXT_EVENT: &str = "object:text-changed";
const STATE_ACTIVE: u32 = 1;
const STATE_SHOWING: u32 = 25;
/// Screen coordinates, for GetAccessibleAtPoint and Contains.
const SCREEN: u32 = 0;
/// A hit test never needs more levels than this; it guards against cycles.
const MAX_DEPTH: usize = 64;

pub struct Recorder {
    events: Arc<Mutex<Vec<UserEvent>>>,
    stop: Arc<AtomicBool>,
    conn: Connection,
    registered: Vec<&'static str>,
    xrecord: Option<xrecord::Stop>,
}

impl Recorder {
    pub fn start(address: &str) -> Result<Self, BackendError> {
        let conn = zbus::blocking::connection::Builder::address(address)
            .and_then(|b| b.method_timeout(Duration::from_secs(2)).build())
            .map_err(|e| BackendError::Other(format!("cannot connect to the accessibility bus: {e}")))?;
        let rule = MatchRule::builder()
            .msg_type(Type::Signal)
            .path_namespace("/org/a11y/atspi")
            .map_err(|e| BackendError::Other(e.to_string()))?
            .build();
        let messages = MessageIterator::for_match_rule(rule, &conn, Some(1024))
            .map_err(|e| BackendError::Other(format!("cannot listen to AT-SPI events: {e}")))?;
        let events = Arc::new(Mutex::new(Vec::new()));
        let stop = Arc::new(AtomicBool::new(false));
        let xrecord = xrecord::start(conn.clone(), events.clone()).ok();
        let mut registered = vec![TEXT_EVENT];
        if xrecord.is_none() {
            registered.push(MOUSE_EVENT);
        }
        for event in &registered {
            register(&conn, "RegisterEvent", event)?;
        }

        let (thread_events, thread_stop, thread_conn) = (events.clone(), stop.clone(), conn.clone());
        let mouse = xrecord.is_none();
        std::thread::Builder::new()
            .name("pantomima-atspi-recorder".into())
            .spawn(move || listen(messages, &thread_conn, mouse, &thread_events, &thread_stop))
            .map_err(|e| BackendError::Other(format!("cannot start the recorder thread: {e}")))?;
        Ok(Recorder { events, stop, conn, registered, xrecord })
    }

    pub fn take(&self) -> Vec<UserEvent> {
        std::mem::take(&mut *self.events.lock().unwrap_or_else(|p| p.into_inner()))
    }
}

impl Drop for Recorder {
    fn drop(&mut self) {
        // The thread ends at the next signal it sees; without listeners apps stop sending them.
        self.stop.store(true, Ordering::Relaxed);
        if let Some(x) = self.xrecord.take() {
            x.stop();
        }
        for event in &self.registered {
            let _ = register(&self.conn, "DeregisterEvent", event);
        }
    }
}

/// `RegisterEvent(event, properties, app_bus_name)` since at-spi2-core 2.46; `(event)` before.
fn register(conn: &Connection, method: &str, event: &str) -> Result<(), BackendError> {
    let call3 =
        conn.call_method(Some(REGISTRY), REGISTRY_PATH, Some(REGISTRY), method, &(event, Vec::<String>::new(), ""));
    if call3.is_ok() {
        return Ok(());
    }
    conn.call_method(Some(REGISTRY), REGISTRY_PATH, Some(REGISTRY), method, &(event,))
        .map(|_| ())
        .map_err(|e| BackendError::Other(format!("AT-SPI {method}({event}): {e}")))
}

/// `mouse`: take clicks from the registry's mouse events (X RECORD is not available).
fn listen(
    messages: MessageIterator,
    conn: &Connection,
    mouse: bool,
    events: &Mutex<Vec<UserEvent>>,
    stop: &AtomicBool,
) {
    for msg in messages {
        if stop.load(Ordering::Relaxed) {
            return;
        }
        let Ok(msg) = msg else { continue };
        let header = msg.header();
        let (Some(interface), Some(member), Some(path), Some(sender)) =
            (header.interface(), header.member(), header.path(), header.sender())
        else {
            continue;
        };
        let event = match (interface.as_str(), member.as_str()) {
            ("org.a11y.atspi.Event.Object", "TextChanged") => {
                Some(UserEvent { node: crate::atspi::node_id(sender, path), kind: UserEventKind::ValueChanged })
            }
            ("org.a11y.atspi.Event.Mouse", "Button") if mouse => match fields(&msg) {
                // Button 1 released: a left click (or the end of a drag) at x, y.
                Some((detail, x, y)) if detail == "1r" => {
                    hit_test(conn, x, y).map(|node| UserEvent { node, kind: UserEventKind::Clicked })
                }
                _ => None,
            },
            _ => None,
        };
        if let Some(e) = event {
            events.lock().unwrap_or_else(|p| p.into_inner()).push(e);
        }
    }
}

/// `detail`, `detail1` and `detail2` of an AT-SPI event, in either body layout.
fn fields(msg: &zbus::Message) -> Option<(String, i32, i32)> {
    type Props = std::collections::HashMap<String, OwnedValue>;
    let body = msg.body();
    if let Ok((d, d1, d2, _, _)) = body.deserialize::<(String, i32, i32, OwnedValue, Props)>() {
        return Some((d, d1, d2));
    }
    body.deserialize::<(String, i32, i32, OwnedValue, (String, OwnedObjectPath))>()
        .ok()
        .map(|(d, d1, d2, _, _)| (d, d1, d2))
}

/// The deepest element at screen point `x`, `y`: in the active window if the
/// point is inside it (a click activates its window), else in the first showing
/// window that contains it.
pub(crate) fn hit_test(conn: &Connection, x: i32, y: i32) -> Option<NodeId> {
    let apps: Vec<(String, OwnedObjectPath)> = children(conn, REGISTRY, ROOT_PATH);
    let mut windows: Vec<((String, OwnedObjectPath), bool)> = Vec::new();
    for (bus, path) in apps {
        for w in children(conn, &bus, path.as_str()) {
            let state: Vec<u32> = conn
                .call_method(Some(w.0.as_str()), w.1.as_str(), Some(ACCESSIBLE), "GetState", &())
                .ok()
                .and_then(|r| r.body().deserialize().ok())
                .unwrap_or_default();
            let has = |bit: u32| state.first().is_some_and(|s| s & (1 << bit) != 0);
            if has(STATE_SHOWING) {
                windows.push((w, has(STATE_ACTIVE)));
            }
        }
    }
    windows.sort_by_key(|(_, active)| !active);
    let (mut bus, mut path) = windows.into_iter().map(|(w, _)| w).find(|(b, p)| contains(conn, b, p.as_str(), x, y))?;
    for _ in 0..MAX_DEPTH {
        let next: Option<(String, OwnedObjectPath)> = conn
            .call_method(Some(bus.as_str()), path.as_str(), Some(COMPONENT), "GetAccessibleAtPoint", &(x, y, SCREEN))
            .ok()
            .and_then(|r| r.body().deserialize().ok());
        match next {
            Some((b, p)) if p.as_str() != NULL_PATH && !(b == bus && p == path) => (bus, path) = (b, p),
            _ => break,
        }
    }
    Some(crate::atspi::node_id(&bus, path.as_str()))
}

fn children(conn: &Connection, bus: &str, path: &str) -> Vec<(String, OwnedObjectPath)> {
    conn.call_method(Some(bus), path, Some(ACCESSIBLE), "GetChildren", &())
        .ok()
        .and_then(|r| r.body().deserialize::<Vec<(String, OwnedObjectPath)>>().ok())
        .unwrap_or_default()
        .into_iter()
        .filter(|(_, p)| p.as_str() != NULL_PATH)
        .collect()
}

fn contains(conn: &Connection, bus: &str, path: &str, x: i32, y: i32) -> bool {
    conn.call_method(Some(bus), path, Some(COMPONENT), "Contains", &(x, y, SCREEN))
        .ok()
        .and_then(|r| r.body().deserialize::<bool>().ok())
        .unwrap_or(false)
}

/// Left clicks anywhere on the X display, from the RECORD extension.
mod xrecord {
    use std::sync::{Arc, Mutex};

    use pantomima_core::{UserEvent, UserEventKind};
    use x11rb::connection::Connection as _;
    use x11rb::protocol::record::{self, ConnectionExt as _};
    use x11rb::rust_connection::RustConnection;

    const BUTTON_PRESS: u8 = 4;
    const BUTTON_RELEASE: u8 = 5;
    const LEFT: u8 = 1;
    /// Pixels the pointer may move between press and release for it to be a click.
    const SLOP: i32 = 6;
    /// Category of RECORD replies that carry intercepted protocol data.
    const FROM_SERVER: u8 = 0;

    /// Ends the recording when dropped or stopped.
    pub struct Stop {
        conn: RustConnection,
        context: record::Context,
    }

    impl Stop {
        pub fn stop(self) {}
    }

    impl Drop for Stop {
        fn drop(&mut self) {
            let _ = self.conn.record_disable_context(self.context);
            let _ = self.conn.record_free_context(self.context);
            let _ = self.conn.flush();
        }
    }

    pub fn start(atspi: zbus::blocking::Connection, events: Arc<Mutex<Vec<UserEvent>>>) -> Result<Stop, String> {
        let (control, _) = x11rb::connect(None).map_err(|e| e.to_string())?;
        let (data, _) = x11rb::connect(None).map_err(|e| e.to_string())?;
        control.record_query_version(1, 13).map_err(|e| e.to_string())?.reply().map_err(|e| e.to_string())?;
        let none8 = record::Range8 { first: 0, last: 0 };
        let none16 = record::Range16 { first: 0, last: 0 };
        let none_ext = record::ExtRange { major: none8, minor: none16 };
        let range = record::Range {
            core_requests: none8,
            core_replies: none8,
            ext_requests: none_ext,
            ext_replies: none_ext,
            delivered_events: none8,
            device_events: record::Range8 { first: BUTTON_PRESS, last: BUTTON_RELEASE },
            errors: none8,
            client_started: false,
            client_died: false,
        };
        let context = control.generate_id().map_err(|e| e.to_string())?;
        control
            .record_create_context(context, 0, &[record::CS::ALL_CLIENTS.into()], &[range])
            .map_err(|e| e.to_string())?
            .check()
            .map_err(|e| e.to_string())?;
        std::thread::Builder::new()
            .name("pantomima-xrecord".into())
            .spawn(move || {
                let Ok(replies) = data.record_enable_context(context) else { return };
                let mut pressed_at = None;
                for reply in replies {
                    let Ok(reply) = reply else { break };
                    if reply.category != FROM_SERVER {
                        continue;
                    }
                    // Each intercepted event is a 32-byte xEvent.
                    for event in (0..reply.data.len() / 32).map(|i| &reply.data[i * 32..(i + 1) * 32]) {
                        let x = i16::from_ne_bytes([event[20], event[21]]) as i32;
                        let y = i16::from_ne_bytes([event[22], event[23]]) as i32;
                        match (event[0] & 0x7f, event[1]) {
                            (BUTTON_PRESS, LEFT) => pressed_at = Some((x, y)),
                            (BUTTON_RELEASE, LEFT) => {
                                let click = pressed_at
                                    .take()
                                    .is_some_and(|(px, py)| (px - x).abs() <= SLOP && (py - y).abs() <= SLOP);
                                if !click {
                                    continue;
                                }
                                if let Some(node) = super::hit_test(&atspi, x, y) {
                                    events
                                        .lock()
                                        .unwrap_or_else(|p| p.into_inner())
                                        .push(UserEvent { node, kind: UserEventKind::Clicked });
                                }
                            }
                            _ => {}
                        }
                    }
                }
            })
            .map_err(|e| e.to_string())?;
        Ok(Stop { conn: control, context })
    }
}
