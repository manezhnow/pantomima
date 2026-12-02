//! `app.launch` against a real GTK app, through the driver binary.
//!
//! Needs a desktop session with the AT-SPI bus and `PANTOMIMA_LINUX_E2E=1`, like
//! `pantomima-backend-linux`'s GTK tests:
//! `scripts/with-linux-desktop.sh cargo test -p pantomima-driver --test launch_linux`.
#![cfg(target_os = "linux")]

use std::io::{BufRead, BufReader, Write};
use std::path::PathBuf;
use std::process::{Child, ChildStdin, ChildStdout, Command, Stdio};

use serde_json::{json, Value};

struct Driver {
    child: Child,
    stdin: ChildStdin,
    stdout: BufReader<ChildStdout>,
    next_id: u64,
}

impl Driver {
    fn start() -> Self {
        let mut child = Command::new(env!("CARGO_BIN_EXE_pantomima-driver"))
            .args(["--backend", "linux-atspi"])
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .spawn()
            .expect("start the driver");
        let stdin = child.stdin.take().unwrap();
        let stdout = BufReader::new(child.stdout.take().unwrap());
        Driver { child, stdin, stdout, next_id: 1 }
    }

    fn call(&mut self, method: &str, params: Value) -> Value {
        let id = self.next_id;
        self.next_id += 1;
        let line = json!({"jsonrpc": "2.0", "id": id, "method": method, "params": params});
        writeln!(self.stdin, "{line}").unwrap();
        let mut reply = String::new();
        self.stdout.read_line(&mut reply).unwrap();
        serde_json::from_str(&reply).unwrap()
    }
}

/// True while the process exists and is not a zombie waiting to be reaped.
fn pid_alive(pid: u64) -> bool {
    std::fs::read_to_string(format!("/proc/{pid}/stat"))
        .is_ok_and(|s| s.rsplit_once(')').is_some_and(|(_, rest)| !rest.trim_start().starts_with('Z')))
}

#[test]
fn launches_drives_and_closes_a_gtk_app() {
    if std::env::var("PANTOMIMA_LINUX_E2E").as_deref() != Ok("1") {
        return;
    }
    let script = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../fixtures/apps/gtk3_test_app.py");
    let python = std::env::var("PANTOMIMA_PYTHON").unwrap_or_else(|_| "python3".into());
    let mut d = Driver::start();

    let r = d.call("app.launch", json!({"path": python, "args": [script], "timeoutMs": 20000}));
    let pid = r["result"]["pid"].as_u64().unwrap_or_else(|| panic!("{r}"));
    assert_eq!(r["result"]["window"]["name"], "Pantomima Test App", "{r}");
    assert_eq!(r["result"]["window"]["pid"], pid);

    let scoped = format!("role=window[pid={pid}] >> role=button[name=\"Save\"]");
    let r = d.call("locator.click", json!({ "selector": scoped }));
    assert_eq!(r["result"]["route"], "semantic", "{r}");

    let r = d.call("app.close", json!({ "pid": pid }));
    assert!(r.get("result").is_some(), "{r}");
    assert!(!pid_alive(pid), "the app should be gone after app.close");

    // Apps still open at shutdown are closed with the driver.
    let r = d.call("app.launch", json!({"path": python, "args": [script], "timeoutMs": 20000}));
    let pid = r["result"]["pid"].as_u64().unwrap_or_else(|| panic!("{r}"));
    d.call("shutdown", Value::Null);
    d.child.wait().unwrap();
    assert!(!pid_alive(pid), "the driver should close its apps on shutdown");
}
