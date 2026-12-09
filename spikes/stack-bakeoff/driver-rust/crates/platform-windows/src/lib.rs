//! The Windows adapter: UI Automation (through the `windows` crate) for trees and semantic actions,
//! Win32 for processes, windows and screenshots. It never waits for an effect; the engine does.

mod roles;

pub use roles::role_of;

#[cfg(windows)]
mod capture;
#[cfg(windows)]
mod uia;
#[cfg(windows)]
mod win32;

#[cfg(windows)]
pub use platform::WindowsPlatform;

#[cfg(windows)]
mod platform {
    use std::collections::HashMap;
    use std::path::Path;
    use std::process::{Child, Command, Stdio};
    use std::time::Duration;

    use spike_model::Route;
    use spike_ports::{
        Action, AppTree, Delivered, Foreground, NodeId, NodeTable, PResult, Pid, Platform, PlatformError,
        PlatformErrorKind, Png, ProcessStats, Proof, ReadSpec, StateKind, StateValue,
    };
    use windows::core::BSTR;
    use windows::Win32::UI::Accessibility::{
        ExpandCollapseState_Collapsed, ExpandCollapseState_Expanded, ExpandCollapseState_PartiallyExpanded,
        IUIAutomationElement, IUIAutomationExpandCollapsePattern, IUIAutomationInvokePattern,
        IUIAutomationSelectionItemPattern, IUIAutomationTogglePattern, IUIAutomationValuePattern, ToggleState_Off,
        ToggleState_On, UIA_ExpandCollapsePatternId, UIA_InvokePatternId, UIA_SelectionItemPatternId,
        UIA_TogglePatternId, UIA_ValuePatternId,
    };
    use windows::Win32::UI::HiDpi::{SetProcessDpiAwarenessContext, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2};

    use crate::uia::{error, Uia};
    use crate::{capture, win32};

    pub struct WindowsPlatform {
        /// Connected on first use, on the thread that uses the platform.
        uia: Option<Uia>,
        /// Processes this driver started, so their exit is observed and their handles reaped.
        children: HashMap<Pid, Child>,
        table: NodeTable<IUIAutomationElement>,
    }

    impl Default for WindowsPlatform {
        fn default() -> Self {
            Self::new()
        }
    }

    impl WindowsPlatform {
        pub fn new() -> WindowsPlatform {
            // Bounds and window rects in physical pixels on every monitor. Fails harmlessly when
            // the manifest already set it.
            // SAFETY: a process-wide setting with no memory preconditions.
            let _ = unsafe { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) };
            WindowsPlatform { uia: None, children: HashMap::new(), table: NodeTable::default() }
        }

        fn uia(&mut self, budget: Duration) -> PResult<&mut Uia> {
            if self.uia.is_none() {
                self.uia = Some(Uia::connect()?);
            }
            let uia = self.uia.as_mut().expect("connected above");
            uia.set_budget(budget);
            Ok(uia)
        }

        fn element(&self, node: NodeId) -> PResult<IUIAutomationElement> {
            self.table.get(node).cloned().ok_or_else(|| {
                PlatformError::new(PlatformErrorKind::StaleNode, "this element is from a read that was replaced")
            })
        }

        fn click(e: &IUIAutomationElement) -> PResult<Delivered> {
            // SAFETY (all blocks below): COM calls on live pattern interfaces.
            if let Some(p) = Uia::pattern::<IUIAutomationInvokePattern>(e, UIA_InvokePatternId)? {
                unsafe { p.Invoke() }.map_err(|e| error("Invoke", &e))?;
                return Ok(Delivered { route: Route::Invoke, proof: None });
            }
            if let Some(p) = Uia::pattern::<IUIAutomationTogglePattern>(e, UIA_TogglePatternId)? {
                let before = unsafe { p.CurrentToggleState() }.map_err(|e| error("ToggleState", &e))?;
                unsafe { p.Toggle() }.map_err(|e| error("Toggle", &e))?;
                // From indeterminate the next state depends on the control: no proof.
                let proof = if before == ToggleState_Off {
                    Some(Proof::Checked(true))
                } else if before == ToggleState_On {
                    Some(Proof::Checked(false))
                } else {
                    None
                };
                return Ok(Delivered { route: Route::Toggle, proof });
            }
            if let Some(p) = Uia::pattern::<IUIAutomationSelectionItemPattern>(e, UIA_SelectionItemPatternId)? {
                unsafe { p.Select() }.map_err(|e| error("Select", &e))?;
                return Ok(Delivered { route: Route::Select, proof: Some(Proof::Selected(true)) });
            }
            if let Some(p) = Uia::pattern::<IUIAutomationExpandCollapsePattern>(e, UIA_ExpandCollapsePatternId)? {
                let state = unsafe { p.CurrentExpandCollapseState() }.map_err(|e| error("ExpandCollapseState", &e))?;
                let expand = if state == ExpandCollapseState_Collapsed {
                    true
                } else if state == ExpandCollapseState_Expanded || state == ExpandCollapseState_PartiallyExpanded {
                    false
                } else {
                    // A leaf node can do neither.
                    return Err(no_route("click"));
                };
                if expand {
                    unsafe { p.Expand() }.map_err(|e| error("Expand", &e))?;
                } else {
                    unsafe { p.Collapse() }.map_err(|e| error("Collapse", &e))?;
                }
                return Ok(Delivered { route: Route::Expand, proof: Some(Proof::Expanded(expand)) });
            }
            Err(no_route("click"))
        }

        fn fill(e: &IUIAutomationElement, value: &str) -> PResult<Delivered> {
            let Some(p) = Uia::pattern::<IUIAutomationValuePattern>(e, UIA_ValuePatternId)? else {
                return Err(no_route("fill"));
            };
            // SAFETY: COM calls on a live pattern interface.
            unsafe {
                if p.CurrentIsReadOnly().map_err(|e| error("IsReadOnly", &e))?.as_bool() {
                    return Err(PlatformError::new(PlatformErrorKind::NotActionable, "the value is read-only"));
                }
                p.SetValue(&BSTR::from(value)).map_err(|e| error("SetValue", &e))?;
            }
            Ok(Delivered { route: Route::Value, proof: Some(Proof::Value(value.to_string())) })
        }
    }

    fn no_route(what: &str) -> PlatformError {
        PlatformError::new(
            PlatformErrorKind::NoRoute,
            format!("the element supports no UIA pattern that can {what} it without the pointer"),
        )
    }

    fn gone(pid: Pid) -> PlatformError {
        PlatformError::new(PlatformErrorKind::AppGone, format!("process {pid} is not running"))
    }

    impl Platform for WindowsPlatform {
        fn name(&self) -> &'static str {
            "windows"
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
            if !Path::new(path).is_file() {
                return Err(PlatformError::new(PlatformErrorKind::AppGone, format!("{path} is not a file")));
            }
            // Never let the app inherit the JSON-RPC channel.
            let child = Command::new(path)
                .args(args)
                .stdin(Stdio::null())
                .stdout(Stdio::null())
                .stderr(Stdio::null())
                .spawn()
                .map_err(|e| PlatformError::new(PlatformErrorKind::Failed, format!("cannot start {path}: {e}")))?;
            let pid = child.id();
            self.children.insert(pid, child);
            Ok(pid)
        }

        fn is_running(&mut self, pid: Pid) -> bool {
            match self.children.get_mut(&pid) {
                Some(child) => matches!(child.try_wait(), Ok(None)),
                None => win32::is_alive(pid),
            }
        }

        fn has_window(&mut self, pid: Pid, _budget: Duration) -> PResult<bool> {
            Ok(!win32::top_level_windows(pid, true).is_empty())
        }

        fn request_close(&mut self, pid: Pid) -> PResult<()> {
            win32::post_close(pid)
        }

        fn kill(&mut self, pid: Pid) -> PResult<()> {
            match self.children.get_mut(&pid) {
                Some(child) => {
                    child.kill().map_err(|e| PlatformError::new(PlatformErrorKind::Failed, format!("kill {pid}: {e}")))
                }
                None => win32::terminate(pid),
            }
        }

        fn forget(&mut self, pid: Pid) {
            if let Some(mut child) = self.children.remove(&pid) {
                let _ = child.try_wait();
            }
            self.table.forget(pid);
        }

        fn read(&mut self, pid: Pid, spec: &ReadSpec, budget: Duration) -> PResult<AppTree> {
            if !self.is_running(pid) {
                return Err(gone(pid));
            }
            let mut table = std::mem::take(&mut self.table);
            let windows = self.uia(budget).and_then(|uia| uia.read(pid, spec, &mut table));
            self.table = table;
            Ok(AppTree { app_name: win32::process_name(pid), windows: windows? })
        }

        fn read_state(&mut self, node: NodeId, kind: StateKind, budget: Duration) -> PResult<StateValue> {
            let e = self.element(node)?;
            self.uia(budget)?;
            // SAFETY (all blocks below): COM calls on live pattern interfaces.
            let value = match kind {
                StateKind::Checked => Uia::pattern::<IUIAutomationTogglePattern>(&e, UIA_TogglePatternId)?
                    .map(|p| unsafe { p.CurrentToggleState() }.map(|s| StateValue::Bool(s == ToggleState_On))),
                StateKind::Selected => {
                    Uia::pattern::<IUIAutomationSelectionItemPattern>(&e, UIA_SelectionItemPatternId)?
                        .map(|p| unsafe { p.CurrentIsSelected() }.map(|b| StateValue::Bool(b.as_bool())))
                }
                StateKind::Expanded => {
                    Uia::pattern::<IUIAutomationExpandCollapsePattern>(&e, UIA_ExpandCollapsePatternId)?.map(|p| {
                        unsafe { p.CurrentExpandCollapseState() }
                            .map(|s| StateValue::Bool(s != ExpandCollapseState_Collapsed))
                    })
                }
                StateKind::Value => Uia::pattern::<IUIAutomationValuePattern>(&e, UIA_ValuePatternId)?
                    .map(|p| unsafe { p.CurrentValue() }.map(|v| StateValue::Text(v.to_string()))),
            };
            match value {
                None => Ok(StateValue::Missing),
                Some(r) => r.map_err(|e| error("read state", &e)),
            }
        }

        fn act(&mut self, node: NodeId, action: &Action, budget: Duration) -> PResult<Delivered> {
            let e = self.element(node)?;
            self.uia(budget)?;
            match action {
                Action::Click => Self::click(&e),
                Action::Fill(v) => Self::fill(&e, v),
            }
        }

        fn screenshot(&mut self, pid: Pid, _budget: Duration) -> PResult<Png> {
            if !self.is_running(pid) {
                return Err(gone(pid));
            }
            let mut last = PlatformError::new(PlatformErrorKind::NotActionable, "the app has no visible window");
            for hwnd in win32::top_level_windows(pid, true) {
                match capture::window_png(hwnd) {
                    Ok(png) => return Ok(png),
                    Err(e) => last = e,
                }
            }
            Err(last)
        }

        fn foreground(&mut self) -> PResult<Foreground> {
            win32::foreground()
        }

        fn stats(&mut self) -> PResult<ProcessStats> {
            win32::stats()
        }
    }
}
