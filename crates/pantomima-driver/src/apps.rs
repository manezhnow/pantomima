//! Apps the driver launched: `app.launch` and `app.close`.
//!
//! Launched apps belong to the driver session, like browsers launched by
//! Playwright: they are killed when the driver shuts down, unless launched
//! with `detach: true`.

use std::collections::{BTreeMap, HashMap};
use std::path::PathBuf;
use std::process::{Child, Command, Stdio};
use std::time::{Duration, Instant};

use pantomima_core::{EngineError, Session};
use pantomima_protocol::{ElementInfo, ErrorKind};
use serde::{Deserialize, Serialize};

const POLL: Duration = Duration::from_millis(100);

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LaunchParams {
    /// Executable path or a name looked up on `PATH`.
    pub path: String,
    #[serde(default)]
    pub args: Vec<String>,
    #[serde(default)]
    pub cwd: Option<PathBuf>,
    /// Extra environment variables, added to the driver's own.
    #[serde(default)]
    pub env: BTreeMap<String, String>,
    /// Wait for a visible top-level window owned by the new process (default true).
    #[serde(default)]
    pub wait_for_window: Option<bool>,
    /// Leave the app running when the driver exits.
    #[serde(default)]
    pub detach: bool,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Launched {
    pub pid: u32,
    /// The first visible window of the process, if we waited for one.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub window: Option<ElementInfo>,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Closed {
    /// `None` when the platform reports no code, e.g. killed by a signal.
    pub exit_code: Option<i32>,
}

#[derive(Default)]
pub struct Apps {
    owned: HashMap<u32, Child>,
}

impl Apps {
    pub fn launch(
        &mut self,
        session: &mut Session,
        p: LaunchParams,
        timeout: Duration,
    ) -> Result<Launched, EngineError> {
        let mut cmd = Command::new(&p.path);
        cmd.args(&p.args).envs(&p.env).stdin(Stdio::null()).stdout(Stdio::null()).stderr(Stdio::null());
        if let Some(cwd) = &p.cwd {
            cmd.current_dir(cwd);
        }
        let mut child = cmd.spawn().map_err(|e| {
            EngineError::new(ErrorKind::Backend, format!("cannot launch `{}`: {e}", p.path))
                .hint("pass an absolute path, or check that the program is on PATH")
        })?;
        let pid = child.id();

        let window = if p.wait_for_window.unwrap_or(true) {
            match wait_for_window(session, &mut child, timeout) {
                Ok(w) => Some(w),
                Err(e) => {
                    let _ = child.kill();
                    let _ = child.wait();
                    return Err(e);
                }
            }
        } else {
            None
        };
        if !p.detach {
            self.owned.insert(pid, child);
        }
        Ok(Launched { pid, window })
    }

    pub fn close(&mut self, pid: u32) -> Result<Closed, EngineError> {
        let mut child = self.owned.remove(&pid).ok_or_else(|| {
            EngineError::new(ErrorKind::InvalidParams, format!("process {pid} was not launched by this driver"))
                .hint("only apps started with app.launch (and not detached) can be closed")
        })?;
        if child.try_wait().ok().flatten().is_none() {
            let _ = child.kill();
        }
        let status = child.wait().map_err(|e| EngineError::new(ErrorKind::Backend, e.to_string()))?;
        Ok(Closed { exit_code: status.code() })
    }

    /// Kill every app this driver owns. Called on shutdown.
    pub fn close_all(&mut self) {
        for (_, mut child) in self.owned.drain() {
            let _ = child.kill();
            let _ = child.wait();
        }
    }
}

impl Drop for Apps {
    fn drop(&mut self) {
        self.close_all();
    }
}

fn wait_for_window(session: &mut Session, child: &mut Child, timeout: Duration) -> Result<ElementInfo, EngineError> {
    let pid = child.id();
    let deadline = Instant::now() + timeout;
    loop {
        if let Some(status) = child.try_wait().ok().flatten() {
            return Err(EngineError::new(
                ErrorKind::Backend,
                format!("the app exited ({status}) before it showed a window"),
            )
            .hint("some apps hand off to an already running instance; find its window with windows.list instead"));
        }
        // A backend hiccup while the app starts up is not fatal; keep polling.
        if let Ok(windows) = session.windows() {
            if let Some(w) = windows.into_iter().find(|w| w.pid == Some(pid) && w.states.visible) {
                return Ok(w);
            }
        }
        if Instant::now() >= deadline {
            return Err(EngineError::new(
                ErrorKind::Timeout,
                format!("timed out after {}ms waiting for a window of process {pid}", timeout.as_millis()),
            )
            .hint("raise timeoutMs for slow apps, or pass waitForWindow: false"));
        }
        std::thread::sleep(POLL);
    }
}
