//! Processes and top-level windows through Win32: launch bookkeeping, WM_CLOSE, kill, the
//! foreground window, the driver's own resources.

use std::path::Path;

use spike_ports::{Foreground, PResult, Pid, PlatformError, PlatformErrorKind, ProcessStats};
use windows::core::BOOL;
use windows::Win32::Foundation::{CloseHandle, HANDLE, HWND, LPARAM, POINT, STILL_ACTIVE, WPARAM};
use windows::Win32::System::ProcessStatus::{GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS};
use windows::Win32::System::Threading::{
    GetCurrentProcess, GetExitCodeProcess, GetProcessHandleCount, OpenProcess, QueryFullProcessImageNameW,
    TerminateProcess, PROCESS_NAME_WIN32, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_TERMINATE,
};
use windows::Win32::UI::WindowsAndMessaging::{
    EnumWindows, GetCursorPos, GetForegroundWindow, GetWindowTextW, GetWindowThreadProcessId, IsWindowVisible,
    PostMessageW, WM_CLOSE,
};

fn failed(context: &str, e: windows::core::Error) -> PlatformError {
    PlatformError::new(PlatformErrorKind::Failed, format!("{context}: {e}"))
}

/// A process handle that closes itself.
struct Process(HANDLE);

impl Process {
    fn open(pid: Pid, access: windows::Win32::System::Threading::PROCESS_ACCESS_RIGHTS) -> Option<Process> {
        // SAFETY: OpenProcess has no preconditions; the handle is closed on drop.
        unsafe { OpenProcess(access, false, pid) }.ok().map(Process)
    }
}

impl Drop for Process {
    fn drop(&mut self) {
        // SAFETY: the handle came from OpenProcess and is closed once.
        let _ = unsafe { CloseHandle(self.0) };
    }
}

/// Whether a process the driver did not start is still running.
pub fn is_alive(pid: Pid) -> bool {
    let Some(p) = Process::open(pid, PROCESS_QUERY_LIMITED_INFORMATION) else {
        return false;
    };
    let mut code = 0u32;
    // SAFETY: a valid process handle and an out pointer to a local.
    unsafe { GetExitCodeProcess(p.0, &mut code) }.is_ok() && code == STILL_ACTIVE.0 as u32
}

pub fn terminate(pid: Pid) -> PResult<()> {
    let p = Process::open(pid, PROCESS_TERMINATE)
        .ok_or_else(|| PlatformError::new(PlatformErrorKind::AppGone, format!("cannot open process {pid}")))?;
    // SAFETY: a valid process handle with PROCESS_TERMINATE access.
    unsafe { TerminateProcess(p.0, 1) }.map_err(|e| failed("TerminateProcess", e))
}

/// The executable's file name without extension, for the application root.
pub fn process_name(pid: Pid) -> String {
    let fallback = || format!("pid {pid}");
    let Some(p) = Process::open(pid, PROCESS_QUERY_LIMITED_INFORMATION) else {
        return fallback();
    };
    let mut buf = [0u16; 1024];
    let mut len = buf.len() as u32;
    // SAFETY: the buffer and its length describe valid memory.
    let ok = unsafe {
        QueryFullProcessImageNameW(p.0, PROCESS_NAME_WIN32, windows::core::PWSTR(buf.as_mut_ptr()), &mut len)
    };
    if ok.is_err() {
        return fallback();
    }
    let path = String::from_utf16_lossy(&buf[..len as usize]);
    Path::new(&path).file_stem().map_or_else(fallback, |s| s.to_string_lossy().into_owned())
}

struct Search {
    pid: Pid,
    visible_only: bool,
    found: Vec<HWND>,
}

unsafe extern "system" fn collect(hwnd: HWND, lparam: LPARAM) -> BOOL {
    // SAFETY: lparam is the &mut Search that `top_level_windows` passed, alive for the call.
    let search = unsafe { &mut *(lparam.0 as *mut Search) };
    let mut owner = 0u32;
    // SAFETY: hwnd comes from EnumWindows; the out pointer is a local.
    unsafe { GetWindowThreadProcessId(hwnd, Some(&mut owner)) };
    if owner == search.pid && (!search.visible_only || unsafe { IsWindowVisible(hwnd) }.as_bool()) {
        search.found.push(hwnd);
    }
    BOOL(1)
}

/// The process's top-level windows, frontmost first (EnumWindows walks the Z order).
pub fn top_level_windows(pid: Pid, visible_only: bool) -> Vec<HWND> {
    let mut search = Search { pid, visible_only, found: Vec::new() };
    // SAFETY: the callback only touches `search`, which outlives the call.
    let _ = unsafe { EnumWindows(Some(collect), LPARAM(&mut search as *mut Search as isize)) };
    search.found
}

/// WM_CLOSE to each visible top-level window: what the close box does.
pub fn post_close(pid: Pid) -> PResult<()> {
    for hwnd in top_level_windows(pid, true) {
        // SAFETY: posting a message has no memory preconditions; a dead hwnd just fails.
        let _ = unsafe { PostMessageW(Some(hwnd), WM_CLOSE, WPARAM(0), LPARAM(0)) };
    }
    Ok(())
}

pub fn foreground() -> PResult<Foreground> {
    // SAFETY: plain Win32 calls with out pointers to locals.
    unsafe {
        let hwnd = GetForegroundWindow();
        let mut pid = 0u32;
        let mut title = [0u16; 512];
        let mut len = 0;
        if !hwnd.is_invalid() {
            GetWindowThreadProcessId(hwnd, Some(&mut pid));
            len = GetWindowTextW(hwnd, &mut title).max(0) as usize;
        }
        let mut cursor = POINT::default();
        GetCursorPos(&mut cursor).map_err(|e| failed("GetCursorPos", e))?;
        Ok(Foreground { pid, title: String::from_utf16_lossy(&title[..len]), cursor_x: cursor.x, cursor_y: cursor.y })
    }
}

pub fn stats() -> PResult<ProcessStats> {
    // SAFETY: the pseudo handle of this process and out pointers to locals.
    unsafe {
        let me = GetCurrentProcess();
        let mut counters =
            PROCESS_MEMORY_COUNTERS { cb: std::mem::size_of::<PROCESS_MEMORY_COUNTERS>() as u32, ..Default::default() };
        GetProcessMemoryInfo(me, &mut counters, counters.cb).map_err(|e| failed("GetProcessMemoryInfo", e))?;
        let mut handles = 0u32;
        let handle_count = GetProcessHandleCount(me, &mut handles).ok().map(|_| handles);
        Ok(ProcessStats { rss_bytes: counters.WorkingSetSize as u64, handle_count })
    }
}
