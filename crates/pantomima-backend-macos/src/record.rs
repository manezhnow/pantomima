//! Recording what a person does, from AX notifications and a mouse event tap.
//!
//! - Clicks: AX posts no notification when a button is pressed, so a listen-only
//!   `CGEventTap` sees each left button press and release. The element under the
//!   press is found with `AXUIElementCopyElementAtPosition` while it is still
//!   there, and becomes a click if the release follows close by.
//! - Text edits: an `AXObserver` per app with windows, for `AXValueChanged`.
//!   Apps that start later get one at the next rescan.
//!
//! Both deliver on a thread that runs its own run loop.

use std::collections::HashMap;
use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};

use accessibility::AXUIElement;
use accessibility_sys::{
    kAXErrorSuccess, AXObserverAddNotification, AXObserverCreate, AXObserverGetRunLoopSource, AXObserverRef,
    AXUIElementCopyElementAtPosition, AXUIElementRef,
};
use core_foundation::base::TCFType;
use core_foundation::string::{CFString, CFStringRef};
use pantomima_core::{BackendError, UserEventKind};

use crate::ax::AxBackend;

/// An element a person acted on, as a callback saw it.
pub struct Seen(pub AXUIElement, pub UserEventKind);

// AX elements may be used from any thread; the backend reads them on its own.
unsafe impl Send for Seen {}

pub type Shared = Arc<Mutex<Vec<Seen>>>;

/// Pixels the pointer may move between press and release for it to be a click.
const SLOP: f64 = 6.0;
/// How long the run loop runs between checks for a stop and for new apps.
const SLICE_SECONDS: f64 = 0.5;

const SESSION_EVENT_TAP: u32 = 1;
const HEAD_INSERT_EVENT_TAP: u32 = 0;
const LISTEN_ONLY: u32 = 1;
const LEFT_MOUSE_DOWN: u32 = 1;
const LEFT_MOUSE_UP: u32 = 2;
const TAP_DISABLED_BY_TIMEOUT: u32 = 0xFFFF_FFFE;
const TAP_DISABLED_BY_USER_INPUT: u32 = 0xFFFF_FFFF;

#[repr(C)]
#[derive(Clone, Copy)]
struct CGPoint {
    x: f64,
    y: f64,
}

type CGEventTapCallBack = unsafe extern "C" fn(*mut c_void, u32, *mut c_void, *mut c_void) -> *mut c_void;

#[link(name = "CoreGraphics", kind = "framework")]
extern "C" {
    fn CGEventTapCreate(
        tap: u32,
        place: u32,
        options: u32,
        events_of_interest: u64,
        callback: CGEventTapCallBack,
        user_info: *mut c_void,
    ) -> *mut c_void;
    fn CGEventTapEnable(tap: *mut c_void, enable: bool);
    fn CGEventGetLocation(event: *mut c_void) -> CGPoint;
}

#[link(name = "CoreFoundation", kind = "framework")]
extern "C" {
    static kCFRunLoopDefaultMode: CFStringRef;
    fn CFRunLoopGetCurrent() -> *mut c_void;
    fn CFRunLoopAddSource(rl: *mut c_void, source: *mut c_void, mode: CFStringRef);
    fn CFRunLoopRunInMode(mode: CFStringRef, seconds: f64, return_after_source_handled: bool) -> i32;
    fn CFMachPortCreateRunLoopSource(allocator: *const c_void, port: *mut c_void, order: isize) -> *mut c_void;
    fn CFMachPortInvalidate(port: *mut c_void);
    fn CFRelease(cf: *const c_void);
}

/// What the callbacks share, for the life of the recording thread.
struct Context {
    events: Shared,
    system: AXUIElement,
    pressed: Mutex<Option<(AXUIElement, CGPoint)>>,
    tap: Mutex<*mut c_void>,
}

pub struct Recorder {
    stop: Arc<AtomicBool>,
}

impl Recorder {
    pub fn start(events: Shared) -> Result<Self, BackendError> {
        let stop = Arc::new(AtomicBool::new(false));
        let thread_stop = stop.clone();
        let (ready_tx, ready_rx) = std::sync::mpsc::channel();
        std::thread::Builder::new()
            .name("pantomima-ax-recorder".into())
            .spawn(move || run(events, &thread_stop, ready_tx))
            .map_err(|e| BackendError::Other(format!("cannot start the recorder thread: {e}")))?;
        ready_rx
            .recv()
            .map_err(|_| BackendError::Other("the recorder thread died".into()))?
            .map_err(BackendError::Unsupported)?;
        Ok(Recorder { stop })
    }
}

impl Drop for Recorder {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Relaxed);
    }
}

fn run(events: Shared, stop: &AtomicBool, ready: std::sync::mpsc::Sender<Result<(), String>>) {
    // Leaked on purpose while the thread runs: the callbacks hold a raw pointer to it.
    let context = Box::into_raw(Box::new(Context {
        events,
        system: AXUIElement::system_wide(),
        pressed: Mutex::new(None),
        tap: Mutex::new(std::ptr::null_mut()),
    }));
    unsafe {
        let run_loop = CFRunLoopGetCurrent();
        let mask = (1u64 << LEFT_MOUSE_DOWN) | (1u64 << LEFT_MOUSE_UP);
        let tap =
            CGEventTapCreate(SESSION_EVENT_TAP, HEAD_INSERT_EVENT_TAP, LISTEN_ONLY, mask, on_mouse, context.cast());
        if tap.is_null() {
            let _ = ready.send(Err("cannot watch the mouse: allow this process under Privacy & Security > \
                 Accessibility (and Input Monitoring) to record clicks"
                .into()));
            drop(Box::from_raw(context));
            return;
        }
        *(*context).tap.lock().unwrap_or_else(|p| p.into_inner()) = tap;
        let source = CFMachPortCreateRunLoopSource(std::ptr::null(), tap, 0);
        CFRunLoopAddSource(run_loop, source, kCFRunLoopDefaultMode);
        CGEventTapEnable(tap, true);
        let _ = ready.send(Ok(()));

        let value_changed = CFString::from_static_string("AXValueChanged");
        let mut observers: HashMap<i32, AXObserverRef> = HashMap::new();
        while !stop.load(Ordering::Relaxed) {
            for pid in AxBackend::window_owner_pids() {
                if observers.contains_key(&pid) {
                    continue;
                }
                let mut observer: AXObserverRef = std::ptr::null_mut();
                if AXObserverCreate(pid, on_notification, &mut observer) != kAXErrorSuccess || observer.is_null() {
                    continue;
                }
                let app = AXUIElement::application(pid);
                AXObserverAddNotification(
                    observer,
                    app.as_concrete_TypeRef(),
                    value_changed.as_concrete_TypeRef(),
                    context.cast(),
                );
                CFRunLoopAddSource(run_loop, AXObserverGetRunLoopSource(observer).cast(), kCFRunLoopDefaultMode);
                observers.insert(pid, observer);
            }
            CFRunLoopRunInMode(kCFRunLoopDefaultMode, SLICE_SECONDS, false);
        }

        CGEventTapEnable(tap, false);
        CFMachPortInvalidate(tap);
        CFRelease(source);
        CFRelease(tap);
        for observer in observers.into_values() {
            CFRelease(observer as *const c_void);
        }
        drop(Box::from_raw(context));
    }
}

unsafe extern "C" fn on_mouse(_proxy: *mut c_void, kind: u32, event: *mut c_void, info: *mut c_void) -> *mut c_void {
    let context = unsafe { &*(info as *const Context) };
    match kind {
        TAP_DISABLED_BY_TIMEOUT | TAP_DISABLED_BY_USER_INPUT => {
            let tap = *context.tap.lock().unwrap_or_else(|p| p.into_inner());
            unsafe { CGEventTapEnable(tap, true) };
        }
        LEFT_MOUSE_DOWN => {
            let at = unsafe { CGEventGetLocation(event) };
            let mut element: AXUIElementRef = std::ptr::null_mut();
            let code = unsafe {
                AXUIElementCopyElementAtPosition(
                    context.system.as_concrete_TypeRef(),
                    at.x as f32,
                    at.y as f32,
                    &mut element,
                )
            };
            let hit = (code == kAXErrorSuccess && !element.is_null())
                .then(|| unsafe { AXUIElement::wrap_under_create_rule(element) });
            *context.pressed.lock().unwrap_or_else(|p| p.into_inner()) = hit.map(|e| (e, at));
        }
        LEFT_MOUSE_UP => {
            let at = unsafe { CGEventGetLocation(event) };
            let pressed = context.pressed.lock().unwrap_or_else(|p| p.into_inner()).take();
            if let Some((element, from)) = pressed {
                if (from.x - at.x).abs() <= SLOP && (from.y - at.y).abs() <= SLOP {
                    context
                        .events
                        .lock()
                        .unwrap_or_else(|p| p.into_inner())
                        .push(Seen(element, UserEventKind::Clicked));
                }
            }
        }
        _ => {}
    }
    // A listen-only tap passes events on whatever it returns.
    event
}

unsafe extern "C" fn on_notification(
    _observer: AXObserverRef,
    element: AXUIElementRef,
    _notification: CFStringRef,
    refcon: *mut c_void,
) {
    let context = unsafe { &*(refcon as *const Context) };
    let element = unsafe { AXUIElement::wrap_under_get_rule(element) };
    context.events.lock().unwrap_or_else(|p| p.into_inner()).push(Seen(element, UserEventKind::ValueChanged));
}
