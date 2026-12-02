use std::collections::{BTreeSet, HashMap};

use accessibility::{AXAttribute, AXUIElement};
use accessibility_sys::{kAXErrorCannotComplete, kAXErrorInvalidUIElement, pid_t};
use core_foundation::array::{CFArray, CFArrayRef};
use core_foundation::base::{CFHash, CFType, TCFType};
use core_foundation::boolean::CFBoolean;
use core_foundation::dictionary::CFDictionary;
use core_foundation::number::CFNumber;
use core_foundation::string::{CFString, CFStringRef};
use pantomima_core::{Action, Backend, BackendError, NodeId};
use pantomima_protocol::{ActionResult, ActionRoute, Effect, ElementInfo, Role, States};

use crate::roles::map_role;

#[link(name = "ApplicationServices", kind = "framework")]
extern "C" {
    fn AXIsProcessTrusted() -> bool;
}

#[link(name = "CoreGraphics", kind = "framework")]
extern "C" {
    fn CGWindowListCopyWindowInfo(option: u32, relative_to_window: u32) -> CFArrayRef;
    static kCGWindowOwnerPID: CFStringRef;
    static kCGWindowLayer: CFStringRef;
}

const LIST_ALL: u32 = 0;
const EXCLUDE_DESKTOP_ELEMENTS: u32 = 1 << 4;

/// Seconds an unresponsive app may take before a call fails.
const MESSAGING_TIMEOUT: f32 = 2.0;

/// Actions that mean "click", in order of preference.
const CLICK_ACTIONS: &[&str] = &["AXPress", "AXPick", "AXConfirm", "AXOpen"];

/// Elements are keyed by CFHash; equal hashes are told apart with CFEqual.
pub struct AxBackend {
    elements: HashMap<u64, Vec<AXUIElement>>,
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

fn raw_attr(e: &AXUIElement, name: &'static str) -> Option<CFType> {
    e.attribute(&AXAttribute::new(&CFString::from_static_string(name))).ok()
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
        Ok(AxBackend { elements: HashMap::new() })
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

fn string_attr(e: &AXUIElement, name: &'static str) -> Option<String> {
    raw_attr(e, name).and_then(|v| v.downcast::<CFString>()).map(|s| s.to_string())
}

fn bool_attr(e: &AXUIElement, name: &'static str) -> Option<bool> {
    raw_attr(e, name).and_then(|v| v.downcast::<CFBoolean>()).map(bool::from)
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
        let ax_role = e.attribute(&AXAttribute::role()).map_err(err)?.to_string();
        let subrole = string_attr(e, "AXSubrole");
        let role = map_role(&ax_role, subrole.as_deref());

        let raw_value = e.attribute(&AXAttribute::value()).ok();
        let value_string = raw_value.as_ref().and_then(|v| v.downcast::<CFString>()).map(|s| s.to_string());
        let value_number = raw_value.as_ref().and_then(|v| v.downcast::<CFNumber>()).and_then(|n| n.to_i64());

        let title = string_attr(e, "AXTitle").filter(|s| !s.is_empty());
        let description = string_attr(e, "AXDescription").filter(|s| !s.is_empty());
        let name = title
            .or(description)
            .or_else(|| if role == Role::Text { value_string.clone() } else { None })
            .unwrap_or_default();

        let checked = matches!(role, Role::Checkbox | Role::Radio).then(|| value_number == Some(1));
        let value = if role == Role::Textbox || role == Role::Combobox { value_string } else { None };
        let visible = role != Role::Window || !bool_attr(e, "AXMinimized").unwrap_or(false);

        Ok(ElementInfo {
            role,
            name,
            value,
            test_id: string_attr(e, "AXIdentifier").filter(|s| !s.is_empty()),
            native_role: Some(match &subrole {
                Some(s) => format!("{ax_role}/{s}"),
                None => ax_role.clone(),
            }),
            pid: element_pid(e),
            states: States {
                visible,
                enabled: bool_attr(e, "AXEnabled").unwrap_or(true),
                focused: bool_attr(e, "AXFocused").unwrap_or(false),
                checked,
                expanded: bool_attr(e, "AXExpanded"),
                selected: bool_attr(e, "AXSelected").unwrap_or(false),
            },
            bounds: None,
        })
    }

    fn perform(&mut self, node: &NodeId, action: &Action) -> Result<ActionResult, BackendError> {
        let e = self.element(node)?.clone();
        match action {
            Action::Click => {
                let names: Vec<String> = e.action_names().map_err(err)?.iter().map(|n| n.to_string()).collect();
                let chosen = CLICK_ACTIONS.iter().find(|a| names.iter().any(|n| n == *a)).ok_or_else(|| {
                    BackendError::Unsupported(format!(
                        "this element has no press action (it offers {names:?}); pointer input is not implemented yet"
                    ))
                })?;
                e.perform_action(&CFString::from_static_string(chosen)).map_err(err)?;
                Ok(ActionResult { route: ActionRoute::Semantic, effect: Effect::Unverifiable })
            }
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
            Action::Press(_) => Err(BackendError::Unsupported(
                "key presses on macOS need scoped CGEvents, which are not implemented yet".into(),
            )),
        }
    }
}

fn element_pid(e: &AXUIElement) -> Option<u32> {
    let mut pid: pid_t = 0;
    let status = unsafe { accessibility_sys::AXUIElementGetPid(e.as_concrete_TypeRef(), &mut pid) };
    (status == 0 && pid > 0).then_some(pid as u32)
}
