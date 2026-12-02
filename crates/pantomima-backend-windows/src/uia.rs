use std::collections::HashMap;
use std::time::{Duration, Instant};

use pantomima_core::{Action, Backend, BackendError, MouseButton, NodeId, Pointer};
use pantomima_protocol::{ActionResult, ActionRoute, Effect, ElementInfo, Rect, States};
use uiautomation::core::UICacheRequest;
use uiautomation::inputs::Keyboard;
use uiautomation::patterns::{
    UIExpandCollapsePattern, UIInvokePattern, UISelectionItemPattern, UITogglePattern, UIValuePattern,
};
use uiautomation::types::{Point, TreeScope, UIProperty};
use uiautomation::variants::Value;
use uiautomation::{UIAutomation, UIElement};
use windows::core::Interface;
use windows::Win32::System::Com::{CoCreateInstance, CoInitializeEx, CLSCTX_INPROC_SERVER, COINIT_MULTITHREADED};
use windows::Win32::UI::Accessibility::{CUIAutomation, CUIAutomation8, IUIAutomation, IUIAutomation2};
use windows::Win32::UI::HiDpi::{SetProcessDpiAwarenessContext, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2};
use windows::Win32::UI::Input::KeyboardAndMouse::{
    SendInput, INPUT, INPUT_0, INPUT_MOUSE, MOUSEEVENTF_ABSOLUTE, MOUSEEVENTF_HWHEEL, MOUSEEVENTF_LEFTDOWN,
    MOUSEEVENTF_LEFTUP, MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP, MOUSEEVENTF_MOVE, MOUSEEVENTF_RIGHTDOWN,
    MOUSEEVENTF_RIGHTUP, MOUSEEVENTF_VIRTUALDESK, MOUSEEVENTF_WHEEL, MOUSEINPUT, MOUSE_EVENT_FLAGS,
};
use windows::Win32::UI::WindowsAndMessaging::{
    GetForegroundWindow, GetSystemMetrics, SM_CXVIRTUALSCREEN, SM_CYVIRTUALSCREEN, SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN,
};

use crate::roles::map_control_type;

/// An app that stops answering must not hang the driver (UIA's default is 20 s).
const CONNECTION_TIMEOUT: Duration = Duration::from_secs(2);
const TRANSACTION_TIMEOUT: Duration = Duration::from_secs(5);

/// Cached properties younger than this are reused, unless an action ran since.
/// Every selector query re-walks the tree, so this only matters for refs.
const CACHE_TTL: Duration = Duration::from_millis(250);

const CHECKBOX: i32 = 50002;

/// Deeper than any real UI tree; stops a walk up a broken tree.
const MAX_DEPTH: usize = 64;

/// One wheel notch (WHEEL_DELTA in WinUser.h).
const WHEEL_DELTA: i32 = 120;

/// Pause between the pointer moves of a drag.
const DRAG_STEP_DELAY: Duration = Duration::from_millis(15);

/// Every property `info` reads. Fetching them through a cache request costs one
/// cross-process call per parent (for all of its children) instead of about
/// twenty calls per element.
const PROPERTIES: &[UIProperty] = &[
    UIProperty::RuntimeId,
    UIProperty::ControlType,
    UIProperty::LocalizedControlType,
    UIProperty::Name,
    UIProperty::AutomationId,
    UIProperty::ProcessId,
    UIProperty::BoundingRectangle,
    UIProperty::IsOffscreen,
    UIProperty::IsEnabled,
    UIProperty::HasKeyboardFocus,
    UIProperty::IsValuePatternAvailable,
    UIProperty::ValueValue,
    UIProperty::IsTogglePatternAvailable,
    UIProperty::ToggleToggleState,
    UIProperty::IsExpandCollapsePatternAvailable,
    UIProperty::ExpandCollapseExpandCollapseState,
    UIProperty::IsSelectionItemPatternAvailable,
    UIProperty::SelectionItemIsSelected,
];

struct Cached {
    element: UIElement,
    fetched: Instant,
}

pub struct UiaBackend {
    automation: UIAutomation,
    /// Caches PROPERTIES for the children of an element, in the control view.
    children_request: UICacheRequest,
    /// Caches PROPERTIES for one element.
    element_request: UICacheRequest,
    /// Elements seen so far, by runtime id, with their cached properties.
    elements: HashMap<String, Cached>,
    last_action: Instant,
}

// The driver uses its backend from one thread at a time, and COM is initialized
// as multithreaded (MTA), where UIA interfaces are free-threaded.
unsafe impl Send for UiaBackend {}

fn err(e: uiautomation::Error) -> BackendError {
    // UIA_E_ELEMENTNOTAVAILABLE (0x80040201): the element is gone.
    if e.code() == 0x80040201u32 as i32 {
        BackendError::Gone
    } else if e.code() == 0x80131505u32 as i32 {
        // UIA_E_TIMEOUT: the app's UI thread did not answer, for example while it builds a big list.
        BackendError::Other(format!(
            "UI Automation timed out: the app did not answer within {} s; its UI thread may be busy",
            TRANSACTION_TIMEOUT.as_secs()
        ))
    } else if e.to_string().trim().is_empty() {
        BackendError::Other(format!("UI Automation error 0x{:08X}", e.code() as u32))
    } else {
        BackendError::Other(format!("UI Automation: {e}"))
    }
}

fn win_err(context: &str) -> impl Fn(windows::core::Error) -> BackendError + '_ {
    move |e| BackendError::Other(format!("{context}: {e}"))
}

/// `CUIAutomation8` (Windows 8+) supports timeouts; fall back to `CUIAutomation`.
fn create_automation() -> Result<UIAutomation, BackendError> {
    unsafe {
        // S_FALSE (already initialized) is fine; a different apartment is not.
        CoInitializeEx(None, COINIT_MULTITHREADED).ok().map_err(win_err("cannot initialize COM"))?;
        let automation: IUIAutomation = match CoCreateInstance(&CUIAutomation8, None, CLSCTX_INPROC_SERVER) {
            Ok(a) => a,
            Err(_) => CoCreateInstance(&CUIAutomation, None, CLSCTX_INPROC_SERVER)
                .map_err(win_err("cannot start UI Automation"))?,
        };
        if let Ok(a2) = automation.cast::<IUIAutomation2>() {
            let _ = a2.SetConnectionTimeout(CONNECTION_TIMEOUT.as_millis() as u32);
            let _ = a2.SetTransactionTimeout(TRANSACTION_TIMEOUT.as_millis() as u32);
        }
        Ok(UIAutomation::from(automation))
    }
}

fn cache_request(automation: &UIAutomation, scope: TreeScope) -> Result<UICacheRequest, BackendError> {
    let request = automation.create_cache_request().map_err(err)?;
    for p in PROPERTIES {
        request.add_property(*p).map_err(err)?;
    }
    request.set_tree_scope(scope).map_err(err)?;
    request.set_tree_filter(automation.get_control_view_condition().map_err(err)?).map_err(err)?;
    Ok(request)
}

/// A cached property, or `None` when unsupported (UIA's ReservedNotSupportedValue).
fn cached(e: &UIElement, p: UIProperty) -> Option<Value> {
    match e.get_cached_property_value(p).ok()?.get_value().ok()? {
        Value::EMPTY | Value::NULL | Value::VOID | Value::UNKNOWN(_) | Value::ERROR(_) => None,
        v => Some(v),
    }
}

fn cached_bool(e: &UIElement, p: UIProperty) -> Option<bool> {
    match cached(e, p)? {
        Value::BOOL(b) => Some(b),
        _ => None,
    }
}

fn cached_i32(e: &UIElement, p: UIProperty) -> Option<i32> {
    match cached(e, p)? {
        Value::I4(n) | Value::INT(n) => Some(n),
        Value::UI4(n) | Value::UINT(n) => i32::try_from(n).ok(),
        _ => None,
    }
}

fn cached_string(e: &UIElement, p: UIProperty) -> Option<String> {
    match cached(e, p)? {
        Value::STRING(s) => Some(s),
        _ => None,
    }
}

fn runtime_id(e: &UIElement) -> Option<String> {
    match cached(e, UIProperty::RuntimeId)? {
        Value::ArrayI4(ids) if !ids.is_empty() => Some(ids.iter().map(|n| n.to_string()).collect::<Vec<_>>().join(".")),
        _ => None,
    }
}

impl UiaBackend {
    pub fn connect() -> Result<Self, BackendError> {
        // Physical pixels everywhere: UIA bounds and SendInput then agree on every monitor.
        // Fails harmlessly when the process already chose its awareness.
        unsafe {
            let _ = SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
        let automation = create_automation()?;
        let children_request = cache_request(&automation, TreeScope::Children)?;
        let element_request = cache_request(&automation, TreeScope::Element)?;
        Ok(UiaBackend {
            automation,
            children_request,
            element_request,
            elements: HashMap::new(),
            last_action: Instant::now(),
        })
    }

    fn element(&self, node: &NodeId) -> Result<&UIElement, BackendError> {
        self.elements.get(&node.0).map(|c| &c.element).ok_or(BackendError::Gone)
    }

    /// The node's element with fresh cached properties, refetched (one call) when stale.
    fn fresh(&mut self, node: &NodeId) -> Result<UIElement, BackendError> {
        let entry = self.elements.get(&node.0).ok_or(BackendError::Gone)?;
        if entry.fetched > self.last_action && entry.fetched.elapsed() < CACHE_TTL {
            return Ok(entry.element.clone());
        }
        let element = entry.element.build_updated_cache(&self.element_request).map_err(err)?;
        self.elements.insert(node.0.clone(), Cached { element: element.clone(), fetched: Instant::now() });
        Ok(element)
    }

    /// The element and its ancestors in the control view, up to the desktop.
    fn ancestors(&self, element: &UIElement) -> Vec<UIElement> {
        let mut chain = vec![element.clone()];
        let Ok(walker) = self.automation.get_control_view_walker() else {
            return chain;
        };
        while chain.len() < MAX_DEPTH {
            match walker.get_parent(chain.last().expect("never empty")) {
                Ok(p) => chain.push(p),
                Err(_) => break,
            }
        }
        chain
    }

    /// Where pointer input for `node` goes: the centre of its bounds, in physical pixels.
    /// Refuses when the centre is off-screen or another element is on top.
    fn pointer_target(&mut self, node: &NodeId) -> Result<(i32, i32), BackendError> {
        let e = self.fresh(node)?;
        let bounds = e.get_cached_bounding_rectangle().ok().map(|r| Rect {
            x: r.get_left() as f64,
            y: r.get_top() as f64,
            width: (r.get_right() - r.get_left()) as f64,
            height: (r.get_bottom() - r.get_top()) as f64,
        });
        let (x, y) = pantomima_core::pointer::click_point(bounds.as_ref(), &[virtual_screen()])?;
        let (x, y) = (x.floor() as i32, y.floor() as i32);

        use pantomima_core::pointer::{classify_hit, covered, Hit};
        let hit = self.automation.element_from_point(Point::new(x, y)).map_err(err)?;
        let same = |a: &UIElement, b: &UIElement| self.automation.compare_elements(a, b).unwrap_or(false);
        if classify_hit(&self.ancestors(&hit), &self.ancestors(&e), same) == Hit::Covered {
            let kind = hit.get_localized_control_type().unwrap_or_default();
            let what = match hit.get_name().unwrap_or_default() {
                name if name.is_empty() => format!("a {kind}"),
                name => format!("{kind} \"{name}\""),
            };
            return Err(covered(&what));
        }
        Ok((x, y))
    }

    /// Click the centre of an element that has no pattern for it.
    fn pointer_click(&mut self, node: &NodeId) -> Result<ActionResult, BackendError> {
        self.pointer(node, &Pointer::Click { button: MouseButton::Left, count: 1 })
    }

    /// A pointer gesture at the centre of `node`, with real mouse input (SendInput): the
    /// cursor moves.
    fn pointer(&mut self, node: &NodeId, gesture: &Pointer) -> Result<ActionResult, BackendError> {
        let (x, y) = self.pointer_target(node)?;
        let screen = virtual_screen();
        let to = |x: i32, y: i32| move_to(x, y, &screen);
        match gesture {
            Pointer::Click { button, count } => {
                let (down, up) = button_flags(*button);
                // One SendInput call, so no other input comes in between and the clicks are
                // close enough in time and place to count as a double click.
                let mut inputs = vec![to(x, y)];
                for _ in 0..*count {
                    inputs.push(mouse(down, 0, 0, 0));
                    inputs.push(mouse(up, 0, 0, 0));
                }
                send(&inputs)?;
            }
            Pointer::Hover => send(&[to(x, y)])?,
            Pointer::Scroll { dx, dy } => {
                // One event per notch, like a real wheel. WHEEL is positive away from the
                // user (up), HWHEEL positive to the right.
                let mut inputs = vec![to(x, y)];
                let notch = |delta: i32| if delta > 0 { WHEEL_DELTA } else { -WHEEL_DELTA };
                inputs.extend((0..dy.unsigned_abs()).map(|_| mouse(MOUSEEVENTF_WHEEL, 0, 0, -notch(*dy))));
                inputs.extend((0..dx.unsigned_abs()).map(|_| mouse(MOUSEEVENTF_HWHEEL, 0, 0, notch(*dx))));
                send(&inputs)?;
            }
            Pointer::DragTo(target) => {
                let (tx, ty) = self.pointer_target(target)?;
                // Separate calls with pauses: the app must handle the press (and capture the
                // mouse) before the moves, or the release may go to the window under it.
                send(&[to(x, y), mouse(MOUSEEVENTF_LEFTDOWN, 0, 0, 0)])?;
                let path =
                    pantomima_core::pointer::drag_path((f64::from(x), f64::from(y)), (f64::from(tx), f64::from(ty)));
                let moved = path.iter().try_for_each(|(px, py)| {
                    std::thread::sleep(DRAG_STEP_DELAY);
                    send(&[to(px.round() as i32, py.round() as i32)])
                });
                std::thread::sleep(DRAG_STEP_DELAY);
                // Release even when a move failed, so the button is never left down.
                let released = send(&[to(tx, ty), mouse(MOUSEEVENTF_LEFTUP, 0, 0, 0)]);
                moved.and(released)?;
            }
        }
        Ok(ActionResult { route: ActionRoute::ForegroundInput, effect: Effect::Unverifiable })
    }

    /// Children in the control view, with their properties, in one call.
    fn children_of(&mut self, parent: &UIElement) -> Result<Vec<NodeId>, BackendError> {
        let updated = parent.build_updated_cache(&self.children_request).map_err(err)?;
        // A null array (no children) comes back as an error.
        let children = updated.get_cached_children().unwrap_or_default();
        let now = Instant::now();
        let mut out = Vec::with_capacity(children.len());
        for child in children {
            if let Some(id) = runtime_id(&child) {
                self.elements.insert(id.clone(), Cached { element: child, fetched: now });
                out.push(NodeId(id));
            }
        }
        Ok(out)
    }
}

impl Backend for UiaBackend {
    fn name(&self) -> &'static str {
        crate::NAME
    }

    fn roots(&mut self) -> Result<Vec<NodeId>, BackendError> {
        let root = self.automation.get_root_element().map_err(err)?;
        self.children_of(&root)
    }

    fn children(&mut self, node: &NodeId) -> Result<Vec<NodeId>, BackendError> {
        let element = self.element(node)?.clone();
        self.children_of(&element)
    }

    fn info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError> {
        let e = self.fresh(node)?;
        let control_type = cached_i32(&e, UIProperty::ControlType).ok_or(BackendError::Gone)?;
        let role = map_control_type(control_type);
        let has = |p| cached_bool(&e, p).unwrap_or(false);
        let value =
            has(UIProperty::IsValuePatternAvailable).then(|| cached_string(&e, UIProperty::ValueValue)).flatten();
        // ToggleState: 0 off, 1 on, 2 indeterminate.
        let checked = has(UIProperty::IsTogglePatternAvailable)
            .then(|| cached_i32(&e, UIProperty::ToggleToggleState).map(|s| s == 1))
            .flatten();
        // ExpandCollapseState: 0 collapsed, 1 expanded, 2 partially expanded, 3 leaf.
        let expanded = has(UIProperty::IsExpandCollapsePatternAvailable)
            .then(|| cached_i32(&e, UIProperty::ExpandCollapseExpandCollapseState))
            .flatten()
            .and_then(|s| match s {
                3 => None,
                0 => Some(false),
                _ => Some(true),
            });
        let selected = has(UIProperty::IsSelectionItemPatternAvailable) && has(UIProperty::SelectionItemIsSelected);
        let bounds = e.get_cached_bounding_rectangle().ok().map(|r| Rect {
            x: r.get_left() as f64,
            y: r.get_top() as f64,
            width: (r.get_right() - r.get_left()) as f64,
            height: (r.get_bottom() - r.get_top()) as f64,
        });
        Ok(ElementInfo {
            role,
            name: cached_string(&e, UIProperty::Name).unwrap_or_default(),
            value,
            test_id: cached_string(&e, UIProperty::AutomationId).filter(|s| !s.is_empty()),
            native_role: cached_string(&e, UIProperty::LocalizedControlType)
                .filter(|s| !s.is_empty())
                .or_else(|| Some(format!("control type {control_type}"))),
            pid: cached_i32(&e, UIProperty::ProcessId).and_then(|p| u32::try_from(p).ok()).filter(|p| *p != 0),
            states: States {
                visible: !cached_bool(&e, UIProperty::IsOffscreen).unwrap_or(false),
                enabled: cached_bool(&e, UIProperty::IsEnabled).unwrap_or(true),
                focused: has(UIProperty::HasKeyboardFocus),
                checked,
                expanded,
                selected,
            },
            bounds,
        })
    }

    /// The foreground window (GetForegroundWindow), as UI Automation sees it.
    fn focused_window(&mut self) -> Result<Option<NodeId>, BackendError> {
        let hwnd = unsafe { GetForegroundWindow() };
        if hwnd.is_invalid() {
            return Ok(None);
        }
        let element = match self.automation.element_from_handle_build_cache(hwnd.into(), &self.element_request) {
            Ok(e) => e,
            Err(_) => return Ok(None),
        };
        Ok(runtime_id(&element).map(|id| {
            self.elements.insert(id.clone(), Cached { element, fetched: Instant::now() });
            NodeId(id)
        }))
    }

    fn perform(&mut self, node: &NodeId, action: &Action) -> Result<ActionResult, BackendError> {
        let e = self.element(node)?.clone();
        // Whatever we cached before the action may no longer be true.
        self.last_action = Instant::now();
        let semantic = |effect| Ok(ActionResult { route: ActionRoute::Semantic, effect });
        match action {
            Action::Click => {
                // Checkboxes toggle; some (WinForms through the MSAA proxy) also expose
                // Invoke, which gives no way to confirm the result.
                let is_checkbox = cached_i32(&e, UIProperty::ControlType) == Some(CHECKBOX);
                if !is_checkbox {
                    if let Ok(p) = e.get_pattern::<UIInvokePattern>() {
                        p.invoke().map_err(err)?;
                        return semantic(Effect::Unverifiable);
                    }
                }
                if let Ok(p) = e.get_pattern::<UITogglePattern>() {
                    let before = p.get_toggle_state().ok();
                    p.toggle().map_err(err)?;
                    let after = p.get_toggle_state().ok();
                    return semantic(if before.is_some() && before != after {
                        Effect::Confirmed
                    } else {
                        Effect::SuspectedNoop
                    });
                }
                if is_checkbox {
                    if let Ok(p) = e.get_pattern::<UIInvokePattern>() {
                        p.invoke().map_err(err)?;
                        return semantic(Effect::Unverifiable);
                    }
                }
                if let Ok(p) = e.get_pattern::<UISelectionItemPattern>() {
                    p.select().map_err(err)?;
                    return semantic(if p.is_selected().unwrap_or(false) {
                        Effect::Confirmed
                    } else {
                        Effect::Unverifiable
                    });
                }
                if let Ok(p) = e.get_pattern::<UIExpandCollapsePattern>() {
                    p.expand().map_err(err)?;
                    return semantic(Effect::Unverifiable);
                }
                // No pattern: click it with the mouse, like a person would.
                self.pointer_click(node)
            }
            Action::Pointer(gesture) => self.pointer(node, gesture),
            Action::Fill(text) => {
                let p = e
                    .get_pattern::<UIValuePattern>()
                    .map_err(|_| BackendError::Unsupported("this element has no Value pattern".into()))?;
                p.set_value(text).map_err(err)?;
                semantic(match p.get_value() {
                    Ok(now) if &now == text => Effect::Confirmed,
                    Ok(_) => Effect::SuspectedNoop,
                    Err(_) => Effect::Unverifiable,
                })
            }
            Action::Press(key) => {
                // Only when needed: focusing a text field again can select all of
                // its text, and the next key would replace it.
                if !e.has_keyboard_focus().unwrap_or(false) {
                    e.set_focus().map_err(err)?;
                }
                Keyboard::new()
                    .send_keys(&to_send_keys(key))
                    .map_err(|e| BackendError::Other(format!("SendInput: {e}")))?;
                Ok(ActionResult { route: ActionRoute::ForegroundInput, effect: Effect::Unverifiable })
            }
        }
    }
}

/// The bounding box of all monitors, in physical pixels.
fn virtual_screen() -> Rect {
    let metric = |m| unsafe { GetSystemMetrics(m) } as f64;
    Rect {
        x: metric(SM_XVIRTUALSCREEN),
        y: metric(SM_YVIRTUALSCREEN),
        width: metric(SM_CXVIRTUALSCREEN),
        height: metric(SM_CYVIRTUALSCREEN),
    }
}

/// One mouse event. `data` is the wheel delta for wheel events.
fn mouse(flags: MOUSE_EVENT_FLAGS, dx: i32, dy: i32, data: i32) -> INPUT {
    INPUT {
        r#type: INPUT_MOUSE,
        Anonymous: INPUT_0 {
            mi: MOUSEINPUT { dx, dy, mouseData: data as u32, dwFlags: flags, time: 0, dwExtraInfo: 0 },
        },
    }
}

/// Move the mouse to (x, y), in physical pixels on the virtual desktop.
fn move_to(x: i32, y: i32, screen: &Rect) -> INPUT {
    // Absolute virtual-desktop coordinates are normalized to 0..=65535.
    let normalize =
        |v: i32, origin: f64, size: f64| (((v as f64 - origin) * 65535.0) / (size - 1.0).max(1.0)).round() as i32;
    let (dx, dy) = (normalize(x, screen.x, screen.width), normalize(y, screen.y, screen.height));
    mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, dx, dy, 0)
}

fn button_flags(button: MouseButton) -> (MOUSE_EVENT_FLAGS, MOUSE_EVENT_FLAGS) {
    match button {
        MouseButton::Left => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
        MouseButton::Right => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
        MouseButton::Middle => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
    }
}

/// Send `inputs` in one SendInput call, so no other input comes in between.
fn send(inputs: &[INPUT]) -> Result<(), BackendError> {
    let sent = unsafe { SendInput(inputs, std::mem::size_of::<INPUT>() as i32) };
    if sent as usize != inputs.len() {
        return Err(BackendError::Other(format!(
            "SendInput delivered {sent} of {} mouse events; is the desktop locked, or the app elevated?",
            inputs.len()
        )));
    }
    Ok(())
}

/// `Mod+S` -> `{ctrl}s`, `Enter` -> `{enter}`, `Shift+Tab` -> `{shift}{tab}`.
fn to_send_keys(chord: &str) -> String {
    chord
        .split('+')
        .map(|k| match k.to_ascii_lowercase().as_str() {
            "mod" | "control" | "ctrl" => "{ctrl}".to_string(),
            "alt" => "{alt}".to_string(),
            "shift" => "{shift}".to_string(),
            "meta" | "win" => "{win}".to_string(),
            "escape" | "esc" => "{esc}".to_string(),
            "arrowup" => "{up}".to_string(),
            "arrowdown" => "{down}".to_string(),
            "arrowleft" => "{left}".to_string(),
            "arrowright" => "{right}".to_string(),
            k if k.chars().count() == 1 => k.to_string(),
            k => format!("{{{k}}}"),
        })
        .collect()
}

#[cfg(test)]
mod tests {
    use super::to_send_keys;

    #[test]
    fn translates_chords() {
        assert_eq!(to_send_keys("Mod+S"), "{ctrl}s");
        assert_eq!(to_send_keys("Enter"), "{enter}");
        assert_eq!(to_send_keys("Shift+Tab"), "{shift}{tab}");
    }
}
