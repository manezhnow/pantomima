use std::collections::{BTreeSet, HashMap};

use accessibility::{AXAttribute, AXUIElement};
use std::ffi::c_void;

use accessibility_sys::{
    kAXErrorCannotComplete, kAXErrorInvalidUIElement, kAXErrorSuccess, kAXValueTypeAXError, kAXValueTypeCGPoint,
    kAXValueTypeCGSize, pid_t, AXUIElementCopyElementAtPosition, AXUIElementCopyMultipleAttributeValues,
    AXUIElementRef, AXValueGetType, AXValueGetTypeID, AXValueGetValue, AXValueRef,
};
use core_foundation::array::{CFArray, CFArrayRef};
use core_foundation::base::{CFHash, CFRelease, CFType, CFTypeRef, TCFType};
use core_foundation::boolean::CFBoolean;
use core_foundation::dictionary::CFDictionary;
use core_foundation::number::CFNumber;
use core_foundation::string::{CFString, CFStringRef};
use pantomima_core::{Action, Backend, BackendError, MouseButton, NodeId, Pointer};
use pantomima_protocol::{ActionResult, ActionRoute, Effect, ElementInfo, Rect, Role, States};

use crate::roles::map_role;

#[link(name = "ApplicationServices", kind = "framework")]
extern "C" {
    fn AXIsProcessTrusted() -> bool;
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct CGRect {
    origin: Point,
    size: Size,
}

#[link(name = "CoreGraphics", kind = "framework")]
extern "C" {
    fn CGEventCreateKeyboardEvent(source: *const c_void, keycode: u16, key_down: bool) -> *mut c_void;
    fn CGEventSetFlags(event: *mut c_void, flags: u64);
    fn CGEventKeyboardSetUnicodeString(event: *mut c_void, length: std::ffi::c_ulong, text: *const u16);
    fn CGEventPostToPid(pid: pid_t, event: *mut c_void);
    fn CGWindowListCopyWindowInfo(option: u32, relative_to_window: u32) -> CFArrayRef;
    static kCGWindowOwnerPID: CFStringRef;
    static kCGWindowLayer: CFStringRef;
    static kCGWindowNumber: CFStringRef;
    static kCGWindowBounds: CFStringRef;
    fn CGGetActiveDisplayList(max: u32, displays: *mut u32, count: *mut u32) -> i32;
    fn CGDisplayBounds(display: u32) -> CGRect;
    fn CGEventCreateMouseEvent(source: CFTypeRef, kind: u32, location: Point, button: u32) -> CFTypeRef;
    fn CGEventSetIntegerValueField(event: CFTypeRef, field: u32, value: i64);
    fn CGEventPost(tap: u32, event: CFTypeRef);
    fn CGEventCreateScrollWheelEvent2(
        source: CFTypeRef,
        units: u32,
        wheel_count: u32,
        wheel1: i32,
        wheel2: i32,
        wheel3: i32,
    ) -> CFTypeRef;
}

const LIST_ALL: u32 = 0;
const LIST_ON_SCREEN_ONLY: u32 = 1;
const EXCLUDE_DESKTOP_ELEMENTS: u32 = 1 << 4;

// CGEventType, CGMouseButton and CGEventField values.
const LEFT_MOUSE_DOWN: u32 = 1;
const LEFT_MOUSE_UP: u32 = 2;
const RIGHT_MOUSE_DOWN: u32 = 3;
const RIGHT_MOUSE_UP: u32 = 4;
const MOUSE_MOVED: u32 = 5;
const LEFT_MOUSE_DRAGGED: u32 = 6;
const OTHER_MOUSE_DOWN: u32 = 25;
const OTHER_MOUSE_UP: u32 = 26;
const LEFT_BUTTON: u32 = 0;
const RIGHT_BUTTON: u32 = 1;
const CENTER_BUTTON: u32 = 2;
/// kCGHIDEventTap: where events from real devices enter the system.
const HID_EVENT_TAP: u32 = 0;
/// kCGScrollEventUnitLine.
const SCROLL_UNIT_LINE: u32 = 1;

/// How long a synthesized button stays down.
const PRESS_DURATION: std::time::Duration = std::time::Duration::from_millis(30);
/// Pause between the pointer moves of a drag.
const DRAG_STEP_DELAY: std::time::Duration = std::time::Duration::from_millis(15);
const MOUSE_EVENT_CLICK_STATE: u32 = 1;
const MOUSE_EVENT_WINDOW_UNDER_POINTER: u32 = 91;
const MOUSE_EVENT_WINDOW_UNDER_POINTER_THAT_CAN_HANDLE: u32 = 92;

/// Deeper than any real UI tree; stops a walk up a broken tree.
const MAX_DEPTH: usize = 64;

/// Seconds an unresponsive app may take before a call fails.
const MESSAGING_TIMEOUT: f32 = 2.0;

/// Actions that mean "click", in order of preference.
const CLICK_ACTIONS: &[&str] = &["AXPress", "AXPick", "AXConfirm", "AXOpen"];

/// Elements are keyed by CFHash; equal hashes are told apart with CFEqual.
pub struct AxBackend {
    elements: HashMap<u64, Vec<AXUIElement>>,
    /// INFO_ATTRS as a CFArray, built once.
    info_attrs: CFArray<CFString>,
}

/// Attributes `info` reads, fetched together with AXUIElementCopyMultipleAttributeValues.
const INFO_ATTRS: [&str; 13] = [
    "AXRole",
    "AXSubrole",
    "AXValue",
    "AXTitle",
    "AXDescription",
    "AXMinimized",
    "AXIdentifier",
    "AXEnabled",
    "AXFocused",
    "AXExpanded",
    "AXSelected",
    "AXPosition",
    "AXSize",
];
const ROLE: usize = 0;
const SUBROLE: usize = 1;
const VALUE: usize = 2;
const TITLE: usize = 3;
const DESCRIPTION: usize = 4;
const MINIMIZED: usize = 5;
const IDENTIFIER: usize = 6;
const ENABLED: usize = 7;
const FOCUSED: usize = 8;
const EXPANDED: usize = 9;
const SELECTED: usize = 10;
const POSITION: usize = 11;
const SIZE: usize = 12;

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Point {
    x: f64,
    y: f64,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Size {
    width: f64,
    height: f64,
}

/// Values of INFO_ATTRS, in order; `None` where the element has no such attribute.
struct Attrs(Vec<Option<CFType>>);

impl Attrs {
    fn get(&self, i: usize) -> Option<&CFType> {
        self.0.get(i).and_then(Option::as_ref)
    }

    fn string(&self, i: usize) -> Option<String> {
        self.get(i).and_then(|v| v.downcast::<CFString>()).map(|s| s.to_string())
    }

    fn bool(&self, i: usize) -> Option<bool> {
        self.get(i).and_then(|v| v.downcast::<CFBoolean>()).map(bool::from)
    }

    /// An AXValue wrapping a C struct such as CGPoint or CGSize.
    fn ax_value<T: Default>(&self, i: usize, kind: u32) -> Option<T> {
        let v = self.get(i)?;
        if v.type_of() != unsafe { AXValueGetTypeID() } {
            return None;
        }
        let raw = v.as_CFTypeRef() as AXValueRef;
        let mut out = T::default();
        let ok =
            unsafe { AXValueGetType(raw) == kind && AXValueGetValue(raw, kind, &mut out as *mut T as *mut c_void) };
        ok.then_some(out)
    }
}

fn copy_attributes(e: &AXUIElement, names: &CFArray<CFString>) -> Result<Vec<Option<CFType>>, BackendError> {
    let mut out: CFArrayRef = std::ptr::null();
    // Options 0: a missing attribute becomes an AXError value instead of failing the call.
    let code = unsafe {
        AXUIElementCopyMultipleAttributeValues(e.as_concrete_TypeRef(), names.as_concrete_TypeRef(), 0, &mut out)
    };
    if code != kAXErrorSuccess {
        return Err(err(accessibility::Error::Ax(code)));
    }
    if out.is_null() {
        return Err(BackendError::Gone);
    }
    let values: CFArray<CFType> = unsafe { CFArray::wrap_under_create_rule(out) };
    let ax_value_type = unsafe { AXValueGetTypeID() };
    Ok(values
        .iter()
        .map(|v| {
            let v: CFType = v.clone();
            let is_error = v.type_of() == ax_value_type
                && unsafe { AXValueGetType(v.as_CFTypeRef() as AXValueRef) } == kAXValueTypeAXError;
            (!is_error).then_some(v)
        })
        .collect())
}

// The driver uses its backend from one thread at a time; AX calls are thread-safe.
unsafe impl Send for AxBackend {}

fn err(e: accessibility::Error) -> BackendError {
    match e {
        accessibility::Error::Ax(code) if code == kAXErrorInvalidUIElement || code == kAXErrorCannotComplete => {
            BackendError::Gone
        }
        other => BackendError::Other(format!("AX: {other}")),
    }
}

impl AxBackend {
    pub fn connect() -> Result<Self, BackendError> {
        if !unsafe { AXIsProcessTrusted() } {
            return Err(BackendError::Unsupported(
                "this process is not trusted for Accessibility; allow your terminal (or the app running \
                 pantomima-driver) in System Settings > Privacy & Security > Accessibility"
                    .into(),
            ));
        }
        let names: Vec<CFString> = INFO_ATTRS.iter().map(|n| CFString::from_static_string(n)).collect();
        Ok(AxBackend { elements: HashMap::new(), info_attrs: CFArray::from_CFTypes(&names) })
    }

    fn remember(&mut self, element: AXUIElement) -> NodeId {
        let _ = element.set_messaging_timeout(MESSAGING_TIMEOUT);
        let hash = unsafe { CFHash(element.as_CFTypeRef()) } as u64;
        let bucket = self.elements.entry(hash).or_default();
        let index = match bucket.iter().position(|e| *e == element) {
            Some(i) => i,
            None => {
                bucket.push(element);
                bucket.len() - 1
            }
        };
        NodeId(format!("{hash}#{index}"))
    }

    fn element(&self, node: &NodeId) -> Result<&AXUIElement, BackendError> {
        let (hash, index) = node.0.split_once('#').ok_or(BackendError::Gone)?;
        let hash: u64 = hash.parse().map_err(|_| BackendError::Gone)?;
        let index: usize = index.parse().map_err(|_| BackendError::Gone)?;
        self.elements.get(&hash).and_then(|b| b.get(index)).ok_or(BackendError::Gone)
    }

    /// Process ids that own at least one normal-layer window.
    fn window_owner_pids() -> BTreeSet<pid_t> {
        let mut pids = BTreeSet::new();
        let raw = unsafe { CGWindowListCopyWindowInfo(LIST_ALL | EXCLUDE_DESKTOP_ELEMENTS, 0) };
        if raw.is_null() {
            return pids;
        }
        let windows: CFArray<CFDictionary<CFString, CFType>> = unsafe { CFArray::wrap_under_create_rule(raw) };
        let (pid_key, layer_key) = unsafe {
            (CFString::wrap_under_get_rule(kCGWindowOwnerPID), CFString::wrap_under_get_rule(kCGWindowLayer))
        };
        for w in windows.iter() {
            let number = |key: &CFString| w.find(key).and_then(|v| v.downcast::<CFNumber>()).and_then(|n| n.to_i64());
            if number(&layer_key) == Some(0) {
                if let Some(pid) = number(&pid_key) {
                    pids.insert(pid as pid_t);
                }
            }
        }
        pids
    }
}

impl AxBackend {
    /// Where pointer input for `e` goes: the centre of its bounds, and the app that owns it.
    /// Refuses when the centre is off-screen or another element of the app is on top.
    fn pointer_target(&mut self, node: &NodeId, e: &AXUIElement) -> Result<((f64, f64), pid_t), BackendError> {
        let info = self.info(node)?;
        let (x, y) = pantomima_core::pointer::click_point(info.bounds.as_ref(), &displays())?;
        let pid = element_pid(e).ok_or(BackendError::Gone)? as pid_t;

        use pantomima_core::pointer::{classify_hit, covered, Hit};
        let app = AXUIElement::application(pid);
        let _ = app.set_messaging_timeout(MESSAGING_TIMEOUT);
        let mut hit: AXUIElementRef = std::ptr::null_mut();
        let code = unsafe { AXUIElementCopyElementAtPosition(app.as_concrete_TypeRef(), x as f32, y as f32, &mut hit) };
        if code != kAXErrorSuccess || hit.is_null() {
            return Err(covered("nothing of this app (no window of it is at that point)"));
        }
        let hit = unsafe { AXUIElement::wrap_under_create_rule(hit) };
        if classify_hit(&ancestors(&hit), &ancestors(e), |a, b| a == b) == Hit::Covered {
            let attr = |name: &'static str| {
                hit.attribute(&AXAttribute::new(&CFString::from_static_string(name)))
                    .ok()
                    .and_then(|v| v.downcast::<CFString>())
                    .map(|s| s.to_string())
                    .filter(|s| !s.is_empty())
            };
            let role = attr("AXRole").unwrap_or_else(|| "an element".into());
            let what = match attr("AXTitle").or_else(|| attr("AXDescription")) {
                Some(name) => format!("{role} \"{name}\""),
                None => role,
            };
            return Err(covered(&what));
        }
        Ok(((x, y), pid))
    }

    /// Click the centre of an element that has no press action.
    fn pointer_click(&mut self, node: &NodeId, e: &AXUIElement) -> Result<ActionResult, BackendError> {
        self.pointer(node, e, &Pointer::Click { button: MouseButton::Left, count: 1 })
    }

    /// A pointer gesture at the centre of `e`.
    ///
    /// Clicks and drags are mouse events posted straight to the element's app
    /// (CGEventPostToPid): the cursor does not move. Hover and the wheel need the real
    /// cursor (AppKit tracks hovering from where the cursor is, and sends wheel events to
    /// the view under it), so they are posted to the HID system and the cursor moves. If
    /// the app is not frontmost or the window not main, they are raised first, and the
    /// route is foreground.
    fn pointer(&mut self, node: &NodeId, e: &AXUIElement, gesture: &Pointer) -> Result<ActionResult, BackendError> {
        let (at, pid) = self.pointer_target(node, e)?;
        let to = match gesture {
            Pointer::DragTo(target) => {
                let te = self.element(target)?.clone();
                Some(self.pointer_target(target, &te)?)
            }
            _ => None,
        };
        // A window that is not key swallows the first click to become key, so bring the
        // app and the element's window forward first when they are not already.
        let raised = raise(&AXUIElement::application(pid), e);
        let to_app = Sink::App(pid, window_number_at(pid, at.0, at.1));
        let mut route = if raised { ActionRoute::ForegroundInput } else { ActionRoute::BackgroundInput };
        match gesture {
            Pointer::Click { button, count } => {
                let (down, up, b) = button_events(*button);
                post_mouse(to_app, MOUSE_MOVED, at, LEFT_BUTTON, 0)?;
                for n in 1..=i64::from(*count) {
                    post_mouse(to_app, down, at, b, n)?;
                    // Some controls track the press and ignore a release in the same instant.
                    std::thread::sleep(PRESS_DURATION);
                    post_mouse(to_app, up, at, b, n)?;
                }
            }
            Pointer::Hover => {
                post_mouse(Sink::Hid, MOUSE_MOVED, at, LEFT_BUTTON, 0)?;
                route = ActionRoute::ForegroundInput;
            }
            Pointer::Scroll { dx, dy } => {
                post_mouse(Sink::Hid, MOUSE_MOVED, at, LEFT_BUTTON, 0)?;
                // Line units: wheel 1 is positive up, wheel 2 positive left. One event per notch.
                let notch = |d: i32| if d > 0 { -1 } else { 1 };
                let steps = (0..dy.unsigned_abs())
                    .map(|_| (notch(*dy), 0))
                    .chain((0..dx.unsigned_abs()).map(|_| (0, notch(*dx))));
                for (vertical, horizontal) in steps {
                    post_scroll(vertical, horizontal)?;
                }
                route = ActionRoute::ForegroundInput;
            }
            Pointer::DragTo(_) => {
                let (end, target_pid) = to.expect("resolved above");
                // Posted events reach one app; a drop on another app needs the real cursor.
                let sink = if target_pid == pid { to_app } else { Sink::Hid };
                if sink == Sink::Hid {
                    route = ActionRoute::ForegroundInput;
                }
                post_mouse(sink, MOUSE_MOVED, at, LEFT_BUTTON, 0)?;
                post_mouse(sink, LEFT_MOUSE_DOWN, at, LEFT_BUTTON, 1)?;
                let moved = pantomima_core::pointer::drag_path(at, end).into_iter().try_for_each(|p| {
                    std::thread::sleep(DRAG_STEP_DELAY);
                    post_mouse(sink, LEFT_MOUSE_DRAGGED, p, LEFT_BUTTON, 1)
                });
                std::thread::sleep(DRAG_STEP_DELAY);
                // Release even when a move failed, so the button is never left down.
                let released = post_mouse(sink, LEFT_MOUSE_UP, end, LEFT_BUTTON, 1);
                moved.and(released)?;
            }
        }
        Ok(ActionResult { route, effect: Effect::Unverifiable })
    }
}

/// Where a synthesized event goes.
#[derive(Clone, Copy, PartialEq, Eq)]
enum Sink {
    /// Straight to one app, for the window with this window-server number when known.
    App(pid_t, Option<i64>),
    /// Into the HID event stream, like a real mouse: the cursor moves.
    Hid,
}

/// Down and up event types, and the CGMouseButton, for `button`.
fn button_events(button: MouseButton) -> (u32, u32, u32) {
    match button {
        MouseButton::Left => (LEFT_MOUSE_DOWN, LEFT_MOUSE_UP, LEFT_BUTTON),
        MouseButton::Right => (RIGHT_MOUSE_DOWN, RIGHT_MOUSE_UP, RIGHT_BUTTON),
        MouseButton::Middle => (OTHER_MOUSE_DOWN, OTHER_MOUSE_UP, CENTER_BUTTON),
    }
}

/// Post one mouse event of `kind` at `at`. `click_state` is the click count (1, then 2 for
/// the second click of a double click), 0 for moves.
fn post_mouse(sink: Sink, kind: u32, at: (f64, f64), button: u32, click_state: i64) -> Result<(), BackendError> {
    let event = unsafe { CGEventCreateMouseEvent(std::ptr::null(), kind, Point { x: at.0, y: at.1 }, button) };
    if event.is_null() {
        return Err(BackendError::Other("cannot create a mouse event".into()));
    }
    unsafe {
        if click_state > 0 {
            CGEventSetIntegerValueField(event, MOUSE_EVENT_CLICK_STATE, click_state);
        }
        match sink {
            Sink::App(pid, window) => {
                if let Some(w) = window {
                    // AppKit picks the target window from these fields for events posted to a pid.
                    CGEventSetIntegerValueField(event, MOUSE_EVENT_WINDOW_UNDER_POINTER, w);
                    CGEventSetIntegerValueField(event, MOUSE_EVENT_WINDOW_UNDER_POINTER_THAT_CAN_HANDLE, w);
                }
                CGEventPostToPid(pid, event as *mut c_void);
            }
            Sink::Hid => CGEventPost(HID_EVENT_TAP, event),
        }
        CFRelease(event);
    }
    Ok(())
}

/// Turn the wheel by one line, where the cursor is.
fn post_scroll(vertical: i32, horizontal: i32) -> Result<(), BackendError> {
    let event =
        unsafe { CGEventCreateScrollWheelEvent2(std::ptr::null(), SCROLL_UNIT_LINE, 2, vertical, horizontal, 0) };
    if event.is_null() {
        return Err(BackendError::Other("cannot create a scroll wheel event".into()));
    }
    unsafe {
        CGEventPost(HID_EVENT_TAP, event);
        CFRelease(event);
    }
    Ok(())
}

/// Make `app` frontmost and the window holding `e` its main window, unless they already
/// are, and wait (up to a second) until they are. Returns whether anything had to change.
fn raise(app: &AXUIElement, e: &AXUIElement) -> bool {
    let window = e.attribute(&AXAttribute::window()).ok();
    let is = |el: &AXUIElement, attr: AXAttribute<CFBoolean>| el.attribute(&attr).map(bool::from).unwrap_or(true);
    let ready = || is(app, AXAttribute::frontmost()) && window.as_ref().is_none_or(|w| is(w, AXAttribute::main()));
    if ready() {
        return false;
    }
    let _ = app.set_attribute(&AXAttribute::frontmost(), CFBoolean::true_value());
    if let Some(w) = &window {
        let _ = w.set_attribute(&AXAttribute::main(), CFBoolean::true_value());
        let _ = w.perform_action(&CFString::from_static_string("AXRaise"));
    }
    let deadline = std::time::Instant::now() + std::time::Duration::from_secs(1);
    while !ready() && std::time::Instant::now() < deadline {
        std::thread::sleep(std::time::Duration::from_millis(20));
    }
    true
}

/// The element and its ancestors, up to its application.
fn ancestors(e: &AXUIElement) -> Vec<AXUIElement> {
    let mut chain = vec![e.clone()];
    while chain.len() < MAX_DEPTH {
        match chain.last().expect("never empty").attribute(&AXAttribute::parent()) {
            Ok(p) => chain.push(p),
            Err(_) => break,
        }
    }
    chain
}

/// Bounds of every active display, in the global top-left-origin coordinates AX uses.
fn displays() -> Vec<Rect> {
    let mut ids = [0u32; 16];
    let mut count = 0u32;
    if unsafe { CGGetActiveDisplayList(ids.len() as u32, ids.as_mut_ptr(), &mut count) } != 0 {
        return Vec::new();
    }
    ids[..count as usize]
        .iter()
        .map(|id| {
            let r = unsafe { CGDisplayBounds(*id) };
            Rect { x: r.origin.x, y: r.origin.y, width: r.size.width, height: r.size.height }
        })
        .collect()
}

/// The window server's number for the frontmost normal window of `pid` under (x, y).
fn window_number_at(pid: pid_t, x: f64, y: f64) -> Option<i64> {
    let raw = unsafe { CGWindowListCopyWindowInfo(LIST_ON_SCREEN_ONLY | EXCLUDE_DESKTOP_ELEMENTS, 0) };
    if raw.is_null() {
        return None;
    }
    // Front to back, so the first match is the one on top.
    let windows: CFArray<CFDictionary<CFString, CFType>> = unsafe { CFArray::wrap_under_create_rule(raw) };
    let key = |k: CFStringRef| unsafe { CFString::wrap_under_get_rule(k) };
    let (pid_key, layer_key, number_key, bounds_key) =
        unsafe { (key(kCGWindowOwnerPID), key(kCGWindowLayer), key(kCGWindowNumber), key(kCGWindowBounds)) };
    let number = |d: &CFDictionary<CFString, CFType>, k: &CFString| {
        d.find(k).and_then(|v| v.downcast::<CFNumber>()).and_then(|n| n.to_f64())
    };
    windows.iter().find_map(|w| {
        if number(&w, &pid_key) != Some(pid as f64) || number(&w, &layer_key) != Some(0.0) {
            return None;
        }
        let b = w.find(&bounds_key)?.downcast::<CFDictionary>()?;
        let b: CFDictionary<CFString, CFType> = unsafe { CFDictionary::wrap_under_get_rule(b.as_concrete_TypeRef()) };
        let get = |k: &'static str| number(&b, &CFString::from_static_string(k));
        let (wx, wy, ww, wh) = (get("X")?, get("Y")?, get("Width")?, get("Height")?);
        (x >= wx && y >= wy && x < wx + ww && y < wy + wh).then(|| number(&w, &number_key).map(|n| n as i64))?
    })
}

impl Backend for AxBackend {
    fn name(&self) -> &'static str {
        crate::NAME
    }

    fn roots(&mut self) -> Result<Vec<NodeId>, BackendError> {
        let mut out = Vec::new();
        for pid in Self::window_owner_pids() {
            let app = AXUIElement::application(pid);
            let _ = app.set_messaging_timeout(MESSAGING_TIMEOUT);
            if let Ok(windows) = app.attribute(&AXAttribute::windows()) {
                for w in windows.iter() {
                    out.push(self.remember(w.clone()));
                }
            }
        }
        Ok(out)
    }

    fn children(&mut self, node: &NodeId) -> Result<Vec<NodeId>, BackendError> {
        let kids = match self.element(node)?.attribute(&AXAttribute::children()) {
            Ok(k) => k,
            // No AXChildren attribute is a leaf, not an error.
            Err(accessibility::Error::Ax(_)) => return Ok(Vec::new()),
            Err(e) => return Err(err(e)),
        };
        let kids: Vec<AXUIElement> = kids.iter().map(|k| k.clone()).collect();
        Ok(kids.into_iter().map(|k| self.remember(k)).collect())
    }

    fn info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError> {
        let e = self.element(node)?;
        // One round trip to the app for everything below, instead of one per attribute.
        let attrs = Attrs(copy_attributes(e, &self.info_attrs)?);
        let ax_role = attrs.string(ROLE).ok_or(BackendError::Gone)?;
        let subrole = attrs.string(SUBROLE);
        let role = map_role(&ax_role, subrole.as_deref());

        let value_string = attrs.string(VALUE);
        let value_number = attrs.get(VALUE).and_then(|v| v.downcast::<CFNumber>()).and_then(|n| n.to_i64());

        let title = attrs.string(TITLE).filter(|s| !s.is_empty());
        let description = attrs.string(DESCRIPTION).filter(|s| !s.is_empty());
        let name = title
            .or(description)
            .or_else(|| if role == Role::Text { value_string.clone() } else { None })
            .unwrap_or_default();

        let checked = matches!(role, Role::Checkbox | Role::Radio).then(|| value_number == Some(1));
        let value = if role == Role::Textbox || role == Role::Combobox { value_string } else { None };
        let visible = role != Role::Window || !attrs.bool(MINIMIZED).unwrap_or(false);
        let bounds = match (
            attrs.ax_value::<Point>(POSITION, kAXValueTypeCGPoint),
            attrs.ax_value::<Size>(SIZE, kAXValueTypeCGSize),
        ) {
            (Some(p), Some(s)) => Some(Rect { x: p.x, y: p.y, width: s.width, height: s.height }),
            _ => None,
        };

        Ok(ElementInfo {
            role,
            name,
            value,
            test_id: attrs.string(IDENTIFIER).filter(|s| !s.is_empty()),
            native_role: Some(match &subrole {
                Some(s) => format!("{ax_role}/{s}"),
                None => ax_role.clone(),
            }),
            pid: element_pid(e),
            states: States {
                visible,
                enabled: attrs.bool(ENABLED).unwrap_or(true),
                focused: attrs.bool(FOCUSED).unwrap_or(false),
                checked,
                expanded: attrs.bool(EXPANDED),
                selected: attrs.bool(SELECTED).unwrap_or(false),
            },
            bounds,
        })
    }

    /// The focused application's AXFocusedWindow, asked of the system-wide element.
    fn focused_window(&mut self) -> Result<Option<NodeId>, BackendError> {
        let system = AXUIElement::system_wide();
        let _ = system.set_messaging_timeout(MESSAGING_TIMEOUT);
        let focused_app = AXAttribute::new(&CFString::from_static_string("AXFocusedApplication"));
        let Some(app) = system.attribute(&focused_app).ok().and_then(|v| v.downcast::<AXUIElement>()) else {
            return Ok(None);
        };
        let _ = app.set_messaging_timeout(MESSAGING_TIMEOUT);
        Ok(app.attribute(&AXAttribute::focused_window()).ok().map(|w| self.remember(w)))
    }

    fn perform(&mut self, node: &NodeId, action: &Action) -> Result<ActionResult, BackendError> {
        let e = self.element(node)?.clone();
        match action {
            Action::Click => {
                let names: Vec<String> = e.action_names().map_err(err)?.iter().map(|n| n.to_string()).collect();
                let Some(chosen) = CLICK_ACTIONS.iter().find(|a| names.iter().any(|n| n == *a)) else {
                    return self.pointer_click(node, &e);
                };
                e.perform_action(&CFString::from_static_string(chosen)).map_err(err)?;
                Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::Unverifiable })
            }
            Action::Pointer(gesture) => self.pointer(node, &e, gesture),
            Action::Fill(text) => {
                let value = AXAttribute::value();
                if !e.is_settable(&value).unwrap_or(false) {
                    return Err(BackendError::Unsupported("this element's AXValue is not settable".into()));
                }
                e.set_attribute(&value, CFString::new(text).as_CFType()).map_err(err)?;
                let now = e.attribute(&value).ok().and_then(|v| v.downcast::<CFString>()).map(|s| s.to_string());
                let effect = match now {
                    Some(now) if &now == text => Effect::Confirmed,
                    Some(_) => Effect::SuspectedNoop,
                    None => Effect::Unverifiable,
                };
                Ok(ActionResult { route: ActionRoute::Semantic, effect })
            }
            Action::Press(chord) => {
                let key = crate::keys::parse_chord(chord).map_err(BackendError::Unsupported)?;
                let pid = element_pid(&e)
                    .ok_or_else(|| BackendError::Other("cannot tell which app owns this element".into()))?;
                // Only when needed: focusing a text field again selects all of its text.
                let focused = AXAttribute::new(&CFString::from_static_string("AXFocused"));
                let has_focus = e.attribute(&focused).ok().and_then(|v| v.downcast::<CFBoolean>()).map(bool::from);
                if has_focus != Some(true) {
                    let _ = e.set_attribute(&focused, CFBoolean::true_value().as_CFType());
                }
                post_key(pid as pid_t, &key)?;
                Ok(ActionResult { route: ActionRoute::BackgroundInput, effect: Effect::Unverifiable })
            }
        }
    }
}

fn element_pid(e: &AXUIElement) -> Option<u32> {
    let mut pid: pid_t = 0;
    let status = unsafe { accessibility_sys::AXUIElementGetPid(e.as_concrete_TypeRef(), &mut pid) };
    (status == 0 && pid > 0).then_some(pid as u32)
}

/// Key down and key up, posted to one process: no other app sees them, and the
/// target app does not have to be frontmost.
fn post_key(pid: pid_t, key: &crate::keys::Key) -> Result<(), BackendError> {
    let text: Vec<u16> = key.text.as_deref().unwrap_or("").encode_utf16().collect();
    for down in [true, false] {
        let event = unsafe { CGEventCreateKeyboardEvent(std::ptr::null(), key.code, down) };
        if event.is_null() {
            return Err(BackendError::Other("CGEventCreateKeyboardEvent failed".into()));
        }
        unsafe {
            CGEventSetFlags(event, key.flags);
            if !text.is_empty() {
                CGEventKeyboardSetUnicodeString(event, text.len() as std::ffi::c_ulong, text.as_ptr());
            }
            CGEventPostToPid(pid, event);
            core_foundation::base::CFRelease(event as core_foundation::base::CFTypeRef);
        }
    }
    Ok(())
}
