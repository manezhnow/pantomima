//! End-to-end smoke tests of the real binary on Linux, over stdio, against the in-memory fake
//! platform (PANTOMIMA_SPIKE_PLATFORM=fake). Windows and macOS builds have no fake.
#![cfg(not(any(windows, target_os = "macos")))]

use std::io::{BufRead, BufReader, Write};
use std::process::{Child, ChildStdin, Command, Stdio};
use std::sync::mpsc;
use std::time::{Duration, Instant};

use serde_json::{json, Value};

const REPLY_TIMEOUT: Duration = Duration::from_secs(15);

struct Driver {
    child: Child,
    stdin: Option<ChildStdin>,
    lines: mpsc::Receiver<String>,
    next_id: i64,
}

impl Driver {
    fn start(mode: &str) -> Driver {
        let mut child = Command::new(env!("CARGO_BIN_EXE_pantomima-spike"))
            .arg(mode)
            .env("PANTOMIMA_SPIKE_PLATFORM", "fake")
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::inherit())
            .spawn()
            .expect("start the driver");
        let stdout = child.stdout.take().unwrap();
        let (tx, lines) = mpsc::channel();
        std::thread::spawn(move || {
            for line in BufReader::new(stdout).lines() {
                let Ok(line) = line else { break };
                if tx.send(line).is_err() {
                    break;
                }
            }
        });
        let stdin = child.stdin.take();
        Driver { child, stdin, lines, next_id: 0 }
    }

    fn send_raw(&mut self, bytes: &[u8]) {
        let stdin = self.stdin.as_mut().unwrap();
        stdin.write_all(bytes).unwrap();
        stdin.write_all(b"\n").unwrap();
        stdin.flush().unwrap();
    }

    fn line(&mut self) -> Value {
        let line = self.lines.recv_timeout(REPLY_TIMEOUT).expect("a reply line in time");
        serde_json::from_str(&line).unwrap_or_else(|e| panic!("reply is not JSON ({e}): {line}"))
    }

    fn raw(&mut self, bytes: &[u8]) -> Value {
        self.send_raw(bytes);
        self.line()
    }

    /// One request; the whole reply (result or error).
    fn request(&mut self, method: &str, params: Value) -> Value {
        self.next_id += 1;
        let id = self.next_id;
        let req = json!({"jsonrpc": "2.0", "id": id, "method": method, "params": params});
        self.send_raw(req.to_string().as_bytes());
        let reply = self.line();
        assert_eq!(reply["id"], json!(id), "{reply}");
        assert_eq!(reply["jsonrpc"], json!("2.0"));
        reply
    }

    fn ok(&mut self, method: &str, params: Value) -> Value {
        let r = self.request(method, params);
        assert!(r.get("error").is_none(), "{method} failed: {r}");
        r["result"].clone()
    }

    fn err(&mut self, method: &str, params: Value) -> Value {
        let r = self.request(method, params);
        r.get("error").cloned().unwrap_or_else(|| panic!("{method} should have failed: {r}"))
    }

    /// Close stdin and wait for the exit code.
    fn finish(mut self) -> i32 {
        drop(self.stdin.take());
        let start = Instant::now();
        loop {
            if let Some(status) = self.child.try_wait().unwrap() {
                return status.code().unwrap_or(-1);
            }
            assert!(start.elapsed() < Duration::from_secs(10), "the driver did not exit after stdin closed");
            std::thread::sleep(Duration::from_millis(20));
        }
    }
}

impl Drop for Driver {
    fn drop(&mut self) {
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}

#[test]
fn bad_input_is_a_protocol_error_not_a_crash() {
    let mut d = Driver::start("rpc");
    assert_eq!(d.raw(b"{not json")["error"]["code"], json!(-32700));
    assert_eq!(d.raw(&[0x7B, 0xFF, 0xFE, 0x7D])["error"]["code"], json!(-32700));
    assert_eq!(d.raw(b"[]")["error"]["code"], json!(-32600));
    assert_eq!(d.raw(br#"{"jsonrpc":"2.0","id":"x","method":"hello"}"#)["id"], json!("x"));
    assert_eq!(d.err("no.such.method", json!({}))["code"], json!(-32601));
    assert_eq!(d.err("app.launch", json!({"path": 3}))["code"], json!(-32602));
    assert_eq!(d.err("locator.count", json!({"appId": "app-1", "selector": {}}))["code"], json!(-32602));
    assert_eq!(
        d.err("locator.count", json!({"appId": "app-1", "selector": {"role": "dialog"}}))["code"],
        json!(-32602)
    );
    // A notification gets no reply: the next line answers the next request.
    d.send_raw(br#"{"jsonrpc":"2.0","method":"hello"}"#);
    let hello = d.ok("hello", json!({}));
    assert_eq!(hello["stack"], json!("rust"));
    assert!(hello["capabilities"].as_array().unwrap().contains(&json!("locator.click")));
    assert_eq!(d.finish(), 0);
}

fn sel(app: &str, selector: Value) -> Value {
    json!({"appId": app, "selector": selector})
}

#[test]
fn the_fixture_scenario_over_json_rpc() {
    let mut d = Driver::start("rpc");
    let launched = d.ok("app.launch", json!({"path": "/fixtures/PantomimaTestApp", "timeoutMs": 5000}));
    let app = launched["appId"].as_str().unwrap().to_string();
    assert!(launched["pid"].as_u64().unwrap() > 0);

    let snap = d.ok("snapshot", json!({"appId": app}));
    assert_eq!(snap["tree"]["role"], json!("application"));
    assert_eq!(snap["tree"]["children"][0]["name"], json!("Pantomima Test App"));
    let text = snap.to_string();
    assert!(text.contains(r#""testId":"editor""#));
    let bare = d.ok("snapshot", json!({"appId": app, "props": []}));
    let window = &bare["tree"]["children"][0];
    assert_eq!(window.as_object().unwrap().keys().collect::<Vec<_>>(), vec!["children", "ref", "role"]);
    assert_eq!(d.err("snapshot", json!({"appId": app, "props": ["colour"]}))["code"], json!(-32602));

    let fill = d.ok("locator.fill", json!({"appId": app, "selector": {"testId": "editor"}, "value": "hello bake-off"}));
    assert_eq!(fill, json!({"route": "value", "effect": "confirmed"}));
    d.ok("locator.click", sel(&app, json!({"testId": "save"})));
    let mut expect = sel(&app, json!({"testId": "status"}));
    expect["condition"] = json!("text");
    expect["expected"] = json!("Saved: hello bake-off");
    d.ok("locator.expect", expect);

    // Publish turns on 800 ms after launch; the click waits for it.
    let r = d.ok("locator.click", sel(&app, json!({"testId": "publish"})));
    assert_eq!(r["route"], json!("invoke"));

    let start = Instant::now();
    let mut p = sel(&app, json!({"testId": "cancel"}));
    p["timeoutMs"] = json!(1000);
    let e = d.err("locator.click", p);
    let took = start.elapsed();
    assert_eq!(e["code"], json!(-32000));
    assert_eq!(e["data"]["kind"], json!("timeout"));
    assert_eq!(e["data"]["last"]["matches"], json!(1));
    assert!(took >= Duration::from_millis(950) && took < Duration::from_millis(1500), "{took:?}");

    let start = Instant::now();
    let e = d.err("locator.click", sel(&app, json!({"role": "button"})));
    assert_eq!(e["data"]["kind"], json!("strict"));
    assert!(e["data"]["candidates"].as_array().unwrap().len() > 1);
    assert!(start.elapsed() < Duration::from_millis(500));

    let wrap = d.ok("locator.click", sel(&app, json!({"testId": "wrap"})));
    assert_eq!(wrap, json!({"route": "toggle", "effect": "confirmed"}));
    let e = d.err("locator.click", sel(&app, json!({"testId": "colorTile"})));
    assert_eq!(e["data"]["kind"], json!("no_semantic_route"));

    d.ok("locator.click", sel(&app, json!({"role": "tabitem", "name": "Catalog"})));
    let count = d.ok("locator.count", sel(&app, json!({"role": "listitem", "text": "Part "})));
    assert_eq!(count["count"], json!(1500));
    let mut hidden = sel(&app, json!({"testId": "no-such-thing"}));
    hidden["condition"] = json!("hidden");
    d.ok("locator.expect", hidden);
    let mut last = sel(&app, json!({"role": "listitem", "name": "Part 1500"}));
    last["condition"] = json!("visible");
    last["timeoutMs"] = json!(200);
    assert_eq!(d.err("locator.expect", last)["data"]["kind"], json!("timeout"), "the last item is offscreen");

    let shot = d.ok("window.screenshot", json!({"appId": app}));
    assert!(shot["pngBase64"].as_str().unwrap().starts_with("iVBORw0KGgo"), "PNG magic in base64");
    assert!(d.ok("system.foreground", json!({}))["cursorX"].is_i64());
    assert!(d.ok("driver.stats", json!({}))["rssBytes"].as_u64().unwrap() > 0);

    let attached = d.ok("app.attach", json!({"pid": 4242}))["appId"].as_str().unwrap().to_string();
    assert_eq!(d.err("app.close", json!({"appId": attached}))["data"]["kind"], json!("not_owned"));
    assert_eq!(d.err("app.attach", json!({"pid": 1}))["data"]["kind"], json!("app_not_found"));
    assert_eq!(d.err("app.launch", json!({"path": "/no/such/app"}))["data"]["kind"], json!("app_not_found"));

    d.ok("app.close", json!({"appId": app}));
    assert_eq!(d.err("locator.count", sel(&app, json!({"role": "button"})))["data"]["kind"], json!("app_not_found"));
    d.ok("app.launch", json!({"path": "/fixtures/second"}));
    assert_eq!(d.finish(), 0);
}

#[test]
fn mcp_tools_drive_the_fixture_by_ref() {
    let mut d = Driver::start("mcp");
    let init = d.ok(
        "initialize",
        json!({"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "smoke", "version": "1"}}),
    );
    assert_eq!(init["serverInfo"]["name"], json!("pantomima-spike"));
    d.send_raw(br#"{"jsonrpc":"2.0","method":"notifications/initialized"}"#);
    let tools = d.ok("tools/list", json!({}));
    let mut names: Vec<&str> = tools["tools"].as_array().unwrap().iter().map(|t| t["name"].as_str().unwrap()).collect();
    names.sort();
    assert_eq!(names, vec!["click", "fill", "launch", "screenshot", "snapshot"]);

    let call = |d: &mut Driver, name: &str, args: Value| d.ok("tools/call", json!({"name": name, "arguments": args}));
    let text = |r: &Value| r["content"][0]["text"].as_str().unwrap_or_default().to_string();

    let launched = text(&call(&mut d, "launch", json!({"path": "/fixtures/app"})));
    let app = launched.split_whitespace().next().unwrap().trim_start_matches("appId=").to_string();
    let snap = text(&call(&mut d, "snapshot", json!({"appId": app})));
    let ref_of = |snap: &str, marker: &str| -> String {
        let line = snap.lines().find(|l| l.contains(marker)).unwrap_or_else(|| panic!("{marker} in {snap}"));
        line.rsplit("[ref=").next().unwrap().trim_end_matches(']').to_string()
    };
    assert!(snap.starts_with("- application "), "{snap}");
    assert!(snap.contains("  - window \"Pantomima Test App\""), "{snap}");
    let editor = ref_of(&snap, "[testId=editor]");
    let save = ref_of(&snap, "[testId=save]");

    let r = call(&mut d, "fill", json!({"appId": app, "ref": editor, "value": "by ref"}));
    assert_eq!(text(&r), "route=value effect=confirmed");
    let r = call(&mut d, "click", json!({"appId": app, "ref": save}));
    assert_eq!(text(&r), "route=invoke effect=unverified");
    let snap2 = text(&call(&mut d, "snapshot", json!({"appId": app})));
    assert!(snap2.contains("\"Saved: by ref\""), "{snap2}");

    let stale = call(&mut d, "click", json!({"appId": app, "ref": save}));
    assert_eq!(stale["isError"], json!(true));
    assert!(text(&stale).starts_with("stale_ref:"), "{stale}");

    let shot = call(&mut d, "screenshot", json!({"appId": app}));
    assert_eq!(shot["content"][0]["type"], json!("image"));
    assert_eq!(shot["content"][0]["mimeType"], json!("image/png"));
    assert_eq!(d.finish(), 0);
}

#[test]
fn unknown_mode_is_a_usage_error() {
    let out = Command::new(env!("CARGO_BIN_EXE_pantomima-spike")).arg("serve").output().unwrap();
    assert_eq!(out.status.code(), Some(2));
}

#[test]
fn without_the_fake_linux_has_no_platform() {
    let out = Command::new(env!("CARGO_BIN_EXE_pantomima-spike"))
        .env_remove("PANTOMIMA_SPIKE_PLATFORM")
        .stdin(Stdio::null())
        .output()
        .unwrap();
    assert_eq!(out.status.code(), Some(1));
    assert!(String::from_utf8_lossy(&out.stderr).contains("PANTOMIMA_SPIKE_PLATFORM=fake"));
}
