//! Recording: what a person does in an app, as actions with selectors.
//!
//! Backends listen to their platform's events (UI Automation events, AX
//! notifications, AT-SPI signals) and report raw [`UserEvent`]s. The engine turns
//! each into a click or a fill on a selector that matches the element and nothing
//! else, chosen the same way `inspect` chooses them.

use pantomima_protocol::{ErrorKind, RecordedAction, RecordedKind, Role};

use crate::backend::{BackendError, NodeId, UserEvent, UserEventKind};
use crate::engine::{EngineError, Session};
use crate::inspect::{suggest, Item};

#[derive(Debug, Clone, Default)]
pub struct RecordOptions {
    /// Ignore events in these processes, such as the terminal running the recorder.
    pub ignore_pids: Vec<u32>,
}

/// What a recording remembers between polls.
#[derive(Debug, Clone, Default)]
pub(crate) struct Recording {
    options: RecordOptions,
    /// The text last recorded for each field, by selector. Apps report a value
    /// as changed again when it did not (AppKit after a click elsewhere, for one).
    filled: std::collections::HashMap<String, String>,
}

impl Session {
    pub fn start_recording(&mut self, options: RecordOptions) -> Result<(), EngineError> {
        if self.recording.is_none() {
            self.backend.start_recording()?;
        }
        self.recording = Some(Recording { options, filled: Default::default() });
        Ok(())
    }

    pub fn stop_recording(&mut self) {
        if self.recording.take().is_some() {
            self.backend.stop_recording();
        }
    }

    /// Actions recorded since the last call, oldest first.
    pub fn recorded_actions(&mut self) -> Result<Vec<RecordedAction>, EngineError> {
        let Some(options) = self.recording.as_ref().map(|r| r.options.clone()) else {
            return Err(EngineError::new(ErrorKind::InvalidParams, "not recording").hint("call recorder.start first"));
        };
        let events = merge(self.backend.user_events()?);
        let mut out = Vec::new();
        for e in events {
            let Some((selector, info)) = self.selector_for(&e.node)? else { continue };
            if info.pid.is_some_and(|p| options.ignore_pids.contains(&p)) {
                continue;
            }
            let action = match e.kind {
                UserEventKind::ValueChanged if matches!(info.role, Role::Textbox | Role::Combobox) => {
                    let value = info.value.clone().unwrap_or_default();
                    let filled = &mut self.recording.as_mut().expect("recording").filled;
                    if filled.get(&selector) == Some(&value) {
                        continue;
                    }
                    filled.insert(selector.clone(), value.clone());
                    RecordedAction { action: RecordedKind::Fill, selector, value: Some(value), info }
                }
                // A slider or a progress bar moving is not something to replay as a fill.
                UserEventKind::ValueChanged => continue,
                UserEventKind::Clicked | UserEventKind::Toggled | UserEventKind::Selected => {
                    RecordedAction { action: RecordedKind::Click, selector, value: None, info }
                }
            };
            out.push(action);
        }
        Ok(out)
    }

    /// A unique selector for `node`, from its window, and its info. Searches the
    /// focused window first. `None` when the element is gone or in no window.
    fn selector_for(
        &mut self,
        node: &NodeId,
    ) -> Result<Option<(String, pantomima_protocol::ElementInfo)>, EngineError> {
        let mut roots = self.backend.roots()?;
        if let Some(f) = self.focused_window()? {
            if let Some(i) = roots.iter().position(|r| *r == f) {
                let f = roots.remove(i);
                roots.insert(0, f);
            }
        }
        for root in roots {
            let mut items: Vec<Item> = Vec::new();
            self.collect(&root, 0, true, None, &mut items)?;
            let Some(i) = items.iter().position(|it| it.node == *node) else { continue };
            let window = items[0].info.clone();
            let base = self.window_selector(&root, &window)?;
            let selector = if i == 0 { base } else { format!("{base} >> {}", suggest(&items, i)) };
            return Ok(Some((selector, items[i].info.clone())));
        }
        match self.backend.info(node) {
            Ok(_) | Err(BackendError::Gone) => Ok(None),
            Err(e) => Err(e.into()),
        }
    }
}

/// One user action often raises several events: a click that toggles a checkbox,
/// one text change per keystroke. Keep one per action.
fn merge(events: Vec<UserEvent>) -> Vec<UserEvent> {
    let mut out: Vec<UserEvent> = Vec::new();
    for e in events {
        if let Some(last) = out.last_mut() {
            if last.node == e.node {
                use UserEventKind::*;
                match (last.kind, e.kind) {
                    (ValueChanged, ValueChanged) => continue,
                    (Clicked, Toggled | Selected) | (Toggled | Selected, Clicked) => {
                        last.kind = Clicked;
                        continue;
                    }
                    _ => {}
                }
            }
        }
        out.push(e);
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    fn ev(node: &str, kind: UserEventKind) -> UserEvent {
        UserEvent { node: NodeId(node.into()), kind }
    }

    #[test]
    fn merges_events_of_one_action() {
        use UserEventKind::*;
        let merged = merge(vec![
            ev("a", ValueChanged),
            ev("a", ValueChanged),
            ev("b", Clicked),
            ev("b", Toggled),
            ev("b", Clicked),
            ev("a", ValueChanged),
        ]);
        assert_eq!(merged, vec![ev("a", ValueChanged), ev("b", Clicked), ev("b", Clicked), ev("a", ValueChanged)]);
    }
}
