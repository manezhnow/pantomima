use std::collections::HashMap;

use pantomima_core::{Action, Backend, BackendError, NodeId};
use pantomima_protocol::{ActionResult, ActionRoute, Effect, ElementInfo, Rect, States};
use uiautomation::inputs::Keyboard;
use uiautomation::patterns::{
    UIExpandCollapsePattern, UIInvokePattern, UISelectionItemPattern, UITogglePattern, UIValuePattern,
};
use uiautomation::types::{ExpandCollapseState, ToggleState};
use uiautomation::{UIAutomation, UIElement, UITreeWalker};

use crate::roles::map_control_type;

pub struct UiaBackend {
    automation: UIAutomation,
    walker: UITreeWalker,
    /// Elements seen so far, by runtime id.
    elements: HashMap<String, UIElement>,
}

// The driver uses its backend from one thread at a time, and `UIAutomation::new`
// initializes COM as multithreaded (MTA), where UIA interfaces are free-threaded.
unsafe impl Send for UiaBackend {}

fn err(e: uiautomation::Error) -> BackendError {
    // UIA_E_ELEMENTNOTAVAILABLE (0x80040201): the element is gone.
    if e.code() == 0x80040201u32 as i32 {
        BackendError::Gone
    } else {
        BackendError::Other(format!("UI Automation: {e}"))
    }
}

impl UiaBackend {
    pub fn connect() -> Result<Self, BackendError> {
        let automation =
            UIAutomation::new().map_err(|e| BackendError::Other(format!("cannot start UI Automation: {e}")))?;
        let walker = automation.get_control_view_walker().map_err(err)?;
        Ok(UiaBackend { automation, walker, elements: HashMap::new() })
    }

    fn remember(&mut self, element: UIElement) -> Result<NodeId, BackendError> {
        let id = element.get_runtime_id().map_err(err)?.iter().map(|n| n.to_string()).collect::<Vec<_>>().join(".");
        self.elements.insert(id.clone(), element);
        Ok(NodeId(id))
    }

    fn element(&self, node: &NodeId) -> Result<&UIElement, BackendError> {
        self.elements.get(&node.0).ok_or(BackendError::Gone)
    }

    fn children_of(&mut self, parent: &UIElement) -> Result<Vec<NodeId>, BackendError> {
        let mut out = Vec::new();
        let mut next = self.walker.get_first_child(parent).ok();
        while let Some(child) = next {
            next = self.walker.get_next_sibling(&child).ok();
            if let Ok(id) = self.remember(child) {
                out.push(id);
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
        let e = self.element(node)?;
        let control_type = e.get_control_type().map_err(err)? as i32;
        let role = map_control_type(control_type);
        let name = e.get_name().map_err(err)?;
        let test_id = e.get_automation_id().ok().filter(|s| !s.is_empty());
        let value = e.get_pattern::<UIValuePattern>().and_then(|p| p.get_value()).ok();
        let checked =
            e.get_pattern::<UITogglePattern>().and_then(|p| p.get_toggle_state()).ok().map(|s| s == ToggleState::On);
        let expanded =
            e.get_pattern::<UIExpandCollapsePattern>().and_then(|p| p.get_state()).ok().and_then(|s| match s {
                ExpandCollapseState::LeafNode => None,
                ExpandCollapseState::Collapsed => Some(false),
                _ => Some(true),
            });
        let selected = e.get_pattern::<UISelectionItemPattern>().and_then(|p| p.is_selected()).unwrap_or(false);
        let bounds = e.get_bounding_rectangle().ok().map(|r| Rect {
            x: r.get_left() as f64,
            y: r.get_top() as f64,
            width: (r.get_right() - r.get_left()) as f64,
            height: (r.get_bottom() - r.get_top()) as f64,
        });
        Ok(ElementInfo {
            role,
            name,
            value,
            test_id,
            native_role: e.get_localized_control_type().ok().or_else(|| Some(format!("control type {control_type}"))),
            pid: e.get_process_id().ok().filter(|p| *p != 0),
            states: States {
                visible: !e.is_offscreen().unwrap_or(false),
                enabled: e.is_enabled().unwrap_or(true),
                focused: e.has_keyboard_focus().unwrap_or(false),
                checked,
                expanded,
                selected,
            },
            bounds,
        })
    }

    fn perform(&mut self, node: &NodeId, action: &Action) -> Result<ActionResult, BackendError> {
        let e = self.element(node)?.clone();
        let semantic = |effect| Ok(ActionResult { route: ActionRoute::Semantic, effect });
        match action {
            Action::Click => {
                // Checkboxes toggle; some (WinForms through the MSAA proxy) also expose
                // Invoke, which gives no way to confirm the result.
                let is_checkbox = e.get_control_type().map(|t| t as i32 == 50002).unwrap_or(false);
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
                Err(BackendError::Unsupported(
                    "this element has no Invoke, Toggle, SelectionItem or ExpandCollapse pattern; pointer input is not implemented yet".into(),
                ))
            }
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
                e.set_focus().map_err(err)?;
                Keyboard::new()
                    .send_keys(&to_send_keys(key))
                    .map_err(|e| BackendError::Other(format!("SendInput: {e}")))?;
                Ok(ActionResult { route: ActionRoute::ForegroundInput, effect: Effect::Unverifiable })
            }
        }
    }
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
