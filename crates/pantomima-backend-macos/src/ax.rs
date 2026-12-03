use std::collections::{BTreeSet, HashMap};
use std::time::{Duration, Instant};

use accessibility::{AXAttribute, AXUIElement};
use std::ffi::c_void;

use accessibility_sys::{
    kAXErrorCannotComplete, kAXErrorIllegalArgument, kAXErrorInvalidUIElement, kAXErrorSuccess, kAXValueTypeAXError,
    kAXValueTypeCGPoint, kAXValueTypeCGSize, pid_t, AXUIElementCopyElementAtPosition,
    AXUIElementCopyMultipleAttributeValues, AXUIElementRef, AXValueGetType, AXValueGetTypeID, AXValueGetValue,
    AXValueRef,
};
use core_foundation::array::{CFArray, CFArrayRef};
use core_foundation::base::{CFHash, CFRelease, CFType, CFTypeRef, TCFType};
use core_foundation::boolean::CFBoolean;
use core_foundation::dictionary::CFDictionary;
use core_foundation::number::CFNumber;
use core_foundation::string::{CFString, CFStringRef};
use pantomima_core::{
    Action, Backend, BackendError, CaptureKind, Image, ModKey, MouseButton, NodeId, Pointer, TreeNode, UserEvent,
};
use pantomima_protocol::{ActionResult, ActionRoute, Effect, ElementInfo, Rect, Role, States};

use crate::roles::map_role;

#[link(name = "ApplicationServices", kind = "framework")]
extern "C" {
    fn AXIsProcessTrusted() -> bool;
    /// Private but long-stable: the CGWindowID behind an AX window.
    fn _AXUIElementGetWindow(element: accessibility_sys::AXUIElementRef, window_id: *mut u32) -> i32;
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
    fn CGGetActiveDisplayList(max: u32, displays: *mut u32, count: *mut u32) -> i32;
    fn CGDisplayBounds(display: u32) -> CGRect;
    fn CGEventCreateMouseEvent(source: CFTypeRef, kind: u32, location: Point, button: u32) -> CFTypeRef;
    fn CGEventSetIntegerValueField(event: CFTypeRef, field: u32, value: i64);
    fn CGEventPost(tap: u32, event: CFTypeRef);
    fn CGEventSetLocation(event: CFTypeRef, location: Point);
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
/// How long the window server gets to move the cursor before the next event.
const MOVE_SETTLE: std::time::Duration = std::time::Duration::from_millis(50);
/// Pause between wheel notches, so each reaches the app as its own event.
const WHEEL_NOTCH_DELAY: std::time::Duration = std::time::Duration::from_millis(50);
/// Pause between the pointer moves of a drag.
const DRAG_STEP_DELAY: std::time::Duration = std::time::Duration::from_millis(15);
const MOUSE_EVENT_CLICK_STATE: u32 = 1;

/// Deeper than any real UI tree; stops a walk up a broken tree.
const MAX_DEPTH: usize = 64;

/// Seconds an unresponsive app may take before a call fails.
const MESSAGING_TIMEOUT: f32 = 2.0;

/// How long to wait for a selection, value or menu to change after an action.
/// How long an app that did not answer is not asked again (experiment E2).
const BUSY_BACKOFF: Duration = Duration::from_millis(1000);
const SETTLE_TIMEOUT: Duration = Duration::from_millis(2000);

/// Actions that mean "click", in order of preference.
const CLICK_ACTIONS: &[&str] = &["AXPress", "AXPick", "AXConfirm", "AXOpen"];

/// Elements are keyed by CFHash; equal hashes are told apart with CFEqual.
pub struct AxBackend {
    elements: HashMap<u64, Vec<AXUIElement>>,
    /// INFO_ATTRS as a CFArray, built once.
    info_attrs: CFArray<CFString>,
    /// `INFO_ATTRS` plus `AXChildren`, for subtree reads.
    tree_attrs: CFArray<CFString>,
    recorder: Option<crate::record::Recorder>,
    recorded: crate::record::Shared,
    /// The app (pid) of each top-level window the last `roots` saw: its children end with the
    /// app's menu bar.
    window_apps: HashMap<NodeId, pid_t>,
    /// Each app's windows as the last `roots` that got an answer saw them. An app that does
    /// not answer in time (kAXErrorCannotComplete) keeps these, so a busy app reads as busy,
    /// not as gone (experiment E2).
    last_windows: HashMap<pid_t, Vec<AXUIElement>>,
    /// The last info each top-level window answered with, for the same reason.
    last_window_info: HashMap<NodeId, ElementInfo>,
    /// Apps that did not answer in time, and until when they are not asked again: one hung app
    /// would otherwise cost every read of the desktop a messaging timeout per element.
    busy_until: HashMap<pid_t, std::time::Instant>,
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
/// Only in `tree_attrs`, after the others.
const CHILDREN: usize = 13;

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

    /// An array of elements, such as `AXChildren`; empty when missing.
    fn elements(&self, i: usize) -> Vec<AXUIElement> {
        let Some(array) = self.get(i).and_then(|v| v.downcast::<CFArray>()) else {
            return Vec::new();
        };
        let element_type = unsafe { accessibility_sys::AXUIElementGetTypeID() };
        array
            .iter()
            .filter(|p| !p.is_null() && unsafe { core_foundation::base::CFGetTypeID(**p) } == element_type)
            .map(|p| unsafe { AXUIElement::wrap_under_get_rule(*p as AXUIElementRef) })
            .collect()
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
    copy_attributes_or_busy(e, names).map_err(|(e, _)| e)
}

/// [`copy_attributes`], also saying whether the app did not answer in time
/// (kAXErrorCannotComplete), which `err` folds into `Gone`.
fn copy_attributes_or_busy(
    e: &AXUIElement,
    names: &CFArray<CFString>,
) -> Result<Vec<Option<CFType>>, (BackendError, bool)> {
    let mut out: CFArrayRef = std::ptr::null();
    // Options 0: a missing attribute becomes an AXError value instead of failing the call.
    let code = unsafe {
        AXUIElementCopyMultipleAttributeValues(e.as_concrete_TypeRef(), names.as_concrete_TypeRef(), 0, &mut out)
    };
    // An element of a menu that is closing answers kAXErrorIllegalArgument: it is gone,
    // and a walk over the desktop goes on without it.
    if code == kAXErrorIllegalArgument {
        return Err((BackendError::Gone, false));
    }
    if code != kAXErrorSuccess {
        return Err((err(accessibility::Error::Ax(code)), code == kAXErrorCannotComplete));
    }
    if out.is_null() {
        return Err((BackendError::Gone, false));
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
        let mut names: Vec<CFString> = INFO_ATTRS.iter().map(|n| CFString::from_static_string(n)).collect();
        let info_attrs = CFArray::from_CFTypes(&names);
        names.push(CFString::from_static_string("AXChildren"));
        Ok(AxBackend {
            elements: HashMap::new(),
            info_attrs,
            tree_attrs: CFArray::from_CFTypes(&names),
            recorder: None,
            recorded: Default::default(),
            window_apps: HashMap::new(),
            last_windows: HashMap::new(),
            last_window_info: HashMap::new(),
            busy_until: HashMap::new(),
        })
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

    /// The app's menu bar, for a top-level window that the last `roots` saw (see `children`).
    fn menu_bar_for(&mut self, node: &NodeId) -> Option<NodeId> {
        let pid = self.window_apps.get(node).copied()?;
        let app = AXUIElement::application(pid);
        let _ = app.set_messaging_timeout(MESSAGING_TIMEOUT);
        let menu_bar = AXAttribute::new(&CFString::from_static_string("AXMenuBar"));
        let bar = app.attribute(&menu_bar).ok().and_then(|v| v.downcast::<AXUIElement>())?;
        Some(self.remember(bar))
    }

    fn element(&self, node: &NodeId) -> Result<&AXUIElement, BackendError> {
        let (hash, index) = node.0.split_once('#').ok_or(BackendError::Gone)?;
        let hash: u64 = hash.parse().map_err(|_| BackendError::Gone)?;
        let index: usize = index.parse().map_err(|_| BackendError::Gone)?;
        self.elements.get(&hash).and_then(|b| b.get(index)).ok_or(BackendError::Gone)
    }

    /// Process ids that own at least one normal-layer window.
    pub(crate) fn window_owner_pids() -> BTreeSet<pid_t> {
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
    /// Where pointer input for `e` goes: the centre of its bounds. Raises the app and the
    /// element's window first when they are not frontmost, then refuses when the centre is
    /// off-screen or another element, of any app, is on top.
    fn pointer_target(&mut self, node: &NodeId, e: &AXUIElement) -> Result<(f64, f64), BackendError> {
        let info = self.info(node)?;
        let (x, y) = pantomima_core::pointer::click_point(info.bounds.as_ref(), &displays())?;
        let pid = element_pid(e).ok_or(BackendError::Gone)? as pid_t;

        // A window that is not key swallows the first click to become key. Raise before the
        // hit test, so it sees the window order the click will meet.
        let app = AXUIElement::application(pid);
        let _ = app.set_messaging_timeout(MESSAGING_TIMEOUT);
        raise(&app, e);

        use pantomima_core::pointer::{classify_hit, covered, Hit};
        let system = AXUIElement::system_wide();
        let _ = system.set_messaging_timeout(MESSAGING_TIMEOUT);
        let mut hit: AXUIElementRef = std::ptr::null_mut();
        let code =
            unsafe { AXUIElementCopyElementAtPosition(system.as_concrete_TypeRef(), x as f32, y as f32, &mut hit) };
        if code != kAXErrorSuccess || hit.is_null() {
            return Err(covered("something the Accessibility API cannot see"));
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
        Ok((x, y))
    }

    /// Click the centre of an element that has no press action.
    fn pointer_click(&mut self, node: &NodeId, e: &AXUIElement) -> Result<ActionResult, BackendError> {
        self.pointer(node, e, &Pointer::Click { button: MouseButton::Left, count: 1 })
    }

    /// A pointer gesture at the centre of `e`, as events posted to the HID system
    /// (`CGEventPost`), like a real mouse: the cursor moves. The app and the element's
    /// window are raised first (in `pointer_target`), so the events land on them.
    ///
    /// Events posted to the app's process (`CGEventPostToPid`) would leave the cursor alone,
    /// but AppKit does not act on posted mouse events reliably, so they are not used.
    fn pointer(&mut self, node: &NodeId, e: &AXUIElement, gesture: &Pointer) -> Result<ActionResult, BackendError> {
        let at = self.pointer_target(node, e)?;
        let end = match gesture {
            Pointer::DragTo(target) => {
                let te = self.element(target)?.clone();
                Some(self.pointer_target(target, &te)?)
            }
            _ => None,
        };
        post_mouse(MOUSE_MOVED, at, LEFT_BUTTON, 0)?;
        // Let the window server move the cursor before events that depend on where it is.
        std::thread::sleep(MOVE_SETTLE);
        match gesture {
            Pointer::Click { button, count } => {
                let (down, up, b) = button_events(*button);
                for n in 1..=i64::from(*count) {
                    post_mouse(down, at, b, n)?;
                    // Some controls track the press and ignore a release in the same instant.
                    std::thread::sleep(PRESS_DURATION);
                    post_mouse(up, at, b, n)?;
                }
            }
            Pointer::Hover => {}
            Pointer::Scroll { dx, dy } => {
                // Line units: wheel 1 is positive up, wheel 2 positive left. One event per notch.
                let notch = |d: i32| if d > 0 { -1 } else { 1 };
                let steps = (0..dy.unsigned_abs())
                    .map(|_| (notch(*dy), 0))
                    .chain((0..dx.unsigned_abs()).map(|_| (0, notch(*dx))));
                for (vertical, horizontal) in steps {
                    post_scroll(at, vertical, horizontal)?;
                    // The window server merges wheel events that arrive together into one.
                    std::thread::sleep(WHEEL_NOTCH_DELAY);
                }
            }
            Pointer::DragTo(_) => {
                let end = end.expect("resolved above");
                post_mouse(LEFT_MOUSE_DOWN, at, LEFT_BUTTON, 1)?;
                let moved = pantomima_core::pointer::drag_path(at, end).into_iter().try_for_each(|p| {
                    std::thread::sleep(DRAG_STEP_DELAY);
                    post_mouse(LEFT_MOUSE_DRAGGED, p, LEFT_BUTTON, 1)
                });
                std::thread::sleep(DRAG_STEP_DELAY);
                // Release even when a move failed, so the button is never left down.
                let released = post_mouse(LEFT_MOUSE_UP, end, LEFT_BUTTON, 1);
                moved.and(released)?;
            }
        }
        Ok(ActionResult { route: ActionRoute::ForegroundInput, effect: Effect::Unverifiable })
    }
}

/// Down and up event types, and the CGMouseButton, for `button`.
fn button_events(button: MouseButton) -> (u32, u32, u32) {
    match button {
        MouseButton::Left => (LEFT_MOUSE_DOWN, LEFT_MOUSE_UP, LEFT_BUTTON),
        MouseButton::Right => (RIGHT_MOUSE_DOWN, RIGHT_MOUSE_UP, RIGHT_BUTTON),
        MouseButton::Middle => (OTHER_MOUSE_DOWN, OTHER_MOUSE_UP, CENTER_BUTTON),
    }
}

/// Post one mouse event of `kind` at `at` to the HID system. `click_state` is the click
/// count (1, then 2 for the second click of a double click), 0 for moves.
fn post_mouse(kind: u32, at: (f64, f64), button: u32, click_state: i64) -> Result<(), BackendError> {
    let event = unsafe { CGEventCreateMouseEvent(std::ptr::null(), kind, Point { x: at.0, y: at.1 }, button) };
    if event.is_null() {
        return Err(BackendError::Other("cannot create a mouse event".into()));
    }
    unsafe {
        if click_state > 0 {
            CGEventSetIntegerValueField(event, MOUSE_EVENT_CLICK_STATE, click_state);
        }
        CGEventPost(HID_EVENT_TAP, event);
        CFRelease(event);
    }
    Ok(())
}

/// Turn the wheel by one line at `at`.
fn post_scroll(at: (f64, f64), vertical: i32, horizontal: i32) -> Result<(), BackendError> {
    let event =
        unsafe { CGEventCreateScrollWheelEvent2(std::ptr::null(), SCROLL_UNIT_LINE, 2, vertical, horizontal, 0) };
    if event.is_null() {
        return Err(BackendError::Other("cannot create a scroll wheel event".into()));
    }
    unsafe {
        // A new event is placed where the cursor was when it was made; say where it goes.
        CGEventSetLocation(event, Point { x: at.0, y: at.1 });
        CGEventPost(HID_EVENT_TAP, event);
        CFRelease(event);
    }
    Ok(())
}

/// Make `app` frontmost and the window holding `e` its main window, unless they already
/// are, and wait (up to a second) until they are.
fn raise(app: &AXUIElement, e: &AXUIElement) {
    let window = e.attribute(&AXAttribute::window()).ok();
    let is = |el: &AXUIElement, attr: AXAttribute<CFBoolean>| el.attribute(&attr).map(bool::from).unwrap_or(true);
    let ready = || is(app, AXAttribute::frontmost()) && window.as_ref().is_none_or(|w| is(w, AXAttribute::main()));
    if ready() {
        return;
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

impl Backend for AxBackend {
    fn name(&self) -> &'static str {
        crate::NAME
    }

    fn mod_key(&self) -> ModKey {
        ModKey::Meta
    }

    fn roots(&mut self) -> Result<Vec<NodeId>, BackendError> {
        let mut out = Vec::new();
        self.window_apps.clear();
        for pid in Self::window_owner_pids() {
            let app = AXUIElement::application(pid);
            let _ = app.set_messaging_timeout(MESSAGING_TIMEOUT);
            let busy = self.busy_until.get(&pid).is_some_and(|t| *t > std::time::Instant::now());
            let read = if busy {
                Err(accessibility::Error::Ax(kAXErrorCannotComplete))
            } else {
                app.attribute(&AXAttribute::windows())
            };
            let windows: Vec<AXUIElement> = match read {
                Ok(windows) => {
                    let windows: Vec<AXUIElement> = windows.iter().map(|w| w.clone()).collect();
                    self.last_windows.insert(pid, windows.clone());
                    windows
                }
                Err(accessibility::Error::Ax(code)) if code == kAXErrorCannotComplete => {
                    if !busy {
                        self.busy_until.insert(pid, std::time::Instant::now() + BUSY_BACKOFF);
                    }
                    self.last_windows.get(&pid).cloned().unwrap_or_default()
                }
                Err(_) => {
                    self.last_windows.remove(&pid);
                    Vec::new()
                }
            };
            for w in windows {
                let node = self.remember(w);
                self.window_apps.insert(node.clone(), pid);
                out.push(node);
            }
        }
        Ok(out)
    }

    /// A top-level window's children end with its app's menu bar. On macOS the menu bar
    /// belongs to the application element, not to a window, so without this
    /// `app=<pid> >> role=menuitem[name="Format"]` would find nothing. With several windows the
    /// bar is under each, as the same element, so a query still finds it once. It is visible
    /// only while its app is frontmost, as on screen.
    fn children(&mut self, node: &NodeId) -> Result<Vec<NodeId>, BackendError> {
        let kids = match self.element(node)?.attribute(&AXAttribute::children()) {
            Ok(k) => k,
            // No AXChildren attribute is a leaf, not an error.
            Err(accessibility::Error::Ax(_)) => return Ok(Vec::new()),
            Err(e) => return Err(err(e)),
        };
        let kids: Vec<AXUIElement> = kids.iter().map(|k| k.clone()).collect();
        let mut out: Vec<NodeId> = kids.into_iter().map(|k| self.remember(k)).collect();
        out.extend(self.menu_bar_for(node));
        Ok(out)
    }

    fn info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError> {
        let window_pid = self.window_apps.get(node).copied();
        if let Some(pid) = window_pid {
            if self.busy_until.get(&pid).is_some_and(|t| *t > std::time::Instant::now()) {
                if let Some(info) = self.last_window_info.get(node) {
                    return Ok(info.clone());
                }
            }
        }
        let e = self.element(node)?;
        // One round trip to the app for everything below, instead of one per attribute.
        let Some(pid) = window_pid else {
            return info_from(e, &Attrs(copy_attributes(e, &self.info_attrs)?), || row_text(e));
        };
        match copy_attributes_or_busy(e, &self.info_attrs) {
            Ok(attrs) => {
                let info = info_from(e, &Attrs(attrs), || row_text(e))?;
                self.busy_until.remove(&pid);
                self.last_window_info.insert(node.clone(), info.clone());
                Ok(info)
            }
            Err((e, true)) => {
                self.busy_until.insert(pid, std::time::Instant::now() + BUSY_BACKOFF);
                self.last_window_info.get(node).cloned().ok_or(e)
            }
            Err((e, false)) => Err(e),
        }
    }

    /// One `AXUIElementCopyMultipleAttributeValues` call per element, children included,
    /// instead of one for `info` and one for `children`. Table and outline rows take their
    /// names from the cells read with them rather than reading the cells again.
    fn subtree(&mut self, node: &NodeId, max_depth: Option<usize>) -> Result<Vec<TreeNode>, BackendError> {
        let mut out: Vec<TreeNode> = Vec::new();
        // Per element of `out`: its AXRole and, for static texts, its AXValue.
        let mut raw: Vec<(String, Option<String>)> = Vec::new();
        let mut unnamed_rows: Vec<usize> = Vec::new();
        let mut stack = vec![(node.clone(), 0usize)];
        while let Some((id, depth)) = stack.pop() {
            // The start must exist; anything under it may vanish while we read.
            let skip = |e: BackendError| if depth > 0 && e == BackendError::Gone { Ok(()) } else { Err(e) };
            let e = match self.element(&id) {
                Ok(e) => e.clone(),
                Err(e) => {
                    skip(e)?;
                    continue;
                }
            };
            let read = copy_attributes(&e, &self.tree_attrs).map(Attrs).and_then(|a| {
                let info = info_from(&e, &a, || None)?;
                Ok((a, info))
            });
            let (attrs, info) = match read {
                Ok(r) => r,
                Err(e) => {
                    skip(e)?;
                    continue;
                }
            };
            if matches!(info.role, Role::Row | Role::Treeitem) && info.name.is_empty() {
                unnamed_rows.push(out.len());
            }
            let ax_role = attrs.string(ROLE).unwrap_or_default();
            let text = (ax_role == "AXStaticText").then(|| attrs.string(VALUE)).flatten();
            raw.push((ax_role, text));
            out.push(TreeNode { node: id.clone(), info, depth });

            if max_depth.is_some_and(|d| depth >= d) {
                continue;
            }
            let mut kids: Vec<NodeId> = attrs.elements(CHILDREN).into_iter().map(|k| self.remember(k)).collect();
            if let Some(bar) = self.menu_bar_for(&id) {
                kids.push(bar);
            }
            stack.extend(kids.into_iter().rev().map(|k| (k, depth + 1)));
        }
        for i in unnamed_rows {
            let name = match rows_cells_read(&out, i, max_depth) {
                true => row_text_from(&out, &raw, i),
                false => self.element(&out[i].node).ok().and_then(row_text),
            };
            out[i].info.name = name.unwrap_or_default();
        }
        Ok(out)
    }

    fn start_recording(&mut self) -> Result<(), BackendError> {
        if self.recorder.is_none() {
            self.recorded.lock().unwrap_or_else(|p| p.into_inner()).clear();
            self.recorder = Some(crate::record::Recorder::start(self.recorded.clone())?);
        }
        Ok(())
    }

    fn user_events(&mut self) -> Result<Vec<UserEvent>, BackendError> {
        let seen = std::mem::take(&mut *self.recorded.lock().unwrap_or_else(|p| p.into_inner()));
        Ok(seen
            .into_iter()
            .map(|crate::record::Seen(element, kind)| UserEvent { node: self.remember(element), kind })
            .collect())
    }

    fn stop_recording(&mut self) {
        self.recorder = None;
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
                // Only the frontmost app's menu bar is on screen, and a press on another app's
                // menu bar item opens nothing: bring the app to the front first.
                if matches!(string_attr(&e, "AXRole").as_deref(), Some("AXMenuBarItem" | "AXMenuItem")) {
                    if let Some(pid) = element_pid(&e) {
                        let app = AXUIElement::application(pid as pid_t);
                        let _ = app.set_messaging_timeout(MESSAGING_TIMEOUT);
                        raise(&app, &e);
                    }
                }
                // A press that opens an app-modal alert or a menu runs the app's modal loop before
                // AXPress returns, so the call times out (kAXErrorCannotComplete) although the
                // press happened: that is an unknown outcome, not a gone element (experiment E1).
                perform_opening(&e, chosen)?;
                Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::Unverifiable })
            }
            Action::Fill(text) if string_attr(&e, "AXRole").as_deref() == Some("AXSlider") => set_number(&e, text),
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
                let key = crate::keys::mac_key(chord).map_err(BackendError::Unsupported)?;
                let pid = element_pid(&e)
                    .ok_or_else(|| BackendError::Other("cannot tell which app owns this element".into()))?;
                // Only when needed: focusing a text field again selects all of its text.
                let focused = AXAttribute::new(&CFString::from_static_string("AXFocused"));
                let has_focus = e.attribute(&focused).ok().and_then(|v| v.downcast::<CFBoolean>()).map(bool::from);
                if has_focus != Some(true) {
                    let _ = e.set_attribute(&focused, CFBoolean::true_value().as_CFType());
                }
                // A sheet such as the save panel of a sandboxed app is drawn by another
                // process, so keys posted to the app's process never reach it. Raise the
                // app and type through the HID system, as a real keyboard would.
                if in_sheet(&e) {
                    let app = AXUIElement::application(pid as pid_t);
                    let _ = app.set_messaging_timeout(MESSAGING_TIMEOUT);
                    raise(&app, &e);
                    post_key_hid(&key)?;
                    return Ok(ActionResult { route: ActionRoute::ForegroundInput, effect: Effect::Unverifiable });
                }
                post_key(pid as pid_t, &key)?;
                Ok(ActionResult { route: ActionRoute::BackgroundInput, effect: Effect::Unverifiable })
            }
            Action::Select => select(&e),
            Action::SelectOption(option) => select_option(&e, option),
            Action::Expand => expand(&e, true),
            Action::Collapse => expand(&e, false),
        }
    }

    /// ScreenCaptureKit capture of the element's window, cropped to the element.
    /// AXScrollToVisible, which AppKit rows, cells and controls inside scroll views have.
    fn scroll_into_view(&mut self, node: &NodeId) -> Result<(), BackendError> {
        let e = self.element(node)?.clone();
        let names: Vec<String> = e.action_names().map_err(err)?.iter().map(|n| n.to_string()).collect();
        if !names.iter().any(|n| n == "AXScrollToVisible") {
            return Err(BackendError::Unsupported("this element has no AXScrollToVisible action".into()));
        }
        e.perform_action(&CFString::from_static_string("AXScrollToVisible")).map_err(err)
    }

    fn capture(&mut self, node: &NodeId, _kind: CaptureKind) -> Result<Image, BackendError> {
        let bounds = self.info(node)?.bounds.ok_or_else(|| BackendError::Other("the element has no bounds".into()))?;
        let e = self.element(node)?.clone();
        // A window has no AXWindow of its own.
        let window = e.attribute(&AXAttribute::window()).unwrap_or(e);
        let window_node = self.remember(window.clone());
        let frame = self
            .info(&window_node)?
            .bounds
            .ok_or_else(|| BackendError::Other("the element's window has no bounds".into()))?;
        crate::capture::capture(window_id(&window), element_pid(&window), frame, bounds)
    }
}

/// `ElementInfo` from the values of `INFO_ATTRS`. `row_text` names a table or outline row
/// that has no title.
fn info_from(
    e: &AXUIElement,
    attrs: &Attrs,
    row_text: impl FnOnce() -> Option<String>,
) -> Result<ElementInfo, BackendError> {
    let ax_role = attrs.string(ROLE).ok_or(BackendError::Gone)?;
    let subrole = attrs.string(SUBROLE);
    let role = map_role(&ax_role, subrole.as_deref());

    let value_string = attrs.string(VALUE);
    let number = attrs.get(VALUE).and_then(|v| v.downcast::<CFNumber>());
    let value_number = number.as_ref().and_then(|n| n.to_i64());
    let value_float = number.as_ref().and_then(|n| n.to_f64());

    let title = attrs.string(TITLE).filter(|s| !s.is_empty());
    let description = attrs.string(DESCRIPTION).filter(|s| !s.is_empty());
    let name = title
        .or(description)
        .or_else(|| if role == Role::Text { value_string.clone() } else { None })
        // Table and outline rows carry no title; like VoiceOver, name them by their text.
        .or_else(|| matches!(role, Role::Row | Role::Treeitem).then(row_text).flatten())
        .unwrap_or_default();

    let checked = matches!(role, Role::Checkbox | Role::Radio).then(|| value_number == Some(1));
    let value = match role {
        Role::Textbox | Role::Combobox => value_string,
        Role::Slider | Role::Progressbar => value_float.map(format_number),
        _ => None,
    };
    let visible = match role {
        Role::Window => !attrs.bool(MINIMIZED).unwrap_or(false),
        // Every app has a menu bar; only the frontmost app's is on screen.
        Role::Menubar => element_pid(e).is_none_or(|pid| {
            AXUIElement::application(pid as pid_t).attribute(&AXAttribute::frontmost()).map(bool::from).unwrap_or(true)
        }),
        _ => true,
    };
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
            // Tab buttons have no AXSelected; their AXValue is 1 for the selected tab.
            selected: attrs.bool(SELECTED).unwrap_or(role == Role::Tab && value_number == Some(1)),
        },
        bounds,
    })
}

/// Whether `out` holds the cells of the row at `i` and their texts (two levels below it).
fn rows_cells_read(out: &[TreeNode], i: usize, max_depth: Option<usize>) -> bool {
    max_depth.is_none_or(|d| out[i].depth + 2 <= d)
}

/// `row_text` over elements already read: the first static text in each cell (the cell itself,
/// or one of its children), joined across cells.
fn row_text_from(out: &[TreeNode], raw: &[(String, Option<String>)], i: usize) -> Option<String> {
    let depth = out[i].depth;
    let end = (i + 1..out.len()).find(|&j| out[j].depth <= depth).unwrap_or(out.len());
    let is_text = |j: usize| raw[j].0 == "AXStaticText";
    let text = |j: usize| raw[j].1.clone().filter(|v| !v.is_empty());
    let mut parts = Vec::new();
    for cell in (i + 1..end).filter(|&j| out[j].depth == depth + 1) {
        let found = if is_text(cell) {
            text(cell)
        } else {
            let cell_end = (cell + 1..end).find(|&j| out[j].depth <= depth + 1).unwrap_or(end);
            (cell + 1..cell_end).filter(|&j| out[j].depth == depth + 2 && is_text(j)).find_map(text)
        };
        parts.extend(found);
    }
    (!parts.is_empty()).then(|| parts.join(" "))
}

fn window_id(e: &AXUIElement) -> Option<u32> {
    let mut id = 0u32;
    let status = unsafe { _AXUIElementGetWindow(e.as_concrete_TypeRef(), &mut id) };
    (status == kAXErrorSuccess && id != 0).then_some(id)
}

fn element_pid(e: &AXUIElement) -> Option<u32> {
    let mut pid: pid_t = 0;
    let status = unsafe { accessibility_sys::AXUIElementGetPid(e.as_concrete_TypeRef(), &mut pid) };
    (status == 0 && pid > 0).then_some(pid as u32)
}

fn attr(name: &'static str) -> AXAttribute<CFType> {
    AXAttribute::new(&CFString::from_static_string(name))
}

fn string_attr(e: &AXUIElement, name: &'static str) -> Option<String> {
    e.attribute(&attr(name)).ok().and_then(|v| v.downcast::<CFString>()).map(|s| s.to_string())
}

fn bool_attr(e: &AXUIElement, name: &'static str) -> Option<bool> {
    e.attribute(&attr(name)).ok().and_then(|v| v.downcast::<CFBoolean>()).map(bool::from)
}

fn number_attr(e: &AXUIElement, name: &'static str) -> Option<f64> {
    e.attribute(&attr(name)).ok().and_then(|v| v.downcast::<CFNumber>()).and_then(|n| n.to_f64())
}

fn children_of(e: &AXUIElement) -> Vec<AXUIElement> {
    e.attribute(&AXAttribute::children()).map(|k| k.iter().map(|c| c.clone()).collect()).unwrap_or_default()
}

/// The name `info` would report: title, else description, else a static text's value.
fn name_of(e: &AXUIElement) -> String {
    let non_empty = |s: Option<String>| s.filter(|s| !s.is_empty());
    let role = string_attr(e, "AXRole");
    non_empty(string_attr(e, "AXTitle"))
        .or_else(|| non_empty(string_attr(e, "AXDescription")))
        .or_else(|| (role.as_deref() == Some("AXStaticText")).then(|| string_attr(e, "AXValue")).flatten())
        .or_else(|| (role.as_deref() == Some("AXRow")).then(|| row_text(e)).flatten())
        .unwrap_or_default()
}

/// The first static text in a row's cells (row > cell > text), joined across cells.
fn row_text(row: &AXUIElement) -> Option<String> {
    let mut parts = Vec::new();
    for cell in children_of(row) {
        let texts = if string_attr(&cell, "AXRole").as_deref() == Some("AXStaticText") {
            vec![cell]
        } else {
            children_of(&cell)
        };
        if let Some(t) = texts
            .iter()
            .filter(|t| string_attr(t, "AXRole").as_deref() == Some("AXStaticText"))
            .find_map(|t| string_attr(t, "AXValue").filter(|v| !v.is_empty()))
        {
            parts.push(t);
        }
    }
    (!parts.is_empty()).then(|| parts.join(" "))
}

/// `20` rather than `20.0` for whole numbers.
fn format_number(n: f64) -> String {
    if n.fract() == 0.0 && n.abs() < 1e15 {
        format!("{}", n as i64)
    } else {
        n.to_string()
    }
}

/// Poll `check` until it holds or SETTLE_TIMEOUT passes: apps apply changes asynchronously.
fn settles(mut check: impl FnMut() -> bool) -> bool {
    let deadline = Instant::now() + SETTLE_TIMEOUT;
    loop {
        if check() {
            return true;
        }
        if Instant::now() >= deadline {
            return false;
        }
        std::thread::sleep(Duration::from_millis(20));
    }
}

fn semantic(ok: bool) -> Result<ActionResult, BackendError> {
    Ok(ActionResult {
        route: ActionRoute::Semantic,
        effect: if ok { Effect::Confirmed } else { Effect::SuspectedNoop },
    })
}

/// Perform an action that may open a menu. The app runs the menu's event loop before it
/// answers, so the call can time out although the menu opened; the caller checks the result.
fn perform_opening(e: &AXUIElement, action: &'static str) -> Result<(), BackendError> {
    match e.perform_action(&CFString::from_static_string(action)) {
        Ok(()) => Ok(()),
        Err(accessibility::Error::Ax(code)) if code == kAXErrorCannotComplete => Ok(()),
        Err(other) => Err(err(other)),
    }
}

fn has_action(e: &AXUIElement, name: &str) -> bool {
    e.action_names().map(|names| names.iter().any(|n| n.to_string() == name)).unwrap_or(false)
}

fn is_selected(e: &AXUIElement) -> bool {
    bool_attr(e, "AXSelected").unwrap_or_else(|| {
        string_attr(e, "AXSubrole").as_deref() == Some("AXTabButton") && number_attr(e, "AXValue") == Some(1.0)
    })
}

/// Select a table row, list item or outline row (AXSelected), or a tab (AXPress).
fn select(e: &AXUIElement) -> Result<ActionResult, BackendError> {
    if is_selected(e) {
        return semantic(true);
    }
    let selected = attr("AXSelected");
    if e.is_settable(&selected).unwrap_or(false) {
        e.set_attribute(&selected, CFBoolean::true_value().as_CFType()).map_err(err)?;
    } else if string_attr(e, "AXSubrole").as_deref() == Some("AXTabButton") || has_action(e, "AXPick") {
        let action = if has_action(e, "AXPick") { "AXPick" } else { "AXPress" };
        e.perform_action(&CFString::from_static_string(action)).map_err(err)?;
    } else {
        return Err(BackendError::Unsupported(
            "this element's AXSelected is not settable and it is not a tab; try click instead".into(),
        ));
    }
    semantic(settles(|| is_selected(e)))
}

/// The open menu of a pop-up button or menu button, if it shows one.
fn open_menu(e: &AXUIElement) -> Option<AXUIElement> {
    children_of(e).into_iter().find(|c| string_attr(c, "AXRole").as_deref() == Some("AXMenu"))
}

fn is_menu_owner(e: &AXUIElement) -> bool {
    matches!(string_attr(e, "AXRole").as_deref(), Some("AXPopUpButton" | "AXMenuButton" | "AXMenuBarItem"))
}

/// Select the child named `option`: a pop-up button's menu item, a table row, a tab.
fn select_option(e: &AXUIElement, option: &str) -> Result<ActionResult, BackendError> {
    if is_menu_owner(e) {
        if open_menu(e).is_none() {
            perform_opening(e, "AXPress")?;
        }
        let mut menu = None;
        settles(|| {
            menu = open_menu(e);
            menu.is_some()
        });
        let menu = menu.ok_or_else(|| BackendError::Other("the pop-up menu did not open".into()))?;
        let items = children_of(&menu);
        let Some(item) = items.iter().find(|i| name_of(i) == option) else {
            let names: Vec<String> = items.iter().map(name_of).filter(|n| !n.is_empty()).collect();
            let _ = menu.perform_action(&CFString::from_static_string("AXCancel"));
            return Err(BackendError::NoSuchOption {
                option: option.to_string(),
                options: names.iter().map(|n| n.to_string()).collect(),
            });
        };
        item.perform_action(&CFString::from_static_string("AXPress")).map_err(err)?;
        // A pull-down menu keeps its title; a pop-up button shows the chosen item.
        return semantic(settles(|| open_menu(e).is_none() && string_attr(e, "AXValue").is_none_or(|v| v == option)));
    }
    // Tables keep their rows among columns and headers; tab groups list their tabs in AXTabs.
    let mut candidates = children_of(e);
    if let Some(tabs) = e.attribute(&attr("AXTabs")).ok().and_then(|t| t.downcast::<CFArray>()) {
        candidates = tabs
            .iter()
            .filter(|t| !t.is_null())
            // SAFETY: AXTabs holds AXUIElements; get-rule retains each one.
            .map(|t| unsafe { AXUIElement::wrap_under_get_rule(*t as accessibility_sys::AXUIElementRef) })
            .collect();
    }
    let grandchildren: Vec<AXUIElement> = candidates.iter().flat_map(children_of).collect();
    candidates.extend(grandchildren);
    match candidates.iter().find(|c| name_of(c) == option) {
        Some(item) => select(item),
        None => {
            let names: Vec<String> = candidates.iter().map(name_of).filter(|n| !n.is_empty()).collect();
            Err(BackendError::NoSuchOption {
                option: option.to_string(),
                options: names.iter().map(|n| n.to_string()).collect(),
            })
        }
    }
}

/// Open or close a combo box, disclosure row, or pop-up menu.
fn expand(e: &AXUIElement, open: bool) -> Result<ActionResult, BackendError> {
    for name in ["AXExpanded", "AXDisclosing"] {
        let a = attr(name);
        if e.is_settable(&a).unwrap_or(false) {
            if bool_attr(e, name) != Some(open) {
                e.set_attribute(&a, CFBoolean::from(open).as_CFType()).map_err(err)?;
            }
            return semantic(settles(|| bool_attr(e, name) == Some(open)));
        }
    }
    if is_menu_owner(e) {
        match (open, open_menu(e)) {
            (true, None) => perform_opening(e, "AXPress")?,
            (false, Some(menu)) => menu.perform_action(&CFString::from_static_string("AXCancel")).map_err(err)?,
            _ => {}
        }
        return semantic(settles(|| open_menu(e).is_some() == open));
    }
    Err(BackendError::Unsupported("this element has no settable AXExpanded and opens no menu".into()))
}

/// Set a slider's AXValue to a number.
fn set_number(e: &AXUIElement, text: &str) -> Result<ActionResult, BackendError> {
    let wanted: f64 =
        text.trim().parse().map_err(|_| BackendError::Unsupported(format!("a slider takes a number, not `{text}`")))?;
    let value = AXAttribute::value();
    if !e.is_settable(&value).unwrap_or(false) {
        return Err(BackendError::Unsupported("this slider's AXValue is not settable".into()));
    }
    e.set_attribute(&value, CFNumber::from(wanted).as_CFType()).map_err(err)?;
    // Apps clamp and round to their step, so read back what they settled on.
    semantic(settles(|| number_attr(e, "AXValue").is_some_and(|v| (v - wanted).abs() < 1e-6)))
}

/// Whether `e` sits in a sheet (role AXSheet), such as a save or open panel.
fn in_sheet(e: &AXUIElement) -> bool {
    ancestors(e).iter().any(|a| string_attr(a, "AXRole").as_deref() == Some("AXSheet"))
}

/// Key down and key up, posted to one process: no other app sees them, and the
/// target app does not have to be frontmost.
fn post_key(pid: pid_t, key: &crate::keys::Key) -> Result<(), BackendError> {
    post_key_with(key, |event| unsafe { CGEventPostToPid(pid, event) })
}

/// Key down and key up, posted to the HID system: they go to the frontmost app's key
/// window, like a real keyboard.
fn post_key_hid(key: &crate::keys::Key) -> Result<(), BackendError> {
    post_key_with(key, |event| unsafe { CGEventPost(HID_EVENT_TAP, event as CFTypeRef) })
}

fn post_key_with(key: &crate::keys::Key, post: impl Fn(*mut c_void)) -> Result<(), BackendError> {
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
            post(event);
            core_foundation::base::CFRelease(event as core_foundation::base::CFTypeRef);
        }
    }
    Ok(())
}
