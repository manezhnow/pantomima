//! `MacPlatform`: the Platform port over AX, signals and ScreenCaptureKit.

use std::collections::HashMap;
use std::process::{Child, Command, Stdio};
use std::time::Duration;

use objc2_core_foundation::{CFArray, CFRetained, CFString};
use objc2_core_graphics::CGEvent;
use spike_model::{Bounds, Prop, Role, Route};
use spike_ports::{
    Action, AppTree, Delivered, Foreground, NodeId, NodeTable, PResult, Pid, Platform, PlatformError,
    PlatformErrorKind, Png, ProcessStats, Proof, PropSet, RawNode, ReadSpec, StateKind, StateValue,
};

use crate::ax::{self, Element};
use crate::label::{self, Texts};
use crate::roles::role_of;
use crate::{capture, process};

/// The attributes one read asks every element for, in one `AXUIElementCopyMultipleAttributeValues`.
struct Attrs {
    names: CFRetained<CFArray<CFString>>,
    role: usize,
    subrole: usize,
    children: usize,
    title: Option<usize>,
    description: Option<usize>,
    identifier: Option<usize>,
    value: Option<usize>,
    enabled: Option<usize>,
    focused: Option<usize>,
    position: Option<usize>,
    size: Option<usize>,
    minimized: Option<usize>,
}

impl Attrs {
    /// Only what `props` needs. AXValue also serves `checked` (checkboxes) and row names (the
    /// static texts of their cells); position and size also serve `offscreen`.
    fn for_props(props: PropSet) -> Attrs {
        let mut list: Vec<&'static str> = vec!["AXRole", "AXSubrole", "AXChildren"];
        let mut add = |want: bool, name: &'static str| {
            want.then(|| {
                list.push(name);
                list.len() - 1
            })
        };
        let has = |p| props.contains(p);
        let title = add(has(Prop::Name), "AXTitle");
        let description = add(has(Prop::Name), "AXDescription");
        let identifier = add(has(Prop::TestId), "AXIdentifier");
        let value = add(has(Prop::Value) || has(Prop::Checked) || has(Prop::Name), "AXValue");
        let enabled = add(has(Prop::Enabled), "AXEnabled");
        let focused = add(has(Prop::Focused), "AXFocused");
        let geometry = has(Prop::Bounds) || has(Prop::Offscreen);
        let position = add(geometry, "AXPosition");
        let size = add(geometry, "AXSize");
        let minimized = add(has(Prop::Offscreen), "AXMinimized");
        let strings: Vec<CFRetained<CFString>> = list.iter().map(|n| ax::name(n)).collect();
        let refs: Vec<&CFString> = strings.iter().map(|s| &**s).collect();
        Attrs {
            names: CFArray::from_objects(&refs),
            role: 0,
            subrole: 1,
            children: 2,
            title,
            description,
            identifier,
            value,
            enabled,
            focused,
            position,
            size,
            minimized,
        }
    }
}

/// One tree read in progress.
struct Walk<'a> {
    attrs: &'a Attrs,
    props: PropSet,
    max_depth: Option<u32>,
    generation: u32,
    table: &'a mut NodeTable<Element>,
    left: usize,
}

impl Walk<'_> {
    /// One element and what is below it. `clip` is what its window and scroll areas show;
    /// `hidden` is set under a minimized window. `Ok(None)`: the element went away mid-read.
    fn node(
        &mut self,
        e: Element,
        depth: u32,
        clip: Option<Bounds>,
        hidden: bool,
    ) -> PResult<Option<(RawNode, Texts)>> {
        if self.left == 0 {
            return Ok(None);
        }
        let values = match ax::copy_many(&e, &self.attrs.names) {
            Ok(v) => v,
            Err(code) => {
                let err = ax::error("read element", code);
                // Gone between its parent's read and its own: skip it; anything else ends the read.
                return if err.kind == PlatformErrorKind::ElementGone { Ok(None) } else { Err(err) };
            }
        };
        let get = |i: Option<usize>| i.and_then(|i| values.get(i)).and_then(|v| v.as_deref());
        let Some(ax_role) = get(Some(self.attrs.role)).and_then(ax::string) else { return Ok(None) };
        self.left -= 1;
        let subrole = get(Some(self.attrs.subrole)).and_then(ax::string);
        let role = role_of(&ax_role, subrole.as_deref());
        let props = self.props;
        let has = |p| props.contains(p);

        let bounds = ax::bounds(get(self.attrs.position), get(self.attrs.size));
        let hidden = hidden || get(self.attrs.minimized).and_then(ax::boolean) == Some(true);
        let child_clip = match ax_role.as_str() {
            "AXWindow" | "AXSheet" | "AXDrawer" => bounds.or(clip),
            "AXScrollArea" => match (clip, bounds) {
                (Some(c), Some(b)) => Some(label::intersect(c, b).unwrap_or(Bounds { w: 0.0, h: 0.0, ..b })),
                (c, b) => c.or(b),
            },
            _ => clip,
        };
        let raw_value = get(self.attrs.value);
        let value_string = raw_value.and_then(ax::string);

        let Some(id) = self.table.push(self.generation, e.clone()) else { return Ok(None) };
        let mut n = RawNode::bare(id, role);
        if has(Prop::TestId) {
            n.test_id = get(self.attrs.identifier).and_then(ax::string).filter(|s| !s.is_empty());
        }
        if has(Prop::Value) {
            n.value = value_string.clone();
        }
        if has(Prop::Enabled) {
            n.enabled = get(self.attrs.enabled).and_then(ax::boolean);
        }
        if has(Prop::Checked) && role == Role::Checkbox {
            // 0 off, 1 on, 2 mixed (left out).
            n.checked = raw_value.and_then(ax::integer).and_then(|v| (v != 2).then_some(v == 1));
        }
        if has(Prop::Bounds) {
            n.bounds = bounds;
        }
        if has(Prop::Focused) {
            n.focused = get(self.attrs.focused).and_then(ax::boolean);
        }
        if has(Prop::Offscreen) {
            n.offscreen = Some(hidden || label::is_offscreen(bounds, clip));
        }

        let mut cells = Vec::new();
        if self.max_depth.is_none_or(|d| depth < d) {
            let kids = get(Some(self.attrs.children)).map(ax::elements).unwrap_or_default();
            for kid in kids {
                if let Some((c, texts)) = self.node(kid, depth + 1, child_clip, hidden)? {
                    n.children.push(c);
                    cells.push(texts);
                }
            }
        }
        let own = (ax_role == "AXStaticText").then(|| value_string.clone()).flatten();
        let texts = Texts { own, first_child: cells.iter().find_map(|t| t.own.clone()) };
        if has(Prop::Name) {
            let title = get(self.attrs.title).and_then(ax::string).filter(|s| !s.is_empty());
            let description = get(self.attrs.description).and_then(ax::string).filter(|s| !s.is_empty());
            n.name = title.or(description).or_else(|| (role == Role::Row).then(|| label::row_label(&cells)).flatten());
        }
        Ok(Some((n, texts)))
    }
}

pub struct MacPlatform {
    /// Processes this driver started: their exit is observed (and reaped) through the handle.
    children: HashMap<Pid, Child>,
    table: NodeTable<Element>,
}

impl Default for MacPlatform {
    fn default() -> Self {
        Self::new()
    }
}

impl MacPlatform {
    pub fn new() -> MacPlatform {
        MacPlatform { children: HashMap::new(), table: NodeTable::default() }
    }

    fn element(&self, node: NodeId) -> PResult<Element> {
        self.table.get(node).cloned().ok_or_else(|| {
            PlatformError::new(PlatformErrorKind::StaleNode, "this element is from a read that was replaced")
        })
    }

    fn ready(budget: Duration) -> PResult<()> {
        if !ax::trusted() {
            return Err(ax::not_trusted());
        }
        ax::set_timeout(budget);
        Ok(())
    }

    fn windows(pid: Pid) -> PResult<Vec<Element>> {
        match ax::copy(&ax::application(pid), "AXWindows") {
            Ok(v) => Ok(v.map(|v| ax::elements(&v)).unwrap_or_default()),
            Err(code) => {
                let e = ax::error("AXWindows", code);
                // An app that is not (yet) accessible has no windows to show.
                if e.kind == PlatformErrorKind::Busy {
                    Err(e)
                } else {
                    Ok(Vec::new())
                }
            }
        }
    }

    fn click(e: &Element) -> PResult<Delivered> {
        let actions = ax::action_names(e).map_err(|c| ax::error("AXActionNames", c))?;
        let has = |a: &str| actions.iter().any(|n| n == a);
        let role = ax::copy(e, "AXRole").ok().flatten().and_then(|v| ax::string(&v));
        if has("AXPress") {
            // A checkbox's press flips its AXValue: that is the proof.
            let proof = if role.as_deref() == Some("AXCheckBox") {
                let before = ax::copy(e, "AXValue").ok().flatten().and_then(|v| ax::integer(&v));
                match before {
                    Some(0) => Some(Proof::Checked(true)),
                    Some(1) => Some(Proof::Checked(false)),
                    _ => None,
                }
            } else {
                None
            };
            let code = ax::perform(e, "AXPress");
            // A press that opens a modal alert or menu runs the app's modal loop before AXPress
            // returns, so it reports CannotComplete although the press landed.
            if code != objc2_application_services::AXError::Success
                && code != objc2_application_services::AXError::CannotComplete
            {
                return Err(ax::error("AXPress", code));
            }
            return Ok(Delivered { route: Route::Press, proof });
        }
        for action in ["AXPick", "AXRaise"] {
            if has(action) {
                let code = ax::perform(e, action);
                if code != objc2_application_services::AXError::Success {
                    return Err(ax::error(action, code));
                }
                return Ok(Delivered { route: Route::Select, proof: None });
            }
        }
        // Rows and other selectable items: AXSelected is the semantic selection.
        if ax::settable(e, "AXSelected") {
            let code = ax::set(e, "AXSelected", objc2_core_foundation::CFBoolean::new(true));
            if code != objc2_application_services::AXError::Success {
                return Err(ax::error("set AXSelected", code));
            }
            return Ok(Delivered { route: Route::Select, proof: Some(Proof::Selected(true)) });
        }
        Err(PlatformError::new(
            PlatformErrorKind::NoRoute,
            format!("the element offers no AXPress, AXPick or AXRaise (it has {actions:?})"),
        ))
    }

    fn fill(e: &Element, value: &str) -> PResult<Delivered> {
        if !ax::settable(e, "AXValue") {
            return Err(PlatformError::new(PlatformErrorKind::NoRoute, "this element's AXValue is not settable"));
        }
        let code = ax::set(e, "AXValue", &CFString::from_str(value));
        if code != objc2_application_services::AXError::Success {
            return Err(ax::error("set AXValue", code));
        }
        Ok(Delivered { route: Route::Value, proof: Some(Proof::Value(value.to_string())) })
    }
}

fn gone(pid: Pid) -> PlatformError {
    PlatformError::new(PlatformErrorKind::AppGone, format!("process {pid} is not running"))
}

impl Platform for MacPlatform {
    fn name(&self) -> &'static str {
        "macos"
    }

    fn capabilities(&self) -> Vec<&'static str> {
        vec![
            "app.launch",
            "app.attach",
            "app.close",
            "snapshot",
            "locator.count",
            "locator.click",
            "locator.fill",
            "locator.expect",
            "window.screenshot",
            "system.foreground",
            "driver.stats",
        ]
    }

    fn spawn(&mut self, path: &str, args: &[String]) -> PResult<Pid> {
        let exe = process::executable(path)?;
        // Never let the app inherit the JSON-RPC channel.
        let child = Command::new(&exe)
            .args(args)
            .stdin(Stdio::null())
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .spawn()
            .map_err(|e| {
                PlatformError::new(PlatformErrorKind::Failed, format!("cannot start {}: {e}", exe.display()))
            })?;
        let pid = child.id();
        self.children.insert(pid, child);
        Ok(pid)
    }

    fn is_running(&mut self, pid: Pid) -> bool {
        match self.children.get_mut(&pid) {
            Some(child) => matches!(child.try_wait(), Ok(None)),
            None => process::is_alive(pid),
        }
    }

    fn has_window(&mut self, pid: Pid, budget: Duration) -> PResult<bool> {
        Self::ready(budget)?;
        Ok(!Self::windows(pid)?.is_empty())
    }

    fn request_close(&mut self, pid: Pid) -> PResult<()> {
        process::signal(pid, libc::SIGTERM)
    }

    fn kill(&mut self, pid: Pid) -> PResult<()> {
        match self.children.get_mut(&pid) {
            Some(child) => {
                child.kill().map_err(|e| PlatformError::new(PlatformErrorKind::Failed, format!("kill {pid}: {e}")))
            }
            None => process::signal(pid, libc::SIGKILL),
        }
    }

    fn forget(&mut self, pid: Pid) {
        if let Some(mut child) = self.children.remove(&pid) {
            let _ = child.try_wait();
        }
        self.table.forget(pid);
    }

    fn read(&mut self, pid: Pid, spec: &ReadSpec, budget: Duration) -> PResult<AppTree> {
        Self::ready(budget)?;
        if !self.is_running(pid) {
            return Err(gone(pid));
        }
        let attrs = Attrs::for_props(spec.props);
        let generation = self.table.begin(pid, spec.keep);
        let mut walk = Walk {
            attrs: &attrs,
            props: spec.props,
            max_depth: spec.max_depth,
            generation,
            table: &mut self.table,
            left: spec.max_nodes.unwrap_or(usize::MAX),
        };
        let mut windows = Vec::new();
        for w in Self::windows(pid)? {
            if let Some((n, _)) = walk.node(w, 0, None, false)? {
                windows.push(n);
            }
        }
        Ok(AppTree { app_name: process::name(pid), windows })
    }

    fn read_state(&mut self, node: NodeId, kind: StateKind, budget: Duration) -> PResult<StateValue> {
        Self::ready(budget)?;
        let e = self.element(node)?;
        let attribute = match kind {
            StateKind::Checked | StateKind::Value => "AXValue",
            StateKind::Selected => "AXSelected",
            StateKind::Expanded => "AXExpanded",
        };
        let v = ax::copy(&e, attribute).map_err(|c| ax::error(attribute, c))?;
        let Some(v) = v else { return Ok(StateValue::Missing) };
        Ok(match kind {
            StateKind::Checked => ax::integer(&v).map_or(StateValue::Missing, |i| StateValue::Bool(i == 1)),
            StateKind::Value => ax::string(&v).map_or(StateValue::Missing, StateValue::Text),
            StateKind::Selected | StateKind::Expanded => ax::boolean(&v).map_or(StateValue::Missing, StateValue::Bool),
        })
    }

    fn act(&mut self, node: NodeId, action: &Action, budget: Duration) -> PResult<Delivered> {
        Self::ready(budget)?;
        let e = self.element(node)?;
        match action {
            Action::Click => Self::click(&e),
            Action::Fill(v) => Self::fill(&e, v),
        }
    }

    fn screenshot(&mut self, pid: Pid, budget: Duration) -> PResult<Png> {
        Self::ready(budget)?;
        if !self.is_running(pid) {
            return Err(gone(pid));
        }
        // AXWindows lists the app's windows front to back.
        let front = Self::windows(pid)?.first().and_then(|w| ax::window_id(w));
        capture::window_png(pid, front, budget)
    }

    fn foreground(&mut self) -> PResult<Foreground> {
        let cursor = CGEvent::location(CGEvent::new(None).as_deref());
        let (mut pid, mut title) = (0, String::new());
        if ax::trusted() {
            ax::set_timeout(Duration::from_secs(1));
            // SAFETY: the system-wide element is always valid.
            let system = unsafe { objc2_application_services::AXUIElement::new_system_wide() };
            let app = match ax::copy(&system, "AXFocusedApplication") {
                Ok(v) => v,
                Err(code) => {
                    // Bake-off diagnostic: the CI run saw pid 0 here; say why in the title.
                    title = format!("<AXFocusedApplication failed: {code:?}>");
                    None
                }
            };
            if app.is_none() && title.is_empty() {
                title = "<AXFocusedApplication: no value>".into();
            }
            if let Some(app) = app.and_then(|a| a.downcast::<objc2_application_services::AXUIElement>().ok()) {
                pid = ax::pid_of(&app).unwrap_or(0);
                title = ax::copy(&app, "AXFocusedWindow")
                    .ok()
                    .flatten()
                    .and_then(|w| w.downcast::<objc2_application_services::AXUIElement>().ok())
                    .and_then(|w| ax::copy(&w, "AXTitle").ok().flatten())
                    .and_then(|t| ax::string(&t))
                    .unwrap_or_default();
                if pid == 0 {
                    title = format!("<AXFocusedApplication has no pid> {title}");
                }
            } else if title.is_empty() {
                title = "<AXFocusedApplication is not an AXUIElement>".into();
            }
        } else {
            return Err(ax::not_trusted());
        }
        if pid == 0 {
            // On the CI runner AXFocusedApplication fails with kAXErrorCannotComplete for this
            // process; the window server still knows whose window is in front.
            if let Some((p, t)) = front_window_owner() {
                pid = p;
                title = t;
            }
        }
        Ok(Foreground { pid, title, cursor_x: cursor.x.round() as i32, cursor_y: cursor.y.round() as i32 })
    }

    fn stats(&mut self) -> PResult<ProcessStats> {
        process::stats()
    }
}

/// The owner and title of the frontmost normal (layer 0) window, from the window server.
fn front_window_owner() -> Option<(Pid, String)> {
    use objc2_core_foundation::{CFDictionary, CFType};
    use objc2_core_graphics::{
        kCGWindowLayer, kCGWindowName, kCGWindowOwnerPID, CGWindowListCopyWindowInfo, CGWindowListOption,
    };
    let list = CGWindowListCopyWindowInfo(
        CGWindowListOption::OptionOnScreenOnly | CGWindowListOption::ExcludeDesktopElements,
        0,
    )?;
    // SAFETY: the window list is an array of dictionaries.
    let list: &CFArray<CFDictionary> = unsafe { list.cast_unchecked() };
    let get = |d: &CFDictionary, key: &CFString| -> Option<&CFType> {
        // SAFETY: a CFString key; the value, when present, is a CF object owned by the dictionary.
        unsafe { (d.value((key as *const CFString).cast()) as *const CFType).as_ref() }
    };
    // SAFETY: the keys are constants exported by CoreGraphics.
    let (layer_key, pid_key, name_key) = unsafe { (kCGWindowLayer, kCGWindowOwnerPID, kCGWindowName) };
    for d in list.iter() {
        if get(&d, layer_key).and_then(ax::integer) != Some(0) {
            continue;
        }
        let pid = get(&d, pid_key).and_then(ax::integer)?;
        let title = get(&d, name_key).and_then(ax::string).unwrap_or_default();
        return Some((pid as Pid, title));
    }
    None
}
