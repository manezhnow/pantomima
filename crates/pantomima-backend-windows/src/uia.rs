use std::collections::HashMap;
use std::time::{Duration, Instant};

use pantomima_core::text::same_text;
use pantomima_core::{
    Action, Backend, BackendError, CaptureKind, Chord, Image, Key, MouseButton, NamedKey, NodeId, Pointer, TreeNode,
    UserEvent,
};
use pantomima_protocol::{ActionResult, ActionRoute, Effect, ElementInfo, Rect, States};
use uiautomation::core::UICacheRequest;
use uiautomation::inputs::Keyboard;
use uiautomation::patterns::{
    UIExpandCollapsePattern, UIInvokePattern, UIItemContainerPattern, UIRangeValuePattern, UIScrollItemPattern,
    UISelectionItemPattern, UITogglePattern, UIValuePattern, UIVirtualizedItemPattern,
};
use uiautomation::types::{ControlType, ExpandCollapseState, Point, TreeScope, UIProperty};
use uiautomation::variants::Value;
use uiautomation::{UIAutomation, UIElement};
use windows::core::Interface;
use windows::Win32::Foundation::{HWND, LPARAM};
use windows::Win32::System::Com::{CoCreateInstance, CoInitializeEx, CLSCTX_INPROC_SERVER, COINIT_MULTITHREADED};
use windows::Win32::UI::Accessibility::{
    CUIAutomation, CUIAutomation8, IUIAutomation, IUIAutomation2, IUIAutomationElement,
    IUIAutomationItemContainerPattern, UIA_NamePropertyId,
};
use windows::Win32::UI::HiDpi::{SetProcessDpiAwarenessContext, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2};
use windows::Win32::UI::Input::KeyboardAndMouse::{
    SendInput, INPUT, INPUT_0, INPUT_KEYBOARD, INPUT_MOUSE, KEYBDINPUT, KEYBD_EVENT_FLAGS, KEYEVENTF_KEYUP,
    KEYEVENTF_UNICODE, MOUSEEVENTF_ABSOLUTE, MOUSEEVENTF_HWHEEL, MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP,
    MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP, MOUSEEVENTF_MOVE, MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP,
    MOUSEEVENTF_VIRTUALDESK, MOUSEEVENTF_WHEEL, MOUSEINPUT, MOUSE_EVENT_FLAGS, VIRTUAL_KEY, VK_A, VK_CONTROL,
};
use windows::Win32::UI::WindowsAndMessaging::{
    EnumWindows, GetAncestor, GetClassNameW, GetForegroundWindow, GetSystemMetrics, GetWindow, IsWindowVisible,
    GA_ROOT, GW_OWNER, SM_CXVIRTUALSCREEN, SM_CYVIRTUALSCREEN, SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN,
};

use crate::roles::map_control_type;

/// The most items `find_items` returns: enough to show a selector is ambiguous, without walking
/// a grid of thousands of equal names.
const FIND_ITEMS_LIMIT: usize = 20;

/// An app that stops answering must not hang the driver (UIA's default is 20 s).
const CONNECTION_TIMEOUT: Duration = Duration::from_secs(2);
const TRANSACTION_TIMEOUT: Duration = Duration::from_secs(5);
/// A subtree read is one call for the whole window; a big list (1500 WPF items) takes the app
/// about 3 s on a CI runner, close to `TRANSACTION_TIMEOUT`.
const SUBTREE_TIMEOUT: Duration = Duration::from_secs(20);

/// Cached properties younger than this are reused, unless an action ran since.
/// Every selector query re-walks the tree, so this only matters for refs.
const CACHE_TTL: Duration = Duration::from_millis(250);

const CHECKBOX: i32 = 50002;
const COMBOBOX: i32 = 50003;
/// How long the pointer rests where it moved before a click.
const POINTER_SETTLE: Duration = Duration::from_millis(50);

const MENU: i32 = 50009;
const MENU_ITEM: i32 = 50011;
const SLIDER: i32 = 50015;
const WINDOW: i32 = 50032;
const DOCUMENT: i32 = 50030;
/// List, tree and data grid items: Invoke on them is a double click (7-Zip opens the file,
/// regedit expands the key), so a click selects them like a single click does.
const ITEMS: &[i32] = &[50007, 50024, 50029];

/// How long to wait for a selection, value or expand state to change after an action.
const SETTLE_TIMEOUT: Duration = Duration::from_millis(1000);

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
    UIProperty::ValueIsReadOnly,
    UIProperty::IsTogglePatternAvailable,
    UIProperty::ToggleToggleState,
    UIProperty::IsExpandCollapsePatternAvailable,
    UIProperty::ExpandCollapseExpandCollapseState,
    UIProperty::IsSelectionItemPatternAvailable,
    UIProperty::SelectionItemIsSelected,
    UIProperty::IsRangeValuePatternAvailable,
    UIProperty::RangeValueValue,
    UIProperty::NativeWindowHandle,
    UIProperty::FrameworkId,
    UIProperty::ClassName,
];

/// Elements one subtree read may return before it gives up and the walk goes back to
/// reading one parent at a time.
const MAX_SUBTREE: usize = 50_000;

/// Control types whose items may come only through the MSAA proxy: list, menu, menu bar, tab,
/// tree and data grid.
const CONTAINERS: &[i32] = &[50008, 50009, 50010, 50018, 50023, 50028];

struct Cached {
    element: UIElement,
    fetched: Instant,
}

/// A node's children as read by one subtree read.
struct CachedChildren {
    children: Vec<NodeId>,
    fetched: Instant,
}

pub struct UiaBackend {
    automation: UIAutomation,
    /// Caches PROPERTIES for the children of an element, in the control view.
    children_request: UICacheRequest,
    /// Caches PROPERTIES for an element and everything under it, in the control view.
    subtree_request: UICacheRequest,
    /// Children read by the latest subtree reads, by parent node id.
    subtrees: HashMap<String, CachedChildren>,
    /// Nodes whose subtree read failed (timed out), walked a parent at a time from then on.
    no_subtree: std::collections::HashSet<String>,
    /// Caches PROPERTIES for one element.
    element_request: UICacheRequest,
    /// Elements seen so far, by runtime id, with their cached properties.
    elements: HashMap<String, Cached>,
    /// The process of the app a Store app's frame window (ApplicationFrameHost.exe) hosts, by
    /// the frame's node: experiment E3.
    framed_pids: HashMap<String, Option<u32>>,
    last_action: Instant,
    recorder: Option<crate::record::Recorder>,
    recorded: crate::record::Shared,
    /// Drop-down buttons of WinForms comboboxes, by the combobox's runtime id: once the
    /// drop-down is open, the walk can no longer reach the button.
    drop_buttons: std::cell::RefCell<HashMap<String, UIElement>>,
}

// The driver uses its backend from one thread at a time, and COM is initialized
// as multithreaded (MTA), where UIA interfaces are free-threaded.
unsafe impl Send for UiaBackend {}

pub(crate) fn err(e: uiautomation::Error) -> BackendError {
    // UIA_E_ELEMENTNOTAVAILABLE (0x80040201): the element is gone. So is one whose process
    // has exited: calls then fail with E_UNEXPECTED ("Catastrophic failure", seen after the
    // Store Notepad closed), RPC_E_DISCONNECTED or RPC_S_SERVER_UNAVAILABLE.
    const GONE: [u32; 4] = [0x80040201, 0x8000FFFF, 0x80010108, 0x800706BA];
    if GONE.iter().any(|c| e.code() == *c as i32) {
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
pub(crate) fn create_automation() -> Result<UIAutomation, BackendError> {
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

/// Run `f` with a longer UIA transaction timeout, then put the usual one back.
fn with_transaction_timeout<R>(automation: &UIAutomation, timeout: Duration, f: impl FnOnce() -> R) -> R {
    let a2 = AsRef::<IUIAutomation>::as_ref(automation).cast::<IUIAutomation2>().ok();
    if let Some(a2) = &a2 {
        let _ = unsafe { a2.SetTransactionTimeout(timeout.as_millis() as u32) };
    }
    let result = f();
    if let Some(a2) = &a2 {
        let _ = unsafe { a2.SetTransactionTimeout(TRANSACTION_TIMEOUT.as_millis() as u32) };
    }
    result
}

pub(crate) fn cache_request(automation: &UIAutomation, scope: TreeScope) -> Result<UICacheRequest, BackendError> {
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

fn cached_f64(e: &UIElement, p: UIProperty) -> Option<f64> {
    match cached(e, p)? {
        Value::R8(n) => Some(n),
        Value::R4(n) => Some(n as f64),
        _ => None,
    }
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

/// `Some(true)` expanded, `Some(false)` collapsed, `None` a leaf that cannot expand.
fn expand_state(p: &UIExpandCollapsePattern) -> Option<bool> {
    match p.get_state().ok()? {
        ExpandCollapseState::Collapsed => Some(false),
        ExpandCollapseState::Expanded | ExpandCollapseState::PartiallyExpanded => Some(true),
        ExpandCollapseState::LeafNode => None,
    }
}

fn semantic(effect: Effect) -> Result<ActionResult, BackendError> {
    Ok(ActionResult { route: ActionRoute::Semantic, effect })
}

fn confirmed_if(ok: bool) -> Effect {
    if ok {
        Effect::Confirmed
    } else {
        Effect::SuspectedNoop
    }
}

/// `ElementInfo` from an element's cached `PROPERTIES`.
fn info_of(e: &UIElement) -> Result<ElementInfo, BackendError> {
    let control_type = cached_i32(e, UIProperty::ControlType).ok_or(BackendError::Gone)?;
    let has = |p| cached_bool(e, p).unwrap_or(false);
    // An editable document (the RichEdit editor of the new Notepad, WordPad) is a text box
    // to the person typing into it. A read-only one (a browser page) stays a pane.
    let role = match map_control_type(control_type) {
        pantomima_protocol::Role::Pane
            if control_type == DOCUMENT
                && has(UIProperty::IsValuePatternAvailable)
                && !has(UIProperty::ValueIsReadOnly) =>
        {
            pantomima_protocol::Role::Textbox
        }
        r => r,
    };
    let value = if has(UIProperty::IsRangeValuePatternAvailable) && role != pantomima_protocol::Role::Textbox {
        cached_f64(e, UIProperty::RangeValueValue).map(format_number)
    } else {
        has(UIProperty::IsValuePatternAvailable).then(|| cached_string(e, UIProperty::ValueValue)).flatten()
    };
    // ToggleState: 0 off, 1 on, 2 indeterminate.
    let checked = has(UIProperty::IsTogglePatternAvailable)
        .then(|| cached_i32(e, UIProperty::ToggleToggleState).map(|s| s == 1))
        .flatten();
    // ExpandCollapseState: 0 collapsed, 1 expanded, 2 partially expanded, 3 leaf.
    let expanded = has(UIProperty::IsExpandCollapsePatternAvailable)
        .then(|| cached_i32(e, UIProperty::ExpandCollapseExpandCollapseState))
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
        name: cached_string(e, UIProperty::Name).unwrap_or_default(),
        value,
        test_id: cached_string(e, UIProperty::AutomationId).filter(|s| !s.is_empty()),
        native_role: cached_string(e, UIProperty::LocalizedControlType)
            .filter(|s| !s.is_empty())
            .or_else(|| Some(format!("control type {control_type}"))),
        pid: cached_i32(e, UIProperty::ProcessId).and_then(|p| u32::try_from(p).ok()).filter(|p| *p != 0),
        states: States {
            visible: !cached_bool(e, UIProperty::IsOffscreen).unwrap_or(false) || is_xaml_popup_root(e),
            enabled: cached_bool(e, UIProperty::IsEnabled).unwrap_or(true),
            focused: has(UIProperty::HasKeyboardFocus),
            checked,
            expanded,
            selected,
        },
        bounds,
    })
}

/// A list or data item of a classic Win32 control (SysListView32), whose UIA proxy answers
/// cache requests for children: when one returns none, walking the children again one at a
/// time finds none either, and costs a call per item of a big list.
fn is_win32_item(e: &UIElement) -> bool {
    matches!(cached_i32(e, UIProperty::ControlType), Some(50007 | 50029))
        && cached_string(e, UIProperty::FrameworkId).as_deref() == Some("Win32")
}

/// A row of a classic Win32 list (SysListView32) scrolled out of view. Its children are the
/// row's cells, which the list's UIA proxy builds one cross-process message per property; reading
/// them for every row of a 7-Zip folder of 4665 files cost about 80 s per query. Such a row
/// reports no children until it is scrolled into view; the row itself, with its name and state,
/// is still there for selectors (ADR 0005).
fn is_offscreen_win32_row(e: &UIElement) -> bool {
    is_win32_item(e) && cached_bool(e, UIProperty::IsOffscreen).unwrap_or(false)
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
        let subtree_request = cache_request(&automation, TreeScope::Subtree)?;
        let element_request = cache_request(&automation, TreeScope::Element)?;
        Ok(UiaBackend {
            automation,
            children_request,
            subtree_request,
            subtrees: HashMap::new(),
            no_subtree: Default::default(),
            element_request,
            elements: HashMap::new(),
            framed_pids: HashMap::new(),
            last_action: Instant::now(),
            recorder: None,
            recorded: Default::default(),
            drop_buttons: Default::default(),
        })
    }

    fn element(&self, node: &NodeId) -> Result<&UIElement, BackendError> {
        self.elements.get(&node.0).map(|c| &c.element).ok_or(BackendError::Gone)
    }

    /// The node's element with fresh cached properties, refetched (one call) when stale.
    /// A Store app's window is a frame that ApplicationFrameHost.exe owns, for every framed app at
    /// once; the app itself draws into a CoreWindow child of its own process. Report that
    /// process, as earlier Pantomima did, so `app=<pid>` and `app.close` mean the app.
    fn framed_pid(&mut self, node: &NodeId, frame: &UIElement) -> Option<u32> {
        if let Some(Some(pid)) = self.framed_pids.get(&node.0) {
            return Some(*pid);
        }
        let cond = self
            .automation
            .create_property_condition(UIProperty::ClassName, "Windows.UI.Core.CoreWindow".into(), None)
            .ok()?;
        let core = frame.find_first(TreeScope::Children, &cond).ok();
        let pid = core.and_then(|c| c.get_process_id().ok()).filter(|p| *p != 0);
        // A minimized or suspended app may show no CoreWindow yet: ask again next time.
        if pid.is_some() {
            self.framed_pids.insert(node.0.clone(), pid);
        }
        pid
    }

    /// `info_of`, with a Store app's frame window reporting the hosted app's process. Both
    /// `info` and `subtree` go through here, so they agree (ADR 0005).
    fn info_with_frame(&mut self, node: &NodeId, element: &UIElement) -> Result<ElementInfo, BackendError> {
        let mut info = info_of(element)?;
        if cached_string(element, UIProperty::ClassName).as_deref() == Some("ApplicationFrameWindow") {
            if let Some(pid) = self.framed_pid(node, element) {
                info.pid = Some(pid);
            }
        }
        Ok(info)
    }

    fn fresh(&mut self, node: &NodeId) -> Result<UIElement, BackendError> {
        let entry = self.elements.get(&node.0).ok_or(BackendError::Gone)?;
        if entry.fetched > self.last_action && entry.fetched.elapsed() < CACHE_TTL {
            return Ok(entry.element.clone());
        }
        let element = entry.element.build_updated_cache(&self.element_request).map_err(err)?;
        self.elements.insert(node.0.clone(), Cached { element: element.clone(), fetched: Instant::now() });
        Ok(element)
    }

    /// The top-level window that holds the element: the nearest window handle up the tree,
    /// then its root ancestor.
    fn top_level_window(&self, element: &UIElement) -> Result<HWND, BackendError> {
        let walker = self.automation.get_control_view_walker().map_err(err)?;
        let mut current = element.clone();
        // Deep trees are rare; a cycle or a broken provider must not loop forever.
        for _ in 0..64 {
            if let Ok(handle) = current.get_native_window_handle() {
                let hwnd: HWND = handle.into();
                if !hwnd.is_invalid() {
                    let root = unsafe { GetAncestor(hwnd, GA_ROOT) };
                    return Ok(if root.is_invalid() { hwnd } else { root });
                }
            }
            current = walker.get_parent(&current).map_err(err)?;
        }
        Err(BackendError::Other("found no window handle above the element".into()))
    }

    /// The file name box of a common file dialog (Open, Save as): the edit with automation id
    /// 1001 in a `#32770` dialog window. On Windows 11 the dialog ignores a Value pattern fill:
    /// the box shows the text, but the dialog saves under its default name.
    fn is_file_dialog_name(&self, e: &UIElement) -> bool {
        if cached_string(e, UIProperty::AutomationId).as_deref() != Some("1001") {
            return false;
        }
        let Ok(hwnd) = self.top_level_window(e) else {
            return false;
        };
        let mut class = [0u16; 64];
        let n = unsafe { GetClassNameW(hwnd, &mut class) };
        n > 0 && String::from_utf16_lossy(&class[..n as usize]) == "#32770"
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
                // Move first and let the app see the pointer arrive: WinUI 3 (the Windows 11
                // Notepad) picks the target of a press from the pointer's last move.
                send(&[to(x, y)])?;
                std::thread::sleep(POINTER_SETTLE);
                // Then one SendInput call, so no other input comes in between and the clicks
                // are close enough in time and place to count as a double click.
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

    /// Selectable or invokable items up to three levels under `e` (a combobox's list items
    /// sit under its list), walked one sibling at a time: FindAll misses MSAA-proxied items.
    fn options(&self, e: &UIElement) -> Vec<UIElement> {
        let mut out = Vec::new();
        let mut level = vec![e.clone()];
        for _ in 0..3 {
            let next: Vec<UIElement> = level.iter().flat_map(|p| self.walk_children(p)).collect();
            out.extend(
                next.iter()
                    .filter(|i| i.get_control_type().is_ok_and(|t| t != ControlType::Button))
                    .filter(|i| {
                        i.get_pattern::<UISelectionItemPattern>().is_ok() || i.get_pattern::<UIInvokePattern>().is_ok()
                    })
                    .cloned(),
            );
            level = next;
        }
        out
    }

    fn find_option(&self, e: &UIElement, option: &str) -> Result<Option<UIElement>, BackendError> {
        Ok(self.options(e).into_iter().find(|i| i.get_name().is_ok_and(|n| n == option)))
    }

    /// Names of the selectable items under `e`, for error messages.
    fn option_names(&self, e: &UIElement) -> Vec<String> {
        self.options(e).into_iter().filter_map(|i| i.get_name().ok()).filter(|n| !n.is_empty()).collect()
    }

    /// How to open `e`: its ExpandCollapse pattern, or for a combobox without one (WinForms,
    /// through the MSAA proxy) its drop-down button, named "Open" while closed and "Close"
    /// while open.
    fn opener(&self, e: &UIElement) -> Option<Opener> {
        if let Ok(p) = e.get_pattern::<UIExpandCollapsePattern>() {
            if expand_state(&p).is_some() {
                return Some(Opener::Pattern(p));
            }
        }
        if e.get_control_type().ok()? != ControlType::ComboBox {
            return None;
        }
        let key = runtime_id(e);
        if let Some(button) = key.as_ref().and_then(|k| self.drop_buttons.borrow().get(k).cloned()) {
            if button.get_name().is_ok() {
                return Some(Opener::Button(button));
            }
        }
        // Stop at the button: walking on into an open WinForms drop-down overflows the MSAA
        // proxy's stack.
        let button = self.walk_until(e, |c| {
            c.get_control_type().is_ok_and(|t| t == ControlType::Button)
                && c.get_name().is_ok_and(|n| n == "Open" || n == "Close")
        })?;
        if let Some(k) = key {
            self.drop_buttons.borrow_mut().insert(k, button.clone());
        }
        Some(Opener::Button(button))
    }

    fn select_option(&self, e: &UIElement, option: &str) -> Result<ActionResult, BackendError> {
        let opener = self.opener(e);
        if let Some(Opener::Button(_)) = opener {
            // WinForms: its open drop-down can't be walked, so step through the items with the keyboard.
            return keyboard_select(e, option);
        }
        let mut item = self.find_option(e, option)?;
        // A combobox may only create its items once its list opens.
        let mut opened = None;
        if item.is_none() {
            match opener {
                Some(Opener::Pattern(p)) if expand_state(&p) == Some(false) => {
                    p.expand().map_err(err)?;
                    let deadline = Instant::now() + SETTLE_TIMEOUT;
                    while item.is_none() && Instant::now() < deadline {
                        std::thread::sleep(Duration::from_millis(50));
                        item = self.find_option(e, option)?;
                    }
                    opened = Some(p);
                }
                _ => {}
            }
        }
        let Some(item) = item else {
            let names = self.option_names(e);
            if let Some(p) = opened {
                let _ = p.collapse();
            }
            return Err(BackendError::NoSuchOption {
                option: option.to_string(),
                options: names.iter().map(|n| n.to_string()).collect(),
            });
        };
        let selection = item.get_pattern::<UISelectionItemPattern>().ok();
        match &selection {
            Some(p) => p.select().map_err(err)?,
            None => item.get_pattern::<UIInvokePattern>().map_err(err)?.invoke().map_err(err)?,
        }
        if let Some(p) = opened {
            if expand_state(&p) == Some(true) {
                let _ = p.collapse();
            }
        }
        let value = e.get_pattern::<UIValuePattern>().ok();
        let ok = settles(|| {
            value.as_ref().is_some_and(|v| v.get_value().is_ok_and(|v| v == option))
                || selection.as_ref().is_some_and(|p| p.is_selected().unwrap_or(false))
        });
        semantic(confirmed_if(ok))
    }

    /// Children in the control view, with their properties, in one call.
    ///
    /// Some providers (WinForms list, tab, menu and combobox items, which reach UIA through
    /// the MSAA proxy) return no children to a cache request; for those, walk the control
    /// view one sibling at a time. `parent_id` names children that have no runtime id.
    fn children_of(&mut self, parent: &UIElement, parent_id: &str) -> Result<Vec<NodeId>, BackendError> {
        // A WinForms combobox (no ExpandCollapse, through the MSAA proxy): asking for its
        // children while its drop-down is open overflows the proxy's stack, and while closed it
        // has none worth reporting (its items are unreachable, its button is internal).
        if self.is_proxied_combobox(parent) {
            return Ok(Vec::new());
        }
        let updated = parent.build_updated_cache(&self.children_request).map_err(err)?;
        // A null array (no children) comes back as an error.
        let mut children = updated.get_cached_children().unwrap_or_default();
        if (children.is_empty() && !is_win32_item(parent)) || self.misses_proxied_items(parent, &children) {
            children = self.walk_children(parent);
        }
        let now = Instant::now();
        let mut out = Vec::with_capacity(children.len());
        for (i, child) in children.into_iter().enumerate() {
            let id = runtime_id(&child).unwrap_or_else(|| format!("{parent_id}/{i}"));
            self.elements.insert(id.clone(), Cached { element: child, fetched: now });
            out.push(NodeId(id));
        }
        Ok(out)
    }

    /// The cached window handle of a node, if it has one.
    fn hwnd_of(&self, node: &NodeId) -> Option<isize> {
        let e = self.element(node).ok()?;
        e.get_cached_native_window_handle().ok().map(|h| HWND::from(h).0 as isize).filter(|h| *h != 0)
    }

    /// Visible owned top-level windows that are not in `roots`, topmost first, with the
    /// handle of the top-level window that (in the end) owns each.
    fn owned_windows(&mut self, roots: &[NodeId]) -> Vec<(isize, NodeId)> {
        let mut handles: Vec<HWND> = Vec::new();
        unsafe extern "system" fn collect(hwnd: HWND, lparam: LPARAM) -> windows::core::BOOL {
            let handles = unsafe { &mut *(lparam.0 as *mut Vec<HWND>) };
            handles.push(hwnd);
            true.into()
        }
        // EnumWindows lists top-level windows in z-order, topmost first.
        unsafe {
            let _ = EnumWindows(Some(collect), LPARAM(&mut handles as *mut Vec<HWND> as isize));
        }
        let mut out = Vec::new();
        let now = Instant::now();
        for hwnd in handles {
            if !unsafe { IsWindowVisible(hwnd) }.as_bool() {
                continue;
            }
            let Some(owner) = root_owner(hwnd) else { continue };
            let Ok(element) = self.automation.element_from_handle_build_cache(hwnd.into(), &self.element_request)
            else {
                continue;
            };
            // Tooltips and other popups are owned too; dialogs, tool windows and menus count.
            // WinUI 3 apps (the Windows 11 Notepad) draw a context menu in an owned popup
            // window whose element may be a pane, so those popup classes count as well.
            let kind = cached_i32(&element, UIProperty::ControlType);
            if kind != Some(WINDOW) && kind != Some(MENU) && !is_xaml_popup(hwnd) {
                continue;
            }
            let Some(id) = runtime_id(&element) else { continue };
            let node = NodeId(id.clone());
            if roots.contains(&node) || out.iter().any(|(_, n)| *n == node) {
                continue;
            }
            self.elements.insert(id, Cached { element, fetched: now });
            out.push((owner.0 as isize, node));
        }
        out
    }

    /// Children from a subtree read that is still fresh: younger than `CACHE_TTL` and newer than
    /// the last action.
    fn cached_children(&self, node: &NodeId) -> Option<Vec<NodeId>> {
        let entry = self.subtrees.get(&node.0)?;
        (entry.fetched > self.last_action && entry.fetched.elapsed() < CACHE_TTL).then(|| entry.children.clone())
    }

    /// Read `parent` and everything under it in one cross-process call, and remember each
    /// node's children for `children`. A selector walk then costs one call per scope instead
    /// of one per element (a 7-Zip list of 4665 files took 80 s one parent at a time).
    ///
    /// Returns false when the subtree cannot be read that way: WinForms apps, whose items come
    /// through the MSAA proxy and are missing from cache requests (and whose open comboboxes
    /// overflow the proxy's stack when asked for children); classic Win32 controls, whose UIA
    /// proxies run in our process and answer item by item, so one subtree call over a 7-Zip list
    /// of 4665 files took longer than reading it a parent at a time (a snapshot went from 2 s to
    /// 68 s); or a read that fails or is too big.
    fn read_subtree(&mut self, parent: &UIElement, parent_id: &str) -> bool {
        if matches!(cached_string(parent, UIProperty::FrameworkId).as_deref(), Some("WinForm" | "Win32")) {
            return false;
        }
        if self.no_subtree.contains(parent_id) {
            return false;
        }
        let updated = with_transaction_timeout(&self.automation, SUBTREE_TIMEOUT, || {
            parent.build_updated_cache(&self.subtree_request)
        });
        let Ok(updated) = updated else {
            // Don't pay for a failed read again on the next query.
            self.no_subtree.insert(parent_id.to_string());
            return false;
        };
        let now = Instant::now();
        let mut found: Vec<(String, UIElement, Vec<NodeId>)> = Vec::new();
        let mut stack = vec![(parent_id.to_string(), updated)];
        while let Some((id, element)) = stack.pop() {
            if found.len() > MAX_SUBTREE {
                return false;
            }
            let kids = element.get_cached_children().unwrap_or_default();
            let mut ids = Vec::with_capacity(kids.len());
            for (i, child) in kids.into_iter().enumerate() {
                let child_id = runtime_id(&child).unwrap_or_else(|| format!("{id}/{i}"));
                ids.push(NodeId(child_id.clone()));
                stack.push((child_id, child));
            }
            found.push((id, element, ids));
        }
        for (id, element, children) in found {
            // Combobox children are never reported (see `children_of`).
            let children = if self.is_proxied_combobox(&element) { Vec::new() } else { children };
            // An empty list, tab or menu may hold items only the MSAA proxy knows, which cache
            // requests miss: leave it to `children_of`, which walks one sibling at a time.
            let container = cached_i32(&element, UIProperty::ControlType).is_some_and(|t| CONTAINERS.contains(&t));
            if !(children.is_empty() && container) {
                self.subtrees.insert(id.clone(), CachedChildren { children, fetched: now });
            }
            if id != parent_id {
                self.elements.insert(id, Cached { element, fetched: now });
            }
        }
        true
    }

    /// A WinForms combobox. Win32 ones without ExpandCollapse (the always-open CBS_SIMPLE lists
    /// in the Font dialog) answer for their children like any other control.
    fn is_proxied_combobox(&self, e: &UIElement) -> bool {
        cached_i32(e, UIProperty::ControlType) == Some(COMBOBOX)
            && !cached_bool(e, UIProperty::IsExpandCollapsePatternAvailable).unwrap_or(false)
            && cached_string(e, UIProperty::FrameworkId).as_deref() == Some("WinForm")
    }

    /// A classic Win32 list, tree or similar container whose cache request returned children but
    /// no items: the items come only through the MSAA proxy, which cache requests miss (regedit's
    /// tree after a scroll gives its two scroll bars and nothing else), so walk them instead.
    fn misses_proxied_items(&self, parent: &UIElement, children: &[UIElement]) -> bool {
        !children.is_empty()
            && cached_string(parent, UIProperty::FrameworkId).as_deref() == Some("Win32")
            && cached_i32(parent, UIProperty::ControlType).is_some_and(|t| CONTAINERS.contains(&t))
            && !children.iter().any(|c| cached_i32(c, UIProperty::ControlType).is_some_and(|t| ITEMS.contains(&t)))
    }

    fn walk_children(&self, parent: &UIElement) -> Vec<UIElement> {
        let mut out = Vec::new();
        self.walk_until(parent, |c| {
            out.push(c.clone());
            false
        });
        out
    }

    /// Walk `parent`'s children in order and stop at the first one `stop` accepts.
    fn walk_until(&self, parent: &UIElement, mut stop: impl FnMut(&UIElement) -> bool) -> Option<UIElement> {
        let walker = self.automation.get_control_view_walker().ok()?;
        let mut next = walker.get_first_child_build_cache(parent, &self.element_request).ok();
        // A provider that loops back on itself must not hang the walk.
        for _ in 0..10_000 {
            let child = next?;
            if stop(&child) {
                return Some(child);
            }
            next = walker.get_next_sibling_build_cache(&child, &self.element_request).ok();
        }
        None
    }
}

impl Backend for UiaBackend {
    fn name(&self) -> &'static str {
        crate::NAME
    }

    /// The desktop's children, plus owned windows (dialogs such as Font, Save As or "Save
    /// changes?"), each just before the window that owns it.
    ///
    /// UI Automation puts an owned window under its owner, not under the desktop, so without this
    /// `window="Save As"` would never match. The dialog stays a child of its owner too, so
    /// selectors that go through the owner keep working.
    fn roots(&mut self) -> Result<Vec<NodeId>, BackendError> {
        let root = self.automation.get_root_element().map_err(err)?;
        let mut roots = self.children_of(&root, "root")?;
        let owned = self.owned_windows(&roots);
        for (owner, node) in owned.into_iter().rev() {
            let at = roots.iter().position(|r| self.hwnd_of(r) == Some(owner)).unwrap_or(roots.len());
            roots.insert(at, node);
        }
        Ok(roots)
    }

    fn children(&mut self, node: &NodeId) -> Result<Vec<NodeId>, BackendError> {
        if let Some(children) = self.cached_children(node) {
            return Ok(children);
        }
        let element = self.element(node)?.clone();
        if is_offscreen_win32_row(&element) {
            return Ok(Vec::new());
        }
        if self.read_subtree(&element, &node.0) {
            if let Some(children) = self.cached_children(node) {
                return Ok(children);
            }
        }
        self.children_of(&element, &node.0)
    }

    fn info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError> {
        let element = self.fresh(node)?;
        self.info_with_frame(node, &element)
    }

    /// Children come with their properties from one call per parent (or one call for the whole
    /// subtree where that works, see `read_subtree`), so their info is read from those cached
    /// elements instead of being fetched again one element at a time once `CACHE_TTL` passes,
    /// as the node-by-node default does on a big list.
    fn subtree(&mut self, node: &NodeId, max_depth: Option<usize>) -> Result<Vec<TreeNode>, BackendError> {
        let root = self.fresh(node)?;
        let mut out = Vec::new();
        let mut stack = vec![(node.clone(), root, 0usize)];
        while let Some((id, element, depth)) = stack.pop() {
            let info = match self.info_with_frame(&id, &element) {
                Ok(i) => i,
                Err(BackendError::Gone) if depth > 0 => continue,
                Err(e) => return Err(e),
            };
            out.push(TreeNode { node: id.clone(), info, depth });
            if max_depth.is_some_and(|d| depth >= d) {
                continue;
            }
            let kids = match self.children(&id) {
                Ok(k) => k,
                Err(BackendError::Gone) => continue,
                Err(e) => return Err(e),
            };
            let kids: Vec<_> =
                kids.into_iter().filter_map(|k| self.element(&k).ok().cloned().map(|e| (k, e, depth + 1))).collect();
            stack.extend(kids.into_iter().rev());
        }
        Ok(out)
    }

    fn start_recording(&mut self) -> Result<(), BackendError> {
        if self.recorder.is_none() {
            self.recorded.lock().unwrap_or_else(|p| p.into_inner()).clear();
            self.recorder =
                Some(crate::record::Recorder::start(&self.automation, &self.element_request, self.recorded.clone())?);
        }
        Ok(())
    }

    fn user_events(&mut self) -> Result<Vec<UserEvent>, BackendError> {
        let seen = std::mem::take(&mut *self.recorded.lock().unwrap_or_else(|p| p.into_inner()));
        let now = Instant::now();
        if !seen.is_empty() {
            // The app changed under us; what we cached may be stale.
            self.last_action = now;
        }
        Ok(seen
            .into_iter()
            .filter_map(|crate::record::Seen(element, kind)| {
                let id = runtime_id(&element)?;
                self.elements.insert(id.clone(), Cached { element, fetched: now });
                Some(UserEvent { node: NodeId(id), kind })
            })
            .collect())
    }

    fn stop_recording(&mut self) {
        self.recorder = None;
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
        match action {
            Action::Click => {
                // Checkboxes toggle; some (WinForms through the MSAA proxy) also expose
                // Invoke, which gives no way to confirm the result.
                let control_type = cached_i32(&e, UIProperty::ControlType);
                let is_checkbox = control_type == Some(CHECKBOX);
                if control_type.is_some_and(|t| ITEMS.contains(&t)) {
                    if let Ok(p) = e.get_pattern::<UISelectionItemPattern>() {
                        p.select().map_err(err)?;
                        let _ = e.set_focus();
                        return semantic(if p.is_selected().unwrap_or(false) {
                            Effect::Confirmed
                        } else {
                            Effect::Unverifiable
                        });
                    }
                }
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
                if let Ok(p) = e.get_pattern::<UIRangeValuePattern>() {
                    let wanted: f64 = text
                        .trim()
                        .parse()
                        .map_err(|_| BackendError::Unsupported(format!("a slider takes a number, not `{text}`")))?;
                    p.set_value(wanted).map_err(err)?;
                    // Apps clamp and round to their step, so read back what they settled on.
                    return semantic(confirmed_if(settles(|| p.get_value().is_ok_and(|v| (v - wanted).abs() < 1e-6))));
                }
                // Sliders without RangeValue (a WinForms TrackBar through the MSAA proxy) take
                // their number through the Value pattern.
                if cached_i32(&e, UIProperty::ControlType) == Some(SLIDER) && text.trim().parse::<f64>().is_err() {
                    return Err(BackendError::Unsupported(format!("a slider takes a number, not `{text}`")));
                }
                let p = e
                    .get_pattern::<UIValuePattern>()
                    .map_err(|_| BackendError::Unsupported("this element has no Value pattern".into()))?;
                if self.is_file_dialog_name(&e) {
                    return type_into(&e, &p, text);
                }
                p.set_value(text).map_err(err)?;
                // Some controls take a moment to report the new value, and rich edits keep
                // line breaks as \r with a final paragraph mark.
                semantic(if settles(|| p.get_value().is_ok_and(|v| same_text(&v, text))) {
                    Effect::Confirmed
                } else if p.get_value().is_ok() {
                    Effect::SuspectedNoop
                } else {
                    Effect::Unverifiable
                })
            }
            Action::Press(key) => {
                // Only when needed: focusing a text field again can select all of
                // its text, and the next key would replace it.
                if !e.has_keyboard_focus().unwrap_or(false) {
                    e.set_focus().map_err(err)?;
                }
                keyboard()
                    .send_keys(&to_send_keys(key)?)
                    .map_err(|e| BackendError::Other(format!("SendInput: {e}")))?;
                Ok(ActionResult { route: ActionRoute::ForegroundInput, effect: Effect::Unverifiable })
            }
            Action::Select => {
                let p = e.get_pattern::<UISelectionItemPattern>().map_err(|_| {
                    BackendError::Unsupported("this element has no SelectionItem pattern; try click instead".into())
                })?;
                if !p.is_selected().unwrap_or(false) {
                    p.select().map_err(err)?;
                }
                semantic(confirmed_if(settles(|| p.is_selected().unwrap_or(false))))
            }
            Action::SelectOption(option) => self.select_option(&e, option),
            Action::Expand | Action::Collapse => {
                let open = matches!(action, Action::Expand);
                if let Some(opener) = self.opener(&e) {
                    if opener.is_open() != Some(open) {
                        opener.set(open)?;
                    }
                    return semantic(confirmed_if(settles(|| opener.is_open() == Some(open))));
                }
                // Menu items without ExpandCollapse open their menu when invoked.
                let is_menu_item = cached_i32(&e, UIProperty::ControlType) == Some(MENU_ITEM);
                match e.get_pattern::<UIInvokePattern>() {
                    Ok(p) if open && is_menu_item => {
                        p.invoke().map_err(err)?;
                        semantic(Effect::Unverifiable)
                    }
                    _ => Err(BackendError::Unsupported("this element has no ExpandCollapse pattern".into())),
                }
            }
        }
    }

    /// ScrollItemPattern.ScrollIntoView, which list, tree and grid items (also Win32 ones) have.
    /// UIA ItemContainer: `FindItemByProperty(Name)` from the start of the container, then from
    /// each match on, so every item with that name is found, whether the virtualizing panel has
    /// built it or not. Nothing is realized here, so a query never scrolls: an item the panel has
    /// not built is a placeholder whose few readable properties (name, control type) answer
    /// `info`, under a node id of its own when it has no runtime id yet. `scroll_into_view`
    /// realizes it when an action needs it.
    fn find_items(&mut self, container: &NodeId, name: &str) -> Result<Option<Vec<NodeId>>, BackendError> {
        let element = self.element(container)?.clone();
        let Ok(pattern) = element.get_pattern::<UIItemContainerPattern>() else {
            return Ok(None);
        };
        let raw: &IUIAutomationItemContainerPattern = pattern.as_ref();
        let value = uiautomation::variants::Variant::from(name);
        let mut out = Vec::new();
        let mut prev: Option<IUIAutomationElement> = None;
        let mut index = 0;
        while index < FIND_ITEMS_LIMIT {
            let found = unsafe { raw.FindItemByProperty(prev.as_ref(), UIA_NamePropertyId, value.as_ref()) };
            let Ok(item) = found else { break };
            prev = Some(item.clone());
            index += 1;
            let Ok(cached) = UIElement::from(item).build_updated_cache(&self.element_request) else { continue };
            let id = runtime_id(&cached).unwrap_or_else(|| format!("virtual:{}:{name}:{index}", container.0));
            self.elements.insert(id.clone(), Cached { element: cached, fetched: Instant::now() });
            out.push(NodeId(id));
        }
        Ok(Some(out))
    }

    fn scroll_into_view(&mut self, node: &NodeId) -> Result<(), BackendError> {
        let e = self.element(node)?.clone();
        self.last_action = Instant::now();
        // A placeholder of a virtualizing panel has to be built before it can scroll. Realize
        // scrolls it into view itself; read it again, since its properties change.
        if let Ok(v) = e.get_pattern::<UIVirtualizedItemPattern>() {
            if v.realize().is_ok() {
                if let Ok(c) = e.build_updated_cache(&self.element_request) {
                    self.elements.insert(node.0.clone(), Cached { element: c.clone(), fetched: Instant::now() });
                    if let Ok(p) = c.get_pattern::<UIScrollItemPattern>() {
                        return p.scroll_into_view().map_err(err);
                    }
                    return Ok(());
                }
            }
        }
        let p = e.get_pattern::<UIScrollItemPattern>().map_err(|_| {
            BackendError::Unsupported(
                "this element has no ScrollItem pattern, so it cannot be scrolled into view".into(),
            )
        })?;
        p.scroll_into_view().map_err(err)
    }

    /// PrintWindow of the element's top-level window, cut to the element's bounds (for a
    /// window, its own bounds).
    fn capture(&mut self, node: &NodeId, _kind: CaptureKind) -> Result<Image, BackendError> {
        let bounds = self.info(node)?.bounds.ok_or_else(|| BackendError::Other("the element has no bounds".into()))?;
        let element = self.element(node)?.clone();
        let hwnd = self.top_level_window(&element)?;
        crate::capture::capture(hwnd, bounds)
    }
}

/// Keys of one chord in a single `SendInput` call, as a person's keyboard delivers them: with
/// no interval, the crate hands all the events of a key group to one `SendInput`. Its default
/// sends each key down and up on its own with 50 ms between them: 200 ms for `Mod+End`, which
/// made every `press` the slowest part of its step.
fn keyboard() -> Keyboard {
    Keyboard::new().interval(0)
}

/// Pick `option` in a closed drop-down list combobox with Home and Down, reading its value
/// after each key. Each key selects an item, as a person's would.
fn keyboard_select(e: &UIElement, option: &str) -> Result<ActionResult, BackendError> {
    let value = e
        .get_pattern::<UIValuePattern>()
        .map_err(|_| BackendError::Unsupported("this combobox has no Value pattern to read its choice".into()))?;
    let read = || value.get_value().unwrap_or_default();
    let original = read();
    if original == option {
        return Ok(ActionResult { route: ActionRoute::ForegroundInput, effect: Effect::Confirmed });
    }
    e.set_focus().map_err(err)?;
    let keyboard = keyboard();
    let press = |k: &str| keyboard.send_keys(k).map_err(|e| BackendError::Other(format!("SendInput: {e}")));
    // Wait for the combobox to show a value other than `before`.
    let changed = |before: &str| -> String {
        let mut now = read();
        settles(|| {
            now = read();
            now != before
        });
        now
    };
    press("{home}")?;
    // Home on the first item changes nothing, so give it a moment instead of waiting for a change.
    std::thread::sleep(Duration::from_millis(150));
    let mut seen = vec![read()];
    while seen.last().map(String::as_str) != Some(option) {
        let last = seen.last().cloned().unwrap_or_default();
        press("{down}")?;
        let now = changed(&last);
        if now == last {
            // The last item: put the original choice back and report what exists.
            press("{home}")?;
            std::thread::sleep(Duration::from_millis(150));
            let mut current = read();
            while current != original && !current.is_empty() {
                press("{down}")?;
                let next = changed(&current);
                if next == current {
                    break;
                }
                current = next;
            }
            return Err(BackendError::NoSuchOption {
                option: option.to_string(),
                options: seen.iter().map(|n| n.to_string()).collect(),
            });
        }
        seen.push(now);
    }
    Ok(ActionResult { route: ActionRoute::ForegroundInput, effect: Effect::Confirmed })
}

enum Opener {
    Pattern(UIExpandCollapsePattern),
    Button(UIElement),
}

impl Opener {
    fn is_open(&self) -> Option<bool> {
        match self {
            Opener::Pattern(p) => expand_state(p),
            Opener::Button(b) => b.get_name().ok().map(|n| n == "Close"),
        }
    }

    fn set(&self, open: bool) -> Result<(), BackendError> {
        match self {
            Opener::Pattern(p) if open => p.expand().map_err(err),
            Opener::Pattern(p) => p.collapse().map_err(err),
            Opener::Button(b) => b.get_pattern::<UIInvokePattern>().map_err(err)?.invoke().map_err(err),
        }
    }
}

/// Window classes that host a XAML popup (a menu or flyout) outside its app's window:
/// WinUI 3, and UWP or XAML Islands.
const XAML_POPUP_CLASSES: &[&str] = &["Microsoft.UI.Content.PopupWindowSiteBridge", "Xaml_WindowedPopupClass"];

fn is_xaml_popup(hwnd: HWND) -> bool {
    let mut class = [0u16; 64];
    let n = unsafe { GetClassNameW(hwnd, &mut class) };
    n > 0 && XAML_POPUP_CLASSES.contains(&String::from_utf16_lossy(&class[..n as usize]).as_str())
}

/// The root of an open XAML popup (a context menu or flyout): it reports itself offscreen,
/// with empty bounds, while the menu under it is on screen.
fn is_xaml_popup_root(e: &UIElement) -> bool {
    cached_string(e, UIProperty::ClassName).as_deref() == Some("Popup")
        && cached_string(e, UIProperty::FrameworkId).as_deref() == Some("XAML")
}

/// The last window up the owner chain of a top-level window, or `None` when it has no owner.
///
/// GW_OWNER rather than GetAncestor(GA_ROOTOWNER): that one follows GetParent, which returns
/// the owner only for WS_POPUP windows, and WPF and most Win32 dialogs are not popups.
fn root_owner(hwnd: HWND) -> Option<HWND> {
    let mut owner = unsafe { GetWindow(hwnd, GW_OWNER) }.ok().filter(|h| !h.is_invalid())?;
    for _ in 0..MAX_DEPTH {
        match unsafe { GetWindow(owner, GW_OWNER) } {
            Ok(next) if !next.is_invalid() => owner = next,
            _ => break,
        }
    }
    Some(owner)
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

/// Fill a text box by typing, like a person: focus it, select all with Ctrl+A, then type
/// `text` as Unicode key events in one SendInput call. For boxes whose app only notices typed
/// input.
fn type_into(e: &UIElement, value: &UIValuePattern, text: &str) -> Result<ActionResult, BackendError> {
    e.set_focus().map_err(err)?;
    let key = |vk: VIRTUAL_KEY, scan: u16, flags: KEYBD_EVENT_FLAGS| INPUT {
        r#type: INPUT_KEYBOARD,
        Anonymous: INPUT_0 { ki: KEYBDINPUT { wVk: vk, wScan: scan, dwFlags: flags, time: 0, dwExtraInfo: 0 } },
    };
    let none = KEYBD_EVENT_FLAGS(0);
    let mut inputs = vec![
        key(VK_CONTROL, 0, none),
        key(VK_A, 0, none),
        key(VK_A, 0, KEYEVENTF_KEYUP),
        key(VK_CONTROL, 0, KEYEVENTF_KEYUP),
    ];
    for unit in text.encode_utf16() {
        inputs.push(key(VIRTUAL_KEY(0), unit, KEYEVENTF_UNICODE));
        inputs.push(key(VIRTUAL_KEY(0), unit, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP));
    }
    send(&inputs)?;
    let effect = if settles(|| value.get_value().is_ok_and(|v| same_text(&v, text))) {
        Effect::Confirmed
    } else if value.get_value().is_ok() {
        Effect::SuspectedNoop
    } else {
        Effect::Unverifiable
    };
    Ok(ActionResult { route: ActionRoute::ForegroundInput, effect })
}

/// Send `inputs` in one SendInput call, so no other input comes in between.
fn send(inputs: &[INPUT]) -> Result<(), BackendError> {
    let sent = unsafe { SendInput(inputs, std::mem::size_of::<INPUT>() as i32) };
    if sent as usize != inputs.len() {
        return Err(BackendError::Other(format!(
            "SendInput delivered {sent} of {} input events; is the desktop locked, or the app elevated?",
            inputs.len()
        )));
    }
    Ok(())
}

/// `chord` in the `send_keys` syntax of the uiautomation crate: `Mod+S` -> `{CTRL}s`,
/// `Shift+Tab` -> `{SHIFT}{TAB}`. Core parses the chord (ADR 0005).
fn to_send_keys(chord: &Chord) -> Result<String, BackendError> {
    let m = chord.modifiers;
    let mut out: String = [(m.control, "{CTRL}"), (m.alt, "{ALT}"), (m.shift, "{SHIFT}"), (m.meta, "{WIN}")]
        .iter()
        .filter(|(on, _)| *on)
        .map(|(_, k)| *k)
        .collect();
    match chord.key {
        // Characters the syntax uses for itself are escaped as `{(}`.
        Key::Char(c @ ('{' | '}' | '(' | ')')) => out.push_str(&format!("{{{c}}}")),
        Key::Char(c) => out.push(c),
        Key::Named(n) => {
            let name = match n {
                NamedKey::Enter => "ENTER".to_string(),
                NamedKey::Tab => "TAB".to_string(),
                NamedKey::Escape => "ESC".to_string(),
                NamedKey::Backspace => "BACKSPACE".to_string(),
                NamedKey::Delete => "DELETE".to_string(),
                NamedKey::Insert => "INSERT".to_string(),
                NamedKey::Space => "SPACE".to_string(),
                NamedKey::Home => "HOME".to_string(),
                NamedKey::End => "END".to_string(),
                NamedKey::PageUp => "PAGEUP".to_string(),
                NamedKey::PageDown => "PAGEDOWN".to_string(),
                NamedKey::ArrowLeft => "LEFT".to_string(),
                NamedKey::ArrowUp => "UP".to_string(),
                NamedKey::ArrowRight => "RIGHT".to_string(),
                NamedKey::ArrowDown => "DOWN".to_string(),
                NamedKey::F(n) => format!("F{n}"),
                NamedKey::ContextMenu => {
                    return Err(BackendError::Unsupported("the Windows backend cannot press ContextMenu yet".into()))
                }
            };
            out.push_str(&format!("{{{name}}}"));
        }
    }
    Ok(out)
}

#[cfg(test)]
mod tests {
    use pantomima_core::{Chord, ModKey};

    use super::{same_text, to_send_keys};

    fn keys(s: &str) -> String {
        to_send_keys(&Chord::parse(s, ModKey::Control).unwrap()).unwrap()
    }

    #[test]
    fn translates_chords() {
        assert_eq!(keys("Mod+S"), "{CTRL}s");
        assert_eq!(keys("Enter"), "{ENTER}");
        assert_eq!(keys("Shift+Tab"), "{SHIFT}{TAB}");
        assert_eq!(keys("ArrowDown"), "{DOWN}");
        assert_eq!(keys("Alt+F4"), "{ALT}{F4}");
        assert_eq!(keys("Mod+("), "{CTRL}{(}");
        assert_eq!(keys("A"), "A");
    }

    #[test]
    fn line_breaks_do_not_count() {
        assert!(same_text("Hello\rline two\r", "Hello\r\nline two"));
        assert!(same_text("a\r\nb", "a\nb"));
        assert!(!same_text("a b", "a\nb"));
        assert!(!same_text("", "x"));
    }
}
