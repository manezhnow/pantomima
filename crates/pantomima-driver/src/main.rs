//! `pantomima-driver`: JSON-RPC 2.0 over stdio, one message per line.
//!
//! ```text
//! pantomima-driver [--backend auto|mock|windows-uia|macos-ax|linux-atspi] [--fixture PATH]
//! ```
//!
//! Methods are listed in `docs/protocol.md`.

mod apps;

use std::io::{BufRead, Write};
use std::time::Duration;

use base64::Engine as _;
use pantomima_core::{
    Action, Backend, BackendError, CaptureKind, EngineError, InspectOptions, Pointer, RecordOptions, Session,
    SnapshotOptions, WaitState, DEFAULT_TIMEOUT,
};
use pantomima_protocol::{
    ClickParams, DragToParams, ErrorData, ErrorKind, FillParams, Hello, InspectParams, LaunchParams, LocatorParams,
    MouseButton, PidParams, PressParams, RecorderStartParams, Request, Response, RpcError, Screenshot, ScrollParams,
    SelectOptionParams, SnapshotParams, WaitForParams, WaitForState, PROTOCOL_VERSION,
};
use serde::Deserialize;
use serde_json::{json, Value};

fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    if args.iter().any(|a| a == "--version" || a == "-V") {
        println!("pantomima-driver {}", env!("CARGO_PKG_VERSION"));
        return;
    }
    let backend = match backend_from_args(&args) {
        Ok(b) => b,
        Err(msg) => {
            eprintln!("pantomima-driver: {msg}");
            std::process::exit(2);
        }
    };
    let (backend, mut trace) = match Trace::from_env() {
        Some(mut t) => {
            let (traced, handle) = pantomima_core::trace::Traced::new(backend);
            t.handle = handle;
            (Box::new(traced) as Box<dyn Backend>, Some(t))
        }
        None => (backend, None),
    };
    let mut driver = Driver::new(Session::new(backend));

    let stdin = std::io::stdin();
    let mut stdout = std::io::stdout().lock();
    for line in stdin.lock().lines() {
        let Ok(line) = line else { break };
        if line.trim().is_empty() {
            continue;
        }
        let started = std::time::Instant::now();
        let (response, stop) = handle_line(&mut driver, &line);
        if let Some(t) = trace.as_mut() {
            t.write(&line, response.as_ref(), started.elapsed());
        }
        if let Some(response) = response {
            let text = serde_json::to_string(&response).expect("response serializes");
            if writeln!(stdout, "{text}").and_then(|_| stdout.flush()).is_err() {
                break;
            }
        }
        if stop {
            break;
        }
    }
    driver.session.stop_recording();
    driver.apps.close_all();
}

/// `PANTOMIMA_TRACE=<file>` (or `stderr`): one JSON line per request with its time and the
/// time spent in each backend method, so a slow step splits into tree reads, actions and the
/// rest (engine polling, fixed waits).
struct Trace {
    out: Box<dyn Write>,
    handle: pantomima_core::trace::TraceHandle,
}

impl Trace {
    fn from_env() -> Option<Self> {
        let target = std::env::var("PANTOMIMA_TRACE").ok().filter(|v| !v.is_empty())?;
        let out: Box<dyn Write> = if target == "stderr" {
            Box::new(std::io::stderr())
        } else {
            match std::fs::OpenOptions::new().create(true).append(true).open(&target) {
                Ok(f) => Box::new(f),
                Err(e) => {
                    eprintln!("pantomima-driver: cannot open PANTOMIMA_TRACE file {target}: {e}");
                    return None;
                }
            }
        };
        Some(Trace { out, handle: Default::default() })
    }

    fn write(&mut self, line: &str, response: Option<&Response>, elapsed: Duration) {
        let req: Value = serde_json::from_str(line).unwrap_or(Value::Null);
        let ms = |d: Duration| (d.as_secs_f64() * 10_000.0).round() / 10.0;
        let stats = self.handle.take();
        let in_backend: Duration = stats.values().map(|s| s.time).sum();
        let backend: serde_json::Map<String, Value> = stats
            .iter()
            .map(|(name, s)| (name.to_string(), json!({"calls": s.calls, "ms": ms(s.time), "nodes": s.nodes})))
            .collect();
        let entry = json!({
            "method": req["method"],
            "selector": req["params"]["selector"],
            "ok": response.is_some_and(|r| r.error.is_none()),
            "ms": ms(elapsed),
            "backendMs": ms(in_backend),
            "otherMs": ms(elapsed.saturating_sub(in_backend)),
            "backend": backend,
        });
        let _ = writeln!(self.out, "{entry}").and_then(|_| self.out.flush());
    }
}

/// Everything one driver process owns.
struct Driver {
    session: Session,
    apps: apps::Apps,
}

impl Driver {
    fn new(session: Session) -> Self {
        Driver { session, apps: apps::Apps::default() }
    }
}

fn backend_from_args(args: &[String]) -> Result<Box<dyn Backend>, String> {
    let value = |flag: &str| args.iter().position(|a| a == flag).and_then(|i| args.get(i + 1)).cloned();
    let name = value("--backend").unwrap_or_else(|| "auto".into());
    let name = if name == "auto" { platform_backend().to_string() } else { name };
    let unsupported = |e: BackendError| e.to_string();
    match name.as_str() {
        "mock" => {
            let path = value("--fixture").ok_or("--backend mock needs --fixture PATH")?;
            let json = std::fs::read_to_string(&path).map_err(|e| format!("cannot read {path}: {e}"))?;
            Ok(Box::new(pantomima_backend_mock::MockBackend::from_json(&json)?))
        }
        "windows-uia" => pantomima_backend_windows::connect().map_err(unsupported),
        "macos-ax" => pantomima_backend_macos::connect().map_err(unsupported),
        "linux-atspi" => pantomima_backend_linux::connect().map_err(unsupported),
        other => Err(format!("unknown backend `{other}`")),
    }
}

fn platform_backend() -> &'static str {
    if cfg!(target_os = "windows") {
        pantomima_backend_windows::NAME
    } else if cfg!(target_os = "macos") {
        pantomima_backend_macos::NAME
    } else {
        pantomima_backend_linux::NAME
    }
}

/// Returns the response to write (none for notifications) and whether to stop.
fn handle_line(driver: &mut Driver, line: &str) -> (Option<Response>, bool) {
    let req: Request = match serde_json::from_str(line) {
        Ok(r) => r,
        Err(e) => {
            return (
                Some(Response::err(
                    Value::Null,
                    RpcError { code: -32700, message: format!("parse error: {e}"), data: None },
                )),
                false,
            )
        }
    };
    if req.method == "shutdown" {
        return (Some(Response::ok(req.id, Value::Null)), true);
    }
    let id = req.id.clone();
    let response = match dispatch(driver, &req.method, req.params) {
        Ok(v) => Response::ok(id, v),
        Err(e) => Response::err(id, e),
    };
    (Some(response), false)
}

/// Most clicks `locator.click` makes in a row (a triple click selects a line or paragraph).
const MAX_CLICK_COUNT: u32 = 3;
/// Most wheel notches `locator.scroll` turns in one call, per axis.
const MAX_SCROLL: i32 = 100;

fn dispatch(driver: &mut Driver, method: &str, params: Value) -> Result<Value, RpcError> {
    let session = &mut driver.session;
    match method {
        "hello" => Ok(to_value(&Hello {
            protocol_version: PROTOCOL_VERSION,
            driver_version: env!("CARGO_PKG_VERSION").into(),
            backend: session.backend_name().into(),
            platform: std::env::consts::OS.into(),
        })),
        "windows.list" => Ok(to_value(&session.windows().map_err(engine_error)?)),
        "snapshot" => {
            let p: SnapshotParams = parse_optional(params)?;
            let snap = session.snapshot(&SnapshotOptions { scope: p.scope, depth: p.depth }).map_err(engine_error)?;
            Ok(to_value(&snap))
        }
        "inspect" => {
            let p: InspectParams = parse_optional(params)?;
            let options = InspectOptions { scope: p.scope, depth: p.depth, ignore_pids: p.ignore_pids };
            Ok(to_value(&session.inspect(&options).map_err(engine_error)?))
        }
        "recorder.start" => {
            let ignore_pids = parse_optional::<RecorderStartParams>(params)?.ignore_pids;
            session.start_recording(RecordOptions { ignore_pids }).map_err(engine_error)?;
            Ok(Value::Null)
        }
        "recorder.poll" => Ok(to_value(&session.recorded_actions().map_err(engine_error)?)),
        "recorder.stop" => {
            session.stop_recording();
            Ok(Value::Null)
        }
        "locator.count" => {
            let p: LocatorParams = parse(params)?;
            Ok(json!(session.count(&p.selector).map_err(engine_error)?))
        }
        "locator.info" => {
            let p: LocatorParams = parse(params)?;
            Ok(to_value(&session.info(&p.selector, timeout(p.timeout_ms)).map_err(engine_error)?))
        }
        "locator.click" => {
            let p: ClickParams = parse(params)?;
            act(session, &p.selector, p.timeout_ms, click_action(&p)?)
        }
        "locator.fill" => {
            let p: FillParams = parse(params)?;
            act(session, &p.selector, p.timeout_ms, Action::Fill(p.text))
        }
        "locator.press" => {
            let p: PressParams = parse(params)?;
            let chord = session.chord(&p.key).map_err(|e| invalid(&e))?;
            act(session, &p.selector, p.timeout_ms, Action::Press(chord))
        }
        "locator.selectOption" => {
            let p: SelectOptionParams = parse(params)?;
            act(session, &p.selector, p.timeout_ms, Action::SelectOption(p.option))
        }
        "locator.scroll" => {
            let p: ScrollParams = parse(params)?;
            act(session, &p.selector, p.timeout_ms, scroll_action(&p)?)
        }
        "locator.select" | "locator.expand" | "locator.collapse" | "locator.hover" => {
            let p: LocatorParams = parse(params)?;
            let action = match method {
                "locator.select" => Action::Select,
                "locator.expand" => Action::Expand,
                "locator.collapse" => Action::Collapse,
                _ => Action::Pointer(Pointer::Hover),
            };
            act(session, &p.selector, p.timeout_ms, action)
        }
        "locator.dragTo" => {
            let p: DragToParams = parse(params)?;
            Ok(to_value(&session.drag(&p.selector, &p.target, timeout(p.timeout_ms)).map_err(engine_error)?))
        }
        "element.screenshot" | "window.screenshot" => {
            let p: LocatorParams = parse(params)?;
            let kind = if method == "window.screenshot" { CaptureKind::Window } else { CaptureKind::Element };
            let c = session.screenshot(&p.selector, kind, timeout(p.timeout_ms)).map_err(engine_error)?;
            Ok(to_value(&Screenshot {
                mime_type: "image/png".into(),
                data: base64::engine::general_purpose::STANDARD.encode(&c.png),
                width: c.width,
                height: c.height,
                scale: c.scale,
                bounds: c.bounds,
            }))
        }
        "app.launch" => {
            let p: LaunchParams = parse(params)?;
            // Apps take longer to start than elements take to appear.
            let t = p.timeout_ms.map(Duration::from_millis).unwrap_or(LAUNCH_TIMEOUT);
            Ok(to_value(&driver.apps.launch(session, p, t).map_err(engine_error)?))
        }
        "app.close" => {
            let p: PidParams = parse(params)?;
            Ok(to_value(&driver.apps.close(p.pid).map_err(engine_error)?))
        }
        "locator.waitFor" => {
            let p: WaitForParams = parse(params)?;
            let state = match p.state.unwrap_or_default() {
                WaitForState::Attached => WaitState::Attached,
                WaitForState::Detached => WaitState::Detached,
                WaitForState::Visible => WaitState::Visible,
                WaitForState::Hidden => WaitState::Hidden,
            };
            session.wait_for(&p.selector, state, timeout(p.timeout_ms)).map_err(engine_error)?;
            Ok(Value::Null)
        }
        other => Err(RpcError {
            code: -32601,
            message: format!("unknown method `{other}`"),
            data: Some(ErrorData { kind: ErrorKind::MethodNotFound, candidates: vec![], hint: None }),
        }),
    }
}

const LAUNCH_TIMEOUT: Duration = Duration::from_secs(30);

/// A plain left click keeps the semantic route; any other button or count is a pointer gesture.
fn click_action(p: &ClickParams) -> Result<Action, RpcError> {
    let button = p.button.unwrap_or_default();
    let count = p.click_count.unwrap_or(1);
    if !(1..=MAX_CLICK_COUNT).contains(&count) {
        return Err(invalid(&format!("`clickCount` must be 1 to {MAX_CLICK_COUNT}, not {count}")));
    }
    Ok(if button == MouseButton::Left && count == 1 {
        Action::Click
    } else {
        Action::Pointer(Pointer::Click { button, count })
    })
}

fn scroll_action(p: &ScrollParams) -> Result<Action, RpcError> {
    let (dx, dy) = (p.delta_x.unwrap_or(0), p.delta_y.unwrap_or(0));
    if dx == 0 && dy == 0 {
        return Err(invalid("give `deltaX` or `deltaY`, in wheel notches"));
    }
    if dx.abs() > MAX_SCROLL || dy.abs() > MAX_SCROLL {
        return Err(invalid(&format!("scroll at most {MAX_SCROLL} notches per axis in one call")));
    }
    Ok(Action::Pointer(Pointer::Scroll { dx, dy }))
}

fn act(session: &mut Session, selector: &str, timeout_ms: Option<u64>, action: Action) -> Result<Value, RpcError> {
    Ok(to_value(&session.act(selector, &action, timeout(timeout_ms)).map_err(engine_error)?))
}

fn to_value<T: serde::Serialize>(v: &T) -> Value {
    serde_json::to_value(v).expect("protocol types serialize")
}

fn timeout(ms: Option<u64>) -> Duration {
    ms.map(Duration::from_millis).unwrap_or(DEFAULT_TIMEOUT)
}

fn parse<T: for<'de> Deserialize<'de>>(params: Value) -> Result<T, RpcError> {
    serde_json::from_value(params).map_err(|e| invalid(&e.to_string()))
}

/// Params that may be left out entirely (`snapshot`, `inspect`, `recorder.start`).
fn parse_optional<T: for<'de> Deserialize<'de> + Default>(params: Value) -> Result<T, RpcError> {
    if params.is_null() {
        Ok(T::default())
    } else {
        parse(params)
    }
}

fn invalid(msg: &str) -> RpcError {
    RpcError {
        code: -32602,
        message: format!("invalid params: {msg}"),
        data: Some(ErrorData { kind: ErrorKind::InvalidParams, candidates: vec![], hint: None }),
    }
}

fn engine_error(e: EngineError) -> RpcError {
    RpcError { code: -32000, message: e.message.clone(), data: Some(e.data()) }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn session() -> Driver {
        let json = include_str!("../../../fixtures/notepad.json");
        Driver::new(Session::new(Box::new(pantomima_backend_mock::MockBackend::from_json(json).unwrap())))
    }

    fn call(s: &mut Driver, line: &str) -> Value {
        let (r, _) = handle_line(s, line);
        serde_json::to_value(r.unwrap()).unwrap()
    }

    #[test]
    fn hello_reports_protocol_and_backend() {
        let mut s = session();
        let r = call(&mut s, r#"{"jsonrpc":"2.0","id":1,"method":"hello"}"#);
        assert_eq!(r["result"]["protocolVersion"], 1);
        assert_eq!(r["result"]["backend"], "mock");
    }

    #[test]
    fn click_then_read_back() {
        let mut s = session();
        let r =
            call(&mut s, r#"{"jsonrpc":"2.0","id":2,"method":"locator.click","params":{"selector":"testid=save"}}"#);
        assert_eq!(r["result"]["effect"], "confirmed");
        let r =
            call(&mut s, r#"{"jsonrpc":"2.0","id":3,"method":"locator.info","params":{"selector":"testid=status"}}"#);
        assert_eq!(r["result"]["name"], "Saved");
    }

    #[test]
    fn pointer_methods_validate_their_params() {
        let mut s = session();
        let ok = |r: &Value| assert_eq!(r["result"]["route"], "foreground_input", "{r}");
        let bad = |r: &Value| assert_eq!(r["error"]["data"]["kind"], "invalid_params", "{r}");
        let save = json!("testid=save");
        ok(&call(&mut s, &request("locator.hover", json!({"selector": save}))));
        ok(&call(&mut s, &request("locator.click", json!({"selector": save, "button": "right"}))));
        ok(&call(&mut s, &request("locator.click", json!({"selector": save, "clickCount": 2}))));
        ok(&call(&mut s, &request("locator.scroll", json!({"selector": save, "deltaY": -3}))));
        ok(&call(&mut s, &request("locator.dragTo", json!({"selector": save, "target": "testid=editor"}))));
        // A plain click still takes the semantic route.
        let r = call(&mut s, &request("locator.click", json!({"selector": save, "button": "left", "clickCount": 1})));
        assert_eq!(r["result"]["route"], "semantic", "{r}");

        bad(&call(&mut s, &request("locator.click", json!({"selector": save, "button": "back"}))));
        bad(&call(&mut s, &request("locator.click", json!({"selector": save, "clickCount": 0}))));
        bad(&call(&mut s, &request("locator.scroll", json!({"selector": save}))));
        bad(&call(&mut s, &request("locator.scroll", json!({"selector": save, "deltaX": 1000}))));
        bad(&call(&mut s, &request("locator.dragTo", json!({"selector": save}))));
    }

    #[test]
    fn press_refuses_unknown_keys_before_waiting() {
        let mut s = session();
        let press = |key: &str| request("locator.press", json!({"selector": "testid=editor", "key": key}));
        assert_eq!(call(&mut s, &press("Mod+S"))["result"]["route"], "background_input");
        for key in ["Hyper+x", "Nope", "Mod+"] {
            let r = call(&mut s, &press(key));
            assert_eq!(r["error"]["data"]["kind"], "invalid_params", "{key}: {r}");
        }
    }

    #[test]
    fn errors_carry_kind_and_candidates() {
        let mut s = session();
        let r =
            call(&mut s, r#"{"jsonrpc":"2.0","id":4,"method":"locator.click","params":{"selector":"role=button"}}"#);
        assert_eq!(r["error"]["data"]["kind"], "strict_mode_violation");
        assert_eq!(r["error"]["data"]["candidates"].as_array().unwrap().len(), 5);
        let r = call(&mut s, r#"{"jsonrpc":"2.0","id":5,"method":"nope"}"#);
        assert_eq!(r["error"]["code"], -32601);
        let r = call(&mut s, "not json");
        assert_eq!(r["error"]["code"], -32700);
    }

    #[test]
    fn windows_report_their_pid() {
        let mut s = session();
        let r = call(&mut s, r#"{"jsonrpc":"2.0","id":1,"method":"windows.list"}"#);
        assert_eq!(r["result"][0]["pid"], 101);
        let r = call(
            &mut s,
            r#"{"jsonrpc":"2.0","id":2,"method":"locator.count","params":{"selector":"role=window[pid=101] >> role=button"}}"#,
        );
        assert_eq!(r["result"], 4, "the dialog (pid 202) has the fifth button");
    }

    /// A process that stays up long enough to be closed.
    fn long_running() -> Value {
        if cfg!(windows) {
            json!({"path": "powershell", "args": ["-NoProfile", "-Command", "Start-Sleep 30"]})
        } else {
            json!({"path": "sleep", "args": ["30"]})
        }
    }

    fn request(method: &str, params: Value) -> String {
        json!({"jsonrpc": "2.0", "id": 1, "method": method, "params": params}).to_string()
    }

    #[test]
    fn launches_and_closes_an_app() {
        let mut s = session();
        let mut params = long_running();
        params["waitForWindow"] = json!(false);
        let r = call(&mut s, &request("app.launch", params));
        let pid = r["result"]["pid"].as_u64().unwrap_or_else(|| panic!("{r}"));
        assert!(r["result"].get("window").is_none());

        let r = call(&mut s, &request("app.close", json!({ "pid": pid })));
        assert!(r.get("result").is_some(), "{r}");
        let r = call(&mut s, &request("app.close", json!({ "pid": pid })));
        assert_eq!(r["error"]["data"]["kind"], "invalid_params");
    }

    #[test]
    fn launch_reports_missing_programs_and_windowless_apps() {
        let mut s = session();
        let r = call(&mut s, &request("app.launch", json!({"path": "/no/such/program"})));
        assert_eq!(r["error"]["data"]["kind"], "backend");
        assert!(r["error"]["message"].as_str().unwrap().contains("cannot launch"));

        // The mock desktop never shows a window for a real process.
        let mut params = long_running();
        params["timeoutMs"] = json!(300);
        let r = call(&mut s, &request("app.launch", params));
        assert_eq!(r["error"]["data"]["kind"], "timeout", "{r}");
    }

    #[test]
    fn screenshots_come_back_as_base64_pngs() {
        let mut s = session();
        let r = call(&mut s, &request("element.screenshot", json!({"selector": "testid=save"})));
        let shot = &r["result"];
        assert_eq!(shot["mimeType"], "image/png", "{r}");
        assert_eq!((shot["width"].as_u64(), shot["height"].as_u64()), (Some(80), Some(24)));
        assert_eq!(shot["bounds"], json!({"x": 120.0, "y": 500.0, "width": 80.0, "height": 24.0}));
        let png = base64::engine::general_purpose::STANDARD.decode(shot["data"].as_str().unwrap()).unwrap();
        assert_eq!(&png[..8], b"\x89PNG\r\n\x1a\n");

        let r = call(&mut s, &request("window.screenshot", json!({"selector": "app=101"})));
        assert_eq!(r["result"]["width"], 640, "{r}");
        let r = call(&mut s, &request("window.screenshot", json!({"selector": "testid=save"})));
        assert_eq!(r["error"]["data"]["kind"], "invalid_params");
    }

    #[test]
    fn inspect_returns_refs_and_selectors() {
        let mut s = session();
        let r = call(&mut s, r#"{"jsonrpc":"2.0","id":1,"method":"inspect","params":{"depth":1}}"#);
        assert_eq!(r["result"]["window"]["name"], "Untitled - Notepad", "{r}");
        let editor = &r["result"]["elements"][2];
        assert_eq!(editor["ref"], "s1e3");
        assert_eq!(editor["depth"], 1);
        assert_eq!(editor["selector"], r#"window="Untitled - Notepad" >> testid=editor"#);
        assert_eq!(editor["info"]["role"], "textbox");
        let r = call(&mut s, r#"{"jsonrpc":"2.0","id":2,"method":"locator.info","params":{"selector":"ref=s1e3"}}"#);
        assert_eq!(r["result"]["testId"], "editor");
        let r = call(&mut s, r#"{"jsonrpc":"2.0","id":3,"method":"inspect","params":{"ignorePids":"x"}}"#);
        assert_eq!(r["error"]["data"]["kind"], "invalid_params");
    }

    #[test]
    fn records_what_happens_between_start_and_stop() {
        let mut s = session();
        let r = call(&mut s, &request("recorder.poll", Value::Null));
        assert_eq!(r["error"]["data"]["kind"], "invalid_params");
        assert!(call(&mut s, &request("recorder.start", json!({}))).get("result").is_some());
        call(&mut s, &request("locator.click", json!({"selector": "testid=save"})));
        let r = call(&mut s, &request("recorder.poll", Value::Null));
        assert_eq!(r["result"][0]["action"], "click", "{r}");
        assert_eq!(r["result"][0]["selector"], r#"window="Untitled - Notepad" >> testid=save"#);
        call(&mut s, &request("recorder.stop", Value::Null));
        assert!(call(&mut s, &request("recorder.poll", Value::Null)).get("error").is_some());
    }

    #[test]
    fn answers_every_method_in_the_schema() {
        for method in pantomima_protocol::method_names() {
            let mut s = session();
            let r = call(&mut s, &request(method, json!({})));
            assert_ne!(r["error"]["data"]["kind"], "method_not_found", "{method} is in the schema but not dispatched");
        }
    }

    #[test]
    fn shutdown_stops_the_loop() {
        let mut s = session();
        let (_, stop) = handle_line(&mut s, r#"{"jsonrpc":"2.0","id":9,"method":"shutdown"}"#);
        assert!(stop);
    }
}
