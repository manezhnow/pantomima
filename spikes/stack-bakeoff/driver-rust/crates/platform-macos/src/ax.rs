//! Thin, typed access to the AX API (HIServices, through `objc2-application-services`).

use std::ffi::c_void;
use std::ptr::NonNull;
use std::time::Duration;

use objc2_application_services::{AXCopyMultipleAttributeOptions, AXError, AXUIElement, AXValue, AXValueType};
use objc2_core_foundation::{CFArray, CFBoolean, CFNumber, CFRetained, CFString, CFType, CGPoint, CGSize};
use spike_model::Bounds;
use spike_ports::{PlatformError, PlatformErrorKind};

pub type Element = CFRetained<AXUIElement>;

#[link(name = "ApplicationServices", kind = "framework")]
extern "C" {
    /// Private but long-stable: the CGWindowID behind a window element.
    fn _AXUIElementGetWindow(element: *const c_void, window_id: *mut u32) -> i32;
}

pub const ACCESSIBILITY_HINT: &str = "allow the process that runs pantomima-spike (your terminal or IDE) in \
     System Settings > Privacy & Security > Accessibility";

/// An AX failure in port terms. `CannotComplete` (the app did not answer in time) is `Busy`.
pub fn error(context: &str, code: AXError) -> PlatformError {
    let kind = if code == AXError::CannotComplete {
        PlatformErrorKind::Busy
    } else if code == AXError::InvalidUIElement || code == AXError::IllegalArgument {
        PlatformErrorKind::ElementGone
    } else if code == AXError::ActionUnsupported || code == AXError::AttributeUnsupported {
        PlatformErrorKind::NoRoute
    } else if code == AXError::APIDisabled {
        PlatformErrorKind::NotPermitted
    } else {
        PlatformErrorKind::Failed
    };
    let e = PlatformError::new(kind, format!("{context}: AXError {}", code.0));
    if kind == PlatformErrorKind::NotPermitted {
        e.with_hint(ACCESSIBILITY_HINT)
    } else {
        e
    }
}

pub fn trusted() -> bool {
    // SAFETY: no arguments, no preconditions.
    unsafe { objc2_application_services::AXIsProcessTrusted() }
}

pub fn not_trusted() -> PlatformError {
    PlatformError::new(PlatformErrorKind::NotPermitted, "this process is not trusted for Accessibility")
        .with_hint(ACCESSIBILITY_HINT)
}

/// Bound every AX call this process makes by what is left of the caller's deadline.
pub fn set_timeout(budget: Duration) {
    let seconds = budget.as_secs_f32().max(0.1);
    // SAFETY: the system-wide element sets the timeout for this whole process.
    unsafe {
        let system = AXUIElement::new_system_wide();
        let _ = system.set_messaging_timeout(seconds);
    }
}

pub fn application(pid: u32) -> Element {
    // SAFETY: any pid is accepted; a dead one fails later calls.
    unsafe { AXUIElement::new_application(pid as libc::pid_t) }
}

pub fn name(s: &str) -> CFRetained<CFString> {
    CFString::from_str(s)
}

fn is_ax_error_value(v: &CFType) -> bool {
    v.downcast_ref::<AXValue>()
        // SAFETY: a live AXValue.
        .is_some_and(|v| unsafe { v.r#type() } == AXValueType::AXError)
}

/// One attribute. Missing (no value, unsupported) is `Ok(None)`.
pub fn copy(e: &AXUIElement, attribute: &str) -> Result<Option<CFRetained<CFType>>, AXError> {
    let mut out: *const CFType = std::ptr::null();
    // SAFETY: `out` is a valid out pointer; on success it holds a +1 reference we take over.
    let code = unsafe { e.copy_attribute_value(&name(attribute), NonNull::from(&mut out)) };
    if code == AXError::Success {
        // SAFETY: a +1 reference from a Copy function.
        Ok(NonNull::new(out.cast_mut()).map(|p| unsafe { CFRetained::from_raw(p) }))
    } else if code == AXError::NoValue || code == AXError::AttributeUnsupported {
        Ok(None)
    } else {
        Err(code)
    }
}

/// Many attributes in one round trip. A missing attribute is `None` in its slot.
pub fn copy_many(e: &AXUIElement, names: &CFArray<CFString>) -> Result<Vec<Option<CFRetained<CFType>>>, AXError> {
    let mut out: *const CFArray = std::ptr::null();
    // SAFETY: `names` is an array of CFStrings; `out` a valid out pointer to a +1 array.
    let code = unsafe {
        e.copy_multiple_attribute_values(
            names.as_opaque(),
            AXCopyMultipleAttributeOptions::empty(),
            NonNull::from(&mut out),
        )
    };
    if code != AXError::Success {
        return Err(code);
    }
    let Some(ptr) = NonNull::new(out.cast_mut()) else {
        return Err(AXError::InvalidUIElement);
    };
    // SAFETY: a +1 array whose elements are CF objects.
    let values: CFRetained<CFArray<CFType>> = unsafe { CFRetained::cast_unchecked(CFRetained::from_raw(ptr)) };
    Ok(values.iter().map(|v| (!is_ax_error_value(&v)).then_some(v)).collect())
}

pub fn elements(v: &CFType) -> Vec<Element> {
    let Some(array) = v.downcast_ref::<CFArray>() else { return Vec::new() };
    // SAFETY: an array of CF objects; each is checked to be an AXUIElement before use.
    let array: &CFArray<CFType> = unsafe { array.cast_unchecked() };
    array.iter().filter_map(|item| item.downcast::<AXUIElement>().ok()).collect()
}

pub fn string(v: &CFType) -> Option<String> {
    if let Some(s) = v.downcast_ref::<CFString>() {
        return Some(s.to_string());
    }
    let n = v.downcast_ref::<CFNumber>()?;
    match n.as_i64() {
        Some(i) if n.as_f64().is_some_and(|f| f == i as f64) => Some(i.to_string()),
        _ => n.as_f64().map(|f| f.to_string()),
    }
}

pub fn boolean(v: &CFType) -> Option<bool> {
    if let Some(b) = v.downcast_ref::<CFBoolean>() {
        return Some(b.as_bool());
    }
    v.downcast_ref::<CFNumber>().and_then(|n| n.as_i64()).map(|i| i != 0)
}

pub fn integer(v: &CFType) -> Option<i64> {
    v.downcast_ref::<CFNumber>().and_then(|n| n.as_i64())
}

fn ax_value<T: Default>(v: &CFType, kind: AXValueType) -> Option<T> {
    let v = v.downcast_ref::<AXValue>()?;
    let mut out = T::default();
    // SAFETY: the type is checked first, so the value written is a T.
    let ok = unsafe { v.r#type() == kind && v.value(kind, NonNull::from(&mut out).cast()) };
    ok.then_some(out)
}

pub fn bounds(position: Option<&CFType>, size: Option<&CFType>) -> Option<Bounds> {
    let p: CGPoint = ax_value(position?, AXValueType::CGPoint)?;
    let s: CGSize = ax_value(size?, AXValueType::CGSize)?;
    Some(Bounds { x: p.x, y: p.y, w: s.width, h: s.height })
}

pub fn action_names(e: &AXUIElement) -> Result<Vec<String>, AXError> {
    let mut out: *const CFArray = std::ptr::null();
    // SAFETY: a valid out pointer to a +1 array of CFStrings.
    let code = unsafe { e.copy_action_names(NonNull::from(&mut out)) };
    if code != AXError::Success {
        return Err(code);
    }
    let Some(ptr) = NonNull::new(out.cast_mut()) else { return Ok(Vec::new()) };
    // SAFETY: a +1 array of CF objects.
    let names: CFRetained<CFArray<CFType>> = unsafe { CFRetained::cast_unchecked(CFRetained::from_raw(ptr)) };
    Ok(names.iter().filter_map(|n| n.downcast_ref::<CFString>().map(|s| s.to_string())).collect())
}

pub fn perform(e: &AXUIElement, action: &str) -> AXError {
    // SAFETY: a live element and a CFString.
    unsafe { e.perform_action(&name(action)) }
}

pub fn settable(e: &AXUIElement, attribute: &str) -> bool {
    let mut out: u8 = 0;
    // SAFETY: a valid out pointer.
    let code = unsafe { e.is_attribute_settable(&name(attribute), NonNull::from(&mut out)) };
    code == AXError::Success && out != 0
}

pub fn set(e: &AXUIElement, attribute: &str, value: &CFType) -> AXError {
    // SAFETY: a live element, a CFString and a CF value.
    unsafe { e.set_attribute_value(&name(attribute), value) }
}

pub fn pid_of(e: &AXUIElement) -> Option<u32> {
    let mut pid: libc::pid_t = 0;
    // SAFETY: a valid out pointer.
    let code = unsafe { e.pid(NonNull::from(&mut pid)) };
    (code == AXError::Success && pid > 0).then_some(pid as u32)
}

pub fn window_id(e: &AXUIElement) -> Option<u32> {
    let mut id = 0u32;
    // SAFETY: a live element and a valid out pointer.
    let code = unsafe { _AXUIElementGetWindow((e as *const AXUIElement).cast(), &mut id) };
    (code == 0 && id != 0).then_some(id)
}
