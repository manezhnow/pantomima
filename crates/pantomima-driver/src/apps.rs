//! Apps the driver launched: `app.launch` and `app.close`.
//!
//! Launched apps belong to the driver session, like browsers launched by
//! Playwright: they are killed when the driver shuts down, unless launched
//! with `detach: true`.

use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::time::{Duration, Instant};

use pantomima_core::{EngineError, Session};
use pantomima_protocol::{Closed, ElementInfo, ErrorKind, LaunchParams, Launched};

const POLL: Duration = Duration::from_millis(100);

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
        let mut cmd = Command::new(program(&p.path));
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

/// What to run for `path`. A macOS app bundle (`TextEdit.app`) is a folder: run the
/// executable inside it, named by `CFBundleExecutable` in its Info.plist, so the process is
/// ours to wait for and close, as `open` would not give us.
fn program(path: &str) -> PathBuf {
    let bundle = Path::new(path);
    if bundle.extension().is_none_or(|e| e != "app") || !bundle.is_dir() {
        return PathBuf::from(path);
    }
    let macos = bundle.join("Contents").join("MacOS");
    let named = bundle_executable(&bundle.join("Contents").join("Info.plist"));
    let stem = bundle.file_stem().map(|s| s.to_string_lossy().into_owned());
    named
        .into_iter()
        .chain(stem)
        .map(|name| macos.join(name))
        .find(|p| p.is_file())
        .unwrap_or_else(|| PathBuf::from(path))
}

/// `CFBundleExecutable` from an Info.plist, binary or XML, through `plutil` (macOS).
fn bundle_executable(plist: &Path) -> Option<String> {
    let out = Command::new("plutil")
        .args(["-extract", "CFBundleExecutable", "raw", "-o", "-"])
        .arg(plist)
        .stderr(Stdio::null())
        .output()
        .ok()?;
    let name = String::from_utf8(out.stdout).ok()?.trim().to_string();
    (out.status.success() && !name.is_empty()).then_some(name)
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

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn runs_the_executable_inside_an_app_bundle() {
        let dir = std::env::temp_dir().join(format!("pantomima-bundle-{}", std::process::id()));
        let macos = dir.join("Thing.app").join("Contents").join("MacOS");
        std::fs::create_dir_all(&macos).unwrap();
        std::fs::write(macos.join("Thing"), "").unwrap();
        let bundle = dir.join("Thing.app");
        assert_eq!(program(bundle.to_str().unwrap()), macos.join("Thing"));
        assert_eq!(program("/usr/bin/true"), PathBuf::from("/usr/bin/true"));
        assert_eq!(program("Missing.app"), PathBuf::from("Missing.app"));
        std::fs::remove_dir_all(dir).unwrap();
    }
}
