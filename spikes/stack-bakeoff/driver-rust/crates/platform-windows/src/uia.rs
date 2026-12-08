//! UI Automation through the `windows` crate: one cache request per read, patterns per action.

use std::time::Duration;

use spike_model::{Bounds, Prop, Role};
use spike_ports::{NodeId, NodeTable, PResult, Pid, PlatformError, PlatformErrorKind, PropSet, RawNode, ReadSpec};
use windows::core::{Interface, BOOL, BSTR, HRESULT};
use windows::Win32::System::Com::{CoCreateInstance, CoInitializeEx, CLSCTX_INPROC_SERVER, COINIT_MULTITHREADED};
use windows::Win32::System::Variant::{VARIANT, VT_BSTR, VT_I4};
use windows::Win32::UI::Accessibility::{
    CUIAutomation, CUIAutomation8, IUIAutomation, IUIAutomation2, IUIAutomationCacheRequest, IUIAutomationCondition,
    IUIAutomationElement, TreeScope_Children, TreeScope_Element, TreeScope_Subtree, UIA_AutomationIdPropertyId,
    UIA_BoundingRectanglePropertyId, UIA_ControlTypePropertyId, UIA_HasKeyboardFocusPropertyId,
    UIA_IsEnabledPropertyId, UIA_IsOffscreenPropertyId, UIA_NamePropertyId, UIA_ProcessIdPropertyId,
    UIA_ToggleToggleStatePropertyId, UIA_ValueValuePropertyId, UIA_PATTERN_ID, UIA_PROPERTY_ID,
};

use crate::roles::role_of;

const UIA_E_ELEMENTNOTENABLED: HRESULT = HRESULT(0x8004_0200_u32 as i32);
const UIA_E_ELEMENTNOTAVAILABLE: HRESULT = HRESULT(0x8004_0201_u32 as i32);
const UIA_E_NOTSUPPORTED: HRESULT = HRESULT(0x8004_0204_u32 as i32);
const UIA_E_TIMEOUT: HRESULT = HRESULT(0x8013_1505_u32 as i32);
const UIA_E_INVALIDOPERATION: HRESULT = HRESULT(0x8013_1509_u32 as i32);
const RPC_E_CALL_REJECTED: HRESULT = HRESULT(0x8001_0001_u32 as i32);
const RPC_E_SERVERCALL_RETRYLATER: HRESULT = HRESULT(0x8001_010A_u32 as i32);
const RPC_E_DISCONNECTED: HRESULT = HRESULT(0x8001_0108_u32 as i32);
const CO_E_OBJNOTCONNECTED: HRESULT = HRESULT(0x8004_01FD_u32 as i32);
const RPC_S_SERVER_UNAVAILABLE: HRESULT = HRESULT(0x8007_06BA_u32 as i32);

/// A UIA or COM failure in port terms. A busy app (timeout, call rejected) is `Busy`, which the
/// engine retries until its deadline.
pub fn error(context: &str, e: &windows::core::Error) -> PlatformError {
    let kind = match e.code() {
        UIA_E_TIMEOUT | RPC_E_CALL_REJECTED | RPC_E_SERVERCALL_RETRYLATER => PlatformErrorKind::Busy,
        UIA_E_ELEMENTNOTAVAILABLE | RPC_E_DISCONNECTED | CO_E_OBJNOTCONNECTED | RPC_S_SERVER_UNAVAILABLE => {
            PlatformErrorKind::ElementGone
        }
        UIA_E_ELEMENTNOTENABLED | UIA_E_INVALIDOPERATION => PlatformErrorKind::NotActionable,
        UIA_E_NOTSUPPORTED => PlatformErrorKind::NoRoute,
        _ => PlatformErrorKind::Failed,
    };
    PlatformError::new(kind, format!("{context}: {e} ({:#010x})", e.code().0 as u32))
}

fn string(b: windows::core::Result<BSTR>) -> Option<String> {
    b.ok().map(|b| b.to_string())
}

fn flag(b: windows::core::Result<BOOL>) -> Option<bool> {
    b.ok().map(|b| b.as_bool())
}

/// A string VARIANT; `None` for UIA's "not supported" value (an IUnknown) or anything else.
fn variant_string(v: &VARIANT) -> Option<String> {
    if v.vt() != VT_BSTR {
        return None;
    }
    // SAFETY: vt says the union holds a BSTR.
    let b: &BSTR = unsafe { &v.Anonymous.Anonymous.Anonymous.bstrVal };
    Some(b.to_string())
}

fn variant_i32(v: &VARIANT) -> Option<i32> {
    if v.vt() != VT_I4 {
        return None;
    }
    // SAFETY: vt says the union holds an i32.
    Some(unsafe { v.Anonymous.Anonymous.Anonymous.lVal })
}

pub struct Uia {
    automation: IUIAutomation,
    /// Windows 8+: lets the timeouts follow the caller's deadline.
    automation2: Option<IUIAutomation2>,
    control_view: IUIAutomationCondition,
    /// The last timeout set, to skip setting it again.
    timeout_ms: u32,
}

impl Uia {
    /// COM is initialized as multithreaded (MTA) on the calling thread, where UIA interfaces are
    /// free-threaded and calls do not need a message pump.
    pub fn connect() -> PResult<Uia> {
        // SAFETY: plain COM calls; S_FALSE (already initialized) is fine.
        unsafe {
            let hr = CoInitializeEx(None, COINIT_MULTITHREADED);
            if hr.is_err() {
                return Err(error("CoInitializeEx", &windows::core::Error::from(hr)));
            }
            let automation: IUIAutomation = match CoCreateInstance(&CUIAutomation8, None, CLSCTX_INPROC_SERVER) {
                Ok(a) => a,
                Err(_) => CoCreateInstance(&CUIAutomation, None, CLSCTX_INPROC_SERVER)
                    .map_err(|e| error("cannot create CUIAutomation", &e))?,
            };
            let automation2 = automation.cast::<IUIAutomation2>().ok();
            let control_view = automation.ControlViewCondition().map_err(|e| error("ControlViewCondition", &e))?;
            Ok(Uia { automation, automation2, control_view, timeout_ms: 0 })
        }
    }

    /// Bound every following UIA call by what is left of the caller's deadline.
    pub fn set_budget(&mut self, budget: Duration) {
        let ms = u32::try_from(budget.as_millis()).unwrap_or(u32::MAX).max(100);
        if ms == self.timeout_ms {
            return;
        }
        if let Some(a2) = &self.automation2 {
            // SAFETY: plain COM calls on a live interface.
            unsafe {
                let _ = a2.SetConnectionTimeout(ms);
                let _ = a2.SetTransactionTimeout(ms);
            }
            self.timeout_ms = ms;
        }
    }

    /// A cache request for the asked properties only (ControlType always, for roles), over the
    /// control view.
    fn cache_request(&self, props: PropSet, scope_subtree: bool) -> PResult<IUIAutomationCacheRequest> {
        let mut ids: Vec<UIA_PROPERTY_ID> = vec![UIA_ControlTypePropertyId];
        for (prop, id) in [
            (Prop::Name, UIA_NamePropertyId),
            (Prop::TestId, UIA_AutomationIdPropertyId),
            (Prop::Value, UIA_ValueValuePropertyId),
            (Prop::Enabled, UIA_IsEnabledPropertyId),
            (Prop::Checked, UIA_ToggleToggleStatePropertyId),
            (Prop::Bounds, UIA_BoundingRectanglePropertyId),
            (Prop::Focused, UIA_HasKeyboardFocusPropertyId),
            (Prop::Offscreen, UIA_IsOffscreenPropertyId),
        ] {
            if props.contains(prop) {
                ids.push(id);
            }
        }
        // A text element's value is its Name.
        if props.contains(Prop::Value) && !props.contains(Prop::Name) {
            ids.push(UIA_NamePropertyId);
        }
        let fail = |e: windows::core::Error| error("cache request", &e);
        // SAFETY: plain COM calls on live interfaces.
        unsafe {
            let request = self.automation.CreateCacheRequest().map_err(fail)?;
            for id in ids {
                request.AddProperty(id).map_err(fail)?;
            }
            request.SetTreeScope(if scope_subtree { TreeScope_Subtree } else { TreeScope_Element }).map_err(fail)?;
            request.SetTreeFilter(&self.control_view).map_err(fail)?;
            Ok(request)
        }
    }

    /// The app's top-level windows: the desktop's children with its process id.
    fn top_level(&self, pid: Pid) -> PResult<Vec<IUIAutomationElement>> {
        // SAFETY: plain COM calls on live interfaces.
        unsafe {
            let root = self.automation.GetRootElement().map_err(|e| error("GetRootElement", &e))?;
            let condition = self
                .automation
                .CreatePropertyCondition(UIA_ProcessIdPropertyId, &VARIANT::from(pid as i32))
                .map_err(|e| error("CreatePropertyCondition", &e))?;
            let found = root.FindAll(TreeScope_Children, &condition).map_err(|e| error("FindAll windows", &e))?;
            let n = found.Length().map_err(|e| error("FindAll windows", &e))?;
            Ok((0..n).filter_map(|i| found.GetElement(i).ok()).collect())
        }
    }

    /// Every top-level window of `pid` with its subtree: one `BuildUpdatedCache` per window.
    pub fn read(
        &self,
        pid: Pid,
        spec: &ReadSpec,
        table: &mut NodeTable<IUIAutomationElement>,
    ) -> PResult<Vec<RawNode>> {
        let request = self.cache_request(spec.props, spec.max_depth != Some(0))?;
        let generation = table.begin(pid, spec.keep);
        let mut left = spec.max_nodes.unwrap_or(usize::MAX);
        let mut out = Vec::new();
        for window in self.top_level(pid)? {
            if left == 0 {
                break;
            }
            // SAFETY: plain COM call on a live interface.
            let cached = match unsafe { window.BuildUpdatedCache(&request) } {
                Ok(c) => c,
                // A window that closed since FindAll is simply not there any more.
                Err(e) if e.code() == UIA_E_ELEMENTNOTAVAILABLE => continue,
                Err(e) => return Err(error("BuildUpdatedCache", &e)),
            };
            let mut walk = Walk { props: spec.props, max_depth: spec.max_depth, generation, table, left: &mut left };
            if let Some(n) = walk.node(cached, 0) {
                out.push(n);
            }
        }
        Ok(out)
    }

    pub fn pattern<T: Interface>(element: &IUIAutomationElement, id: UIA_PATTERN_ID) -> PResult<Option<T>> {
        // SAFETY: plain COM call on a live interface.
        match unsafe { element.GetCurrentPatternAs::<T>(id) } {
            Ok(p) => Ok(Some(p)),
            // S_OK with a null pattern: the element does not support it.
            Err(e) if e.code() == HRESULT(0) => Ok(None),
            Err(e) if e.code() == UIA_E_NOTSUPPORTED => Ok(None),
            Err(e) => Err(error("GetCurrentPattern", &e)),
        }
    }
}

/// Turning one window's cached subtree into RawNodes. Local only: no cross-process calls.
struct Walk<'a> {
    props: PropSet,
    max_depth: Option<u32>,
    generation: u32,
    table: &'a mut NodeTable<IUIAutomationElement>,
    left: &'a mut usize,
}

impl Walk<'_> {
    fn node(&mut self, e: IUIAutomationElement, depth: u32) -> Option<RawNode> {
        if *self.left == 0 {
            return None;
        }
        *self.left -= 1;
        let n = self.read_cached(&e)?;
        let id = self.table.push(self.generation, e.clone())?;
        let mut n = RawNode { id, ..n };
        if self.max_depth.is_none_or(|d| depth < d) {
            // SAFETY: plain COM calls; cached children are local, no IPC.
            let kids = unsafe { e.GetCachedChildren() }.ok();
            if let Some(kids) = kids {
                let len = unsafe { kids.Length() }.unwrap_or(0);
                for i in 0..len {
                    if let Ok(child) = unsafe { kids.GetElement(i) } {
                        if let Some(c) = self.node(child, depth + 1) {
                            n.children.push(c);
                        }
                    }
                }
            }
        }
        Some(n)
    }

    /// The cached properties of one element; `None` when it has no control type (gone).
    fn read_cached(&self, e: &IUIAutomationElement) -> Option<RawNode> {
        let has = |p| self.props.contains(p);
        // SAFETY: Cached* read the element's local cache.
        unsafe {
            let role = role_of(e.CachedControlType().ok()?.0);
            let mut n = RawNode::bare(NodeId { generation: 0, index: 0 }, role);
            let name = if has(Prop::Name) || has(Prop::Value) { string(e.CachedName()) } else { None };
            if has(Prop::Value) {
                n.value = if role == Role::Text {
                    name.clone()
                } else {
                    e.GetCachedPropertyValue(UIA_ValueValuePropertyId).ok().as_ref().and_then(variant_string)
                };
            }
            if has(Prop::Name) {
                n.name = name;
            }
            if has(Prop::TestId) {
                n.test_id = string(e.CachedAutomationId()).filter(|s| !s.is_empty());
            }
            if has(Prop::Enabled) {
                n.enabled = flag(e.CachedIsEnabled());
            }
            if has(Prop::Checked) {
                // 0 off, 1 on, 2 indeterminate (left out); absent without TogglePattern.
                n.checked = e
                    .GetCachedPropertyValue(UIA_ToggleToggleStatePropertyId)
                    .ok()
                    .as_ref()
                    .and_then(variant_i32)
                    .and_then(|s| (s != 2).then_some(s == 1));
            }
            if has(Prop::Bounds) {
                n.bounds = e.CachedBoundingRectangle().ok().map(|r| Bounds {
                    x: f64::from(r.left),
                    y: f64::from(r.top),
                    w: f64::from(r.right - r.left),
                    h: f64::from(r.bottom - r.top),
                });
            }
            if has(Prop::Focused) {
                n.focused = flag(e.CachedHasKeyboardFocus());
            }
            if has(Prop::Offscreen) {
                n.offscreen = flag(e.CachedIsOffscreen());
            }
            Some(n)
        }
    }
}
