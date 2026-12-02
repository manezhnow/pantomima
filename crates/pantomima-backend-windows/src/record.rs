//! Recording what a person does, from UI Automation and a low-level mouse hook.
//!
//! - Clicks: a `WH_MOUSE_LL` hook sees every left button press and release. The
//!   element under the press is found with `ElementFromPoint` (normalized to the
//!   control view) while it is still there, and becomes a click if the release
//!   follows close by. Invoke events would miss mouse clicks in apps (WinForms
//!   among them) that never raise them.
//! - Text edits: a property-changed handler for `Value.Value`, on the whole desktop.

use std::sync::mpsc::{self, Receiver, Sender};
use std::sync::{Arc, Mutex, OnceLock};

use pantomima_core::{BackendError, UserEventKind};
use uiautomation::core::UICacheRequest;
use uiautomation::events::{CustomPropertyChangedEventHandler, UIPropertyChangedEventHandler};
use uiautomation::types::{Point, TreeScope, UIProperty};
use uiautomation::variants::Variant;
use uiautomation::{UIAutomation, UIElement};
use windows::Win32::Foundation::{LPARAM, LRESULT, WPARAM};
use windows::Win32::System::Threading::GetCurrentThreadId;
use windows::Win32::UI::WindowsAndMessaging::{
    CallNextHookEx, GetMessageW, PostThreadMessageW, SetWindowsHookExW, UnhookWindowsHookEx, MSG, MSLLHOOKSTRUCT,
    WH_MOUSE_LL, WM_LBUTTONDOWN, WM_LBUTTONUP, WM_QUIT,
};

use crate::uia::{cache_request, create_automation, err};

/// An element a person acted on, as a handler saw it, with cached properties.
pub struct Seen(pub UIElement, pub UserEventKind);

// UIA elements are free-threaded in the MTA, where every thread here runs.
unsafe impl Send for Seen {}

pub type Shared = Arc<Mutex<Vec<Seen>>>;

/// Pixels the pointer may move between press and release for it to be a click.
const SLOP: i32 = 6;

/// Where the hook sends button events. A hook procedure has no context
/// argument, and there is one recorder at a time.
static MOUSE: OnceLock<Mutex<Option<Sender<Button>>>> = OnceLock::new();

/// A button message (`WM_LBUTTONDOWN` or `WM_LBUTTONUP`) and where it happened.
type Button = (u32, i32, i32);

pub struct Recorder {
    automation: UIAutomation,
    root: UIElement,
    values: UIPropertyChangedEventHandler,
    hook_thread: u32,
}

// Like the backend: used from one thread at a time, in the MTA.
unsafe impl Send for Recorder {}

struct ValueChanged(Shared);

impl CustomPropertyChangedEventHandler for ValueChanged {
    fn handle(&self, sender: &UIElement, _property: UIProperty, _value: Variant) -> uiautomation::Result<()> {
        self.0.lock().unwrap_or_else(|p| p.into_inner()).push(Seen(sender.clone(), UserEventKind::ValueChanged));
        Ok(())
    }
}

impl Recorder {
    pub fn start(
        automation: &UIAutomation,
        element_request: &UICacheRequest,
        events: Shared,
    ) -> Result<Self, BackendError> {
        let root = automation.get_root_element().map_err(err)?;
        let values = UIPropertyChangedEventHandler::from(ValueChanged(events.clone()));
        automation
            .add_property_changed_event_handler(
                &root,
                TreeScope::Subtree,
                Some(element_request),
                &values,
                &[UIProperty::ValueValue],
            )
            .map_err(err)?;

        let (tx, rx) = mpsc::channel();
        *MOUSE.get_or_init(|| Mutex::new(None)).lock().unwrap_or_else(|p| p.into_inner()) = Some(tx);
        std::thread::Builder::new()
            .name("pantomima-uia-clicks".into())
            .spawn(move || resolve_clicks(rx, events))
            .map_err(|e| BackendError::Other(format!("cannot start the recorder thread: {e}")))?;

        let (ready_tx, ready_rx) = mpsc::channel();
        std::thread::Builder::new()
            .name("pantomima-mouse-hook".into())
            .spawn(move || unsafe {
                let hook = SetWindowsHookExW(WH_MOUSE_LL, Some(mouse_proc), None, 0);
                let _ = ready_tx.send((GetCurrentThreadId(), hook.as_ref().map(|_| ()).map_err(|e| e.to_string())));
                // Low-level hooks are called on this thread, from its message loop.
                let mut msg = MSG::default();
                while GetMessageW(&mut msg, None, 0, 0).as_bool() {}
                if let Ok(h) = hook {
                    let _ = UnhookWindowsHookEx(h);
                }
            })
            .map_err(|e| BackendError::Other(format!("cannot start the mouse hook thread: {e}")))?;
        let (hook_thread, hooked) =
            ready_rx.recv().map_err(|_| BackendError::Other("the mouse hook thread died".into()))?;
        let recorder = Recorder { automation: automation.clone(), root, values, hook_thread };
        hooked.map_err(|e| BackendError::Other(format!("cannot hook the mouse: {e}")))?;
        Ok(recorder)
    }
}

impl Drop for Recorder {
    fn drop(&mut self) {
        let _ = self.automation.remove_property_changed_event_handler(&self.root, &self.values);
        unsafe {
            let _ = PostThreadMessageW(self.hook_thread, WM_QUIT, WPARAM(0), LPARAM(0));
        }
        // Dropping the sender ends the click thread.
        if let Some(m) = MOUSE.get() {
            *m.lock().unwrap_or_else(|p| p.into_inner()) = None;
        }
    }
}

unsafe extern "system" fn mouse_proc(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    let message = wparam.0 as u32;
    if code >= 0 && (message == WM_LBUTTONDOWN || message == WM_LBUTTONUP) {
        let info = unsafe { &*(lparam.0 as *const MSLLHOOKSTRUCT) };
        if let Some(tx) = MOUSE.get().and_then(|m| m.lock().ok()).and_then(|m| m.clone()) {
            // Never block here: Windows unhooks procedures that take too long.
            let _ = tx.send((message, info.pt.x, info.pt.y));
        }
    }
    unsafe { CallNextHookEx(None, code, wparam, lparam) }
}

/// Find the element under each press; a release close by makes it a click.
fn resolve_clicks(rx: Receiver<Button>, events: Shared) {
    let Ok(automation) = create_automation() else { return };
    let Ok(request) = cache_request(&automation, TreeScope::Element) else { return };
    let Ok(walker) = automation.get_control_view_walker() else { return };
    let mut pressed: Option<(UIElement, i32, i32)> = None;
    for (message, x, y) in rx {
        if message == WM_LBUTTONDOWN {
            pressed = automation
                .element_from_point(Point::new(x, y))
                .and_then(|e| walker.normalize_build_cache(&e, &request))
                .ok()
                .map(|e| (e, x, y));
        } else if let Some((element, px, py)) = pressed.take() {
            if (px - x).abs() <= SLOP && (py - y).abs() <= SLOP {
                events.lock().unwrap_or_else(|p| p.into_inner()).push(Seen(element, UserEventKind::Clicked));
            }
        }
    }
}
