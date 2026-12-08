//! Processes on macOS: starting a bundle's executable directly (so the pid is ours), signals, and
//! the driver's own memory.

use std::path::{Path, PathBuf};

use objc2_foundation::{NSBundle, NSString};
use spike_ports::{PResult, Pid, PlatformError, PlatformErrorKind, ProcessStats};

/// The executable to run for `path`: an `.app` bundle's `CFBundleExecutable`, or `path` itself.
pub fn executable(path: &str) -> PResult<PathBuf> {
    let p = Path::new(path);
    if p.is_dir() {
        let from_bundle = NSBundle::bundleWithPath(&NSString::from_str(path))
            .and_then(|b| b.executablePath())
            .map(|s| PathBuf::from(s.to_string()));
        // Without a readable Info.plist, the usual layout: Contents/MacOS/<bundle name>.
        let guess = p.file_stem().map(|stem| p.join("Contents").join("MacOS").join(stem));
        let exe = from_bundle.or(guess).filter(|e| e.is_file());
        return exe.ok_or_else(|| {
            PlatformError::new(PlatformErrorKind::AppGone, format!("{path} has no executable (CFBundleExecutable)"))
        });
    }
    if p.is_file() {
        return Ok(p.to_path_buf());
    }
    Err(PlatformError::new(PlatformErrorKind::AppGone, format!("{path} does not exist")))
}

pub fn signal(pid: Pid, sig: libc::c_int) -> PResult<()> {
    // SAFETY: kill has no memory preconditions.
    if unsafe { libc::kill(pid as libc::pid_t, sig) } == 0 {
        Ok(())
    } else {
        let e = std::io::Error::last_os_error();
        let kind = match e.raw_os_error() {
            Some(libc::ESRCH) => PlatformErrorKind::AppGone,
            _ => PlatformErrorKind::Failed,
        };
        Err(PlatformError::new(kind, format!("signal {sig} to {pid}: {e}")))
    }
}

/// Whether a process the driver did not start exists (EPERM: it exists, it is just not ours).
pub fn is_alive(pid: Pid) -> bool {
    // SAFETY: signal 0 only checks.
    let status = unsafe { libc::kill(pid as libc::pid_t, 0) };
    status == 0 || std::io::Error::last_os_error().raw_os_error() == Some(libc::EPERM)
}

pub fn name(pid: Pid) -> String {
    let mut buf = [0u8; 256];
    // SAFETY: the buffer and its size describe valid memory.
    let n = unsafe { libc::proc_name(pid as libc::c_int, buf.as_mut_ptr().cast(), buf.len() as u32) };
    if n <= 0 {
        return format!("pid {pid}");
    }
    String::from_utf8_lossy(&buf[..n as usize]).into_owned()
}

pub fn stats() -> PResult<ProcessStats> {
    let mut info: libc::proc_taskinfo = unsafe { std::mem::zeroed() };
    let size = std::mem::size_of::<libc::proc_taskinfo>() as libc::c_int;
    // SAFETY: `info` is a properly sized out buffer for PROC_PIDTASKINFO.
    let n = unsafe {
        libc::proc_pidinfo(
            libc::getpid(),
            libc::PROC_PIDTASKINFO,
            0,
            (&mut info as *mut libc::proc_taskinfo).cast(),
            size,
        )
    };
    if n != size {
        return Err(PlatformError::new(PlatformErrorKind::Failed, "proc_pidinfo(PROC_PIDTASKINFO) failed"));
    }
    Ok(ProcessStats { rss_bytes: info.pti_resident_size, handle_count: None })
}
