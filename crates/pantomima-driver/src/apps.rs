//! Apps the driver launched: `app.launch` and `app.close`.
//!
//! Launched apps belong to the driver session, like browsers launched by
//! Playwright: they are killed when the driver shuts down, unless launched
//! with `detach: true`.

use std::collections::{HashMap, HashSet};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::time::{Duration, Instant};

use pantomima_core::{EngineError, Session};
use pantomima_protocol::{Closed, ElementInfo, ErrorKind, LaunchParams, Launched};

const POLL: Duration = Duration::from_millis(100);
/// How long a launcher that is still running may show no window before a new window of
/// another process, titled after the program, is taken for its hand-off. Only a window of a
/// process that showed none before the launch and whose title names the program counts, so
/// a short grace is enough; at 3 s it was most of every Store Notepad launch on Windows 11
/// (3.8 s, with the window up after about 1 s).
const HAND_OFF_AFTER: Duration = Duration::from_millis(500);

#[derive(Default)]
pub struct Apps {
    owned: HashMap<u32, Child>,
    /// Apps a launcher handed off to (the Store Calculator for calc.exe): not our child
    /// processes, but ours to close (experiment E3).
    handed_off: HashSet<u32>,
}

impl Apps {
    pub fn launch(
        &mut self,
        session: &mut Session,
        p: LaunchParams,
        timeout: Duration,
    ) -> Result<Launched, EngineError> {
        let wait = p.wait_for_window.unwrap_or(true);
        // The windows already shown, to tell a hand-off's new window apart.
        let before: HashSet<String> =
            if wait { session.windows().unwrap_or_default().iter().map(window_key).collect() } else { HashSet::new() };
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

        let window = if wait {
            match wait_for_window(session, &mut child, &before, &program_stem(&p.path), timeout) {
                // The launcher handed off to another process (calc.exe on Windows starts the
                // Store Calculator): that one is not ours to close.
                Ok(w) if w.pid.is_some_and(|other| other != pid) => {
                    // A launcher that is still up stays the driver's, to stop at shutdown.
                    if child.try_wait().ok().flatten().is_none() && !p.detach {
                        self.owned.insert(pid, child);
                    } else {
                        let _ = child.wait();
                    }
                    let pid = w.pid.unwrap_or(pid);
                    // Only a process that showed no window before the launch is ours to close:
                    // a launcher may hand off to an instance the user already had open (the Store
                    // Notepad with their tabs), and that one must outlive the driver.
                    if !p.detach && !showed_window(before.iter(), pid) {
                        self.handed_off.insert(pid);
                    }
                    return Ok(Launched { pid, window: Some(w), handed_off: true });
                }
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
        Ok(Launched { pid, window, handed_off: false })
    }

    pub fn close(&mut self, pid: u32) -> Result<Closed, EngineError> {
        if self.handed_off.remove(&pid) {
            return close_pid(pid);
        }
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
        for pid in std::mem::take(&mut self.handed_off) {
            let _ = close_pid(pid);
        }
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

/// Stop a process that is not our child: ask its windows to close (WM_CLOSE through
/// `taskkill` without `/F`), and force it after 2 s.
fn close_pid(pid: u32) -> Result<Closed, EngineError> {
    let alive = |pid: u32| -> bool {
        if cfg!(windows) {
            Command::new("tasklist")
                .args(["/FI", &format!("PID eq {pid}"), "/NH"])
                .output()
                .map(|o| String::from_utf8_lossy(&o.stdout).contains(&pid.to_string()))
                .unwrap_or(false)
        } else {
            Command::new("kill").args(["-0", &pid.to_string()]).status().map(|s| s.success()).unwrap_or(false)
        }
    };
    let ask = |force: bool| {
        let _ = if cfg!(windows) {
            let mut c = Command::new("taskkill");
            c.args(["/PID", &pid.to_string()]);
            if force {
                c.arg("/F");
            }
            c.stdout(Stdio::null()).stderr(Stdio::null()).status()
        } else {
            Command::new("kill").args([if force { "-KILL" } else { "-TERM" }, &pid.to_string()]).status()
        };
    };
    ask(false);
    let deadline = Instant::now() + Duration::from_secs(2);
    while alive(pid) && Instant::now() < deadline {
        std::thread::sleep(POLL);
    }
    if alive(pid) {
        ask(true);
    }
    Ok(Closed { exit_code: None })
}

impl Drop for Apps {
    fn drop(&mut self) {
        self.close_all();
    }
}

/// The program's file name without folder or extension, in lower case: `notepad` for
/// `C:\\Windows\\notepad.exe`.
fn program_stem(path: &str) -> String {
    let name = path.rsplit(['/', '\\']).next().unwrap_or(path);
    let stem = name.split('.').next().unwrap_or(name);
    stem.to_lowercase()
}

/// A window by its process, title and place: what tells a new window from one that was
/// already shown.
fn window_key(w: &ElementInfo) -> String {
    let b = w.bounds.as_ref().map(|b| (b.x as i64, b.y as i64, b.width as i64, b.height as i64));
    format!("{:?} {:?} {:?}", w.pid, w.name, b)
}

/// Whether `pid` owned one of the windows keyed in `before` (keys start with the window's pid).
fn showed_window<'a>(before: impl Iterator<Item = &'a String>, pid: u32) -> bool {
    let key = format!("{:?}", Some(pid));
    before.filter_map(|k| k.split(' ').next()).any(|p| p == key)
}

/// Wait for a visible window of `child`. If `child` exits successfully first, it may have
/// handed off to another process, new or already running (the Store Notepad and Calculator
/// on Windows): wait for a window that was not shown before the launch, preferring one of
/// a process that showed none.
fn wait_for_window(
    session: &mut Session,
    child: &mut Child,
    before: &HashSet<String>,
    stem: &str,
    timeout: Duration,
) -> Result<ElementInfo, EngineError> {
    let pid = child.id();
    let started = Instant::now();
    let deadline = started + timeout;
    let mut exited = None;
    loop {
        if exited.is_none() {
            exited = child.try_wait().ok().flatten();
            if exited.is_some_and(|s| !s.success()) {
                return Err(exited_early(exited.expect("checked")));
            }
        }
        // A backend hiccup while the app starts up is not fatal; keep polling.
        if let Ok(windows) = session.windows() {
            let visible = windows.into_iter().filter(|w| w.states.visible);
            let (own, new): (Vec<ElementInfo>, Vec<ElementInfo>) = visible
                .filter(|w| w.pid == Some(pid) || !before.contains(&window_key(w)))
                .partition(|w| w.pid == Some(pid));
            let old_pids: HashSet<&str> = before.iter().filter_map(|k| k.split(' ').next()).collect();
            let fresh = |w: &&ElementInfo| !old_pids.contains(format!("{:?}", w.pid).as_str());
            let named = |w: &&ElementInfo| !stem.is_empty() && w.name.to_lowercase().contains(stem);
            let found = match exited {
                None if !own.is_empty() => own.into_iter().next(),
                // A launcher that stays up while another process opens the window (the
                // Store Notepad's first start): after a while, take a new window of a new
                // process whose title names the program.
                None if started.elapsed() >= HAND_OFF_AFTER => new.iter().find(|w| fresh(w) && named(w)).cloned(),
                None => None,
                Some(_) => new
                    .iter()
                    .find(|w| fresh(w) && named(w))
                    .or_else(|| new.iter().find(fresh))
                    .or(new.first())
                    .cloned(),
            };
            if let Some(w) = found {
                return Ok(w);
            }
        }
        if Instant::now() >= deadline {
            if let Some(status) = exited {
                return Err(exited_early(status));
            }
            return Err(EngineError::new(
                ErrorKind::Timeout,
                format!("timed out after {}ms waiting for a window of process {pid}", timeout.as_millis()),
            )
            .hint("raise timeoutMs for slow apps, or pass waitForWindow: false"));
        }
        std::thread::sleep(POLL);
    }
}

fn exited_early(status: std::process::ExitStatus) -> EngineError {
    EngineError::new(ErrorKind::Backend, format!("the app exited ({status}) before it showed a window"))
        .hint("some apps hand off to an already running instance; find its window with windows.list instead")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn program_stems() {
        assert_eq!(program_stem("notepad.exe"), "notepad");
        assert_eq!(program_stem(r"C:\Windows\System32\calc.exe"), "calc");
        assert_eq!(program_stem("/usr/bin/gnome-calculator"), "gnome-calculator");
        assert_eq!(program_stem("/System/Applications/TextEdit.app"), "textedit");
    }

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

#[cfg(test)]
mod hand_off_tests {
    use super::showed_window;

    #[test]
    fn a_pid_with_a_window_before_the_launch_is_not_fresh() {
        let before = ["Some(42) \"Untitled - Notepad\" None".to_string(), "None \"Taskbar\" None".to_string()];
        assert!(showed_window(before.iter(), 42));
        assert!(!showed_window(before.iter(), 4));
        assert!(!showed_window(before.iter(), 420));
    }
}
