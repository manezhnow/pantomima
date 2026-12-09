//! JSON-RPC 2.0 over newline-delimited JSON (SPEC section 1): one request at a time, in order.
//! Bad bytes never end the loop; only the end of input does, and then every launched app is closed.

#![forbid(unsafe_code)]

use std::io::{self, BufRead, Write};
use std::panic::{catch_unwind, AssertUnwindSafe};

use serde::de::DeserializeOwned;
use serde::Serialize;
use serde_json::{json, Map, Value};
use spike_engine::Engine;
use spike_model::{Empty, Failure};

pub const PARSE_ERROR: i64 = -32700;
pub const INVALID_REQUEST: i64 = -32600;
pub const METHOD_NOT_FOUND: i64 = -32601;
pub const INVALID_PARAMS: i64 = -32602;
pub const INTERNAL_ERROR: i64 = -32603;
pub const DOMAIN_ERROR: i64 = -32000;

/// The methods this adapter routes, in SPEC order.
pub const METHODS: [&str; 12] = [
    "hello",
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
];

#[derive(Debug, Clone, PartialEq)]
pub struct RpcError {
    pub code: i64,
    pub message: String,
    pub data: Option<Value>,
}

impl RpcError {
    fn new(code: i64, message: impl Into<String>) -> RpcError {
        RpcError { code, message: message.into(), data: None }
    }
}

/// A well-formed request. `id` is `None` for a notification (no reply).
#[derive(Debug, Clone, PartialEq)]
pub struct Request {
    pub id: Option<Value>,
    pub method: String,
    pub params: Value,
}

/// What one input line is.
#[derive(Debug, Clone, PartialEq)]
pub enum Parsed {
    /// Blank: nothing to answer.
    Blank,
    Request(Request),
    /// Answer with this error, to this id (`null` when the id could not be read).
    Reject(Value, RpcError),
}

/// Parse one line (without its `\n`). Pure: no engine, no I/O.
pub fn parse(line: &[u8]) -> Parsed {
    let line = line.strip_suffix(b"\r").unwrap_or(line);
    let Ok(text) = std::str::from_utf8(line) else {
        return Parsed::Reject(Value::Null, RpcError::new(PARSE_ERROR, "parse error: the line is not valid UTF-8"));
    };
    if text.trim().is_empty() {
        return Parsed::Blank;
    }
    let value: Value = match serde_json::from_str(text) {
        Ok(v) => v,
        Err(e) => return Parsed::Reject(Value::Null, RpcError::new(PARSE_ERROR, format!("parse error: {e}"))),
    };
    let Value::Object(mut obj) = value else {
        let what = if value.is_array() { "batch requests are not supported" } else { "a request must be an object" };
        return Parsed::Reject(Value::Null, RpcError::new(INVALID_REQUEST, what));
    };
    let id = obj.remove("id");
    let reject = |id: &Option<Value>, msg: &str| {
        Parsed::Reject(id.clone().unwrap_or(Value::Null), RpcError::new(INVALID_REQUEST, msg))
    };
    if let Some(v) = &id {
        if !(v.is_string() || v.is_number() || v.is_null()) {
            return Parsed::Reject(Value::Null, RpcError::new(INVALID_REQUEST, "id must be a string, number or null"));
        }
    }
    if obj.get("jsonrpc").and_then(Value::as_str) != Some("2.0") {
        return reject(&id, "\"jsonrpc\" must be \"2.0\"");
    }
    let Some(Value::String(method)) = obj.remove("method") else {
        return reject(&id, "\"method\" must be a string");
    };
    let params = match obj.remove("params") {
        None | Some(Value::Null) => Value::Object(Map::new()),
        Some(p @ Value::Object(_)) => p,
        Some(_) => {
            return Parsed::Reject(
                id.unwrap_or(Value::Null),
                RpcError::new(INVALID_PARAMS, "params must be an object (by-name)"),
            )
        }
    };
    Parsed::Request(Request { id, method, params })
}

fn call<P: DeserializeOwned, R: Serialize>(
    params: Value,
    f: impl FnOnce(P) -> Result<R, Failure>,
) -> Result<Value, RpcError> {
    let p: P =
        serde_json::from_value(params).map_err(|e| RpcError::new(INVALID_PARAMS, format!("invalid params: {e}")))?;
    match f(p) {
        Ok(r) => serde_json::to_value(r).map_err(|e| RpcError::new(INTERNAL_ERROR, e.to_string())),
        Err(Failure::InvalidParams(m)) => Err(RpcError::new(INVALID_PARAMS, format!("invalid params: {m}"))),
        Err(Failure::Domain(d)) => Err(RpcError {
            code: DOMAIN_ERROR,
            message: d.message.clone(),
            data: Some(serde_json::to_value(&d).unwrap_or(Value::Null)),
        }),
    }
}

/// Route one request to the engine.
pub fn dispatch(engine: &mut Engine, method: &str, params: Value) -> Result<Value, RpcError> {
    match method {
        "hello" => call(params, |_: Empty| Ok(engine.hello())),
        "app.launch" => call(params, |p| engine.launch(p)),
        "app.attach" => call(params, |p| engine.attach(p)),
        "app.close" => call(params, |p| engine.close(p)),
        "snapshot" => call(params, |p| engine.snapshot(p)),
        "locator.count" => call(params, |p| engine.count(p)),
        "locator.click" => call(params, |p| engine.click(p)),
        "locator.fill" => call(params, |p| engine.fill(p)),
        "locator.expect" => call(params, |p| engine.expect(p)),
        "window.screenshot" => call(params, |p| engine.screenshot(p)),
        "system.foreground" => call(params, |_: Empty| engine.foreground()),
        "driver.stats" => call(params, |_: Empty| engine.stats()),
        other => Err(RpcError::new(METHOD_NOT_FOUND, format!("method not found: {other}"))),
    }
}

fn reply(id: Value, result: Result<Value, RpcError>) -> Value {
    match result {
        Ok(r) => json!({ "jsonrpc": "2.0", "id": id, "result": r }),
        Err(e) => {
            let mut err = json!({ "code": e.code, "message": e.message });
            if let Some(d) = e.data {
                err["data"] = d;
            }
            json!({ "jsonrpc": "2.0", "id": id, "error": err })
        }
    }
}

/// Handle one line; `None` when nothing is to be written back.
pub fn handle(engine: &mut Engine, line: &[u8]) -> Option<Value> {
    match parse(line) {
        Parsed::Blank => None,
        Parsed::Reject(id, e) => Some(reply(id, Err(e))),
        Parsed::Request(req) => {
            // A bug in an adapter must cost one request, not the session.
            let result =
                catch_unwind(AssertUnwindSafe(|| dispatch(engine, &req.method, req.params))).unwrap_or_else(|panic| {
                    let what = panic
                        .downcast_ref::<&str>()
                        .map(|s| s.to_string())
                        .or_else(|| panic.downcast_ref::<String>().cloned())
                        .unwrap_or_default();
                    Err(RpcError::new(INTERNAL_ERROR, format!("internal error: {what}")))
                });
            req.id.map(|id| reply(id, result))
        }
    }
}

/// Serve until the input ends (or the client goes away), then close every launched app.
pub fn serve(engine: &mut Engine, input: impl BufRead, output: impl Write) -> io::Result<()> {
    let result = serve_lines(engine, input, output);
    engine.shutdown();
    result
}

fn serve_lines(engine: &mut Engine, mut input: impl BufRead, mut output: impl Write) -> io::Result<()> {
    let mut line = Vec::new();
    loop {
        line.clear();
        if input.read_until(b'\n', &mut line)? == 0 {
            return Ok(());
        }
        let bytes = line.strip_suffix(b"\n").unwrap_or(&line);
        if let Some(out) = handle(engine, bytes) {
            serde_json::to_writer(&mut output, &out)?;
            output.write_all(b"\n")?;
            output.flush()?;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn rejected(line: &[u8]) -> (Value, i64) {
        match parse(line) {
            Parsed::Reject(id, e) => (id, e.code),
            other => panic!("expected a rejection, got {other:?}"),
        }
    }

    #[test]
    fn bad_json_and_bad_utf8_are_parse_errors() {
        assert_eq!(rejected(b"{not json"), (Value::Null, PARSE_ERROR));
        assert_eq!(rejected(&[0x7B, 0xFF, 0xFE, 0x7D]), (Value::Null, PARSE_ERROR));
        assert_eq!(rejected(b"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"hello\""), (Value::Null, PARSE_ERROR));
    }

    #[test]
    fn blank_lines_are_ignored() {
        assert_eq!(parse(b""), Parsed::Blank);
        assert_eq!(parse(b"  \r"), Parsed::Blank);
    }

    #[test]
    fn invalid_requests() {
        assert_eq!(rejected(b"[1,2]").1, INVALID_REQUEST);
        assert_eq!(rejected(b"42").1, INVALID_REQUEST);
        assert_eq!(rejected(br#"{"id":3,"method":"hello"}"#), (json!(3), INVALID_REQUEST));
        assert_eq!(rejected(br#"{"jsonrpc":"2.0","id":"a","method":7}"#), (json!("a"), INVALID_REQUEST));
        assert_eq!(rejected(br#"{"jsonrpc":"2.0","id":{},"method":"hello"}"#), (Value::Null, INVALID_REQUEST));
        assert_eq!(rejected(br#"{"jsonrpc":"2.0","id":4,"method":"hello","params":[1]}"#), (json!(4), INVALID_PARAMS));
    }

    #[test]
    fn requests_and_notifications() {
        let Parsed::Request(r) = parse(b"{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"hello\"}\r") else { panic!() };
        assert_eq!((r.id, r.method.as_str(), r.params), (Some(json!(7)), "hello", json!({})));
        let Parsed::Request(r) = parse(br#"{"jsonrpc":"2.0","method":"hello","params":{}}"#) else { panic!() };
        assert_eq!(r.id, None);
    }

    #[test]
    fn domain_errors_carry_data() {
        let r: Result<Value, RpcError> = call(json!({}), |_: Empty| -> Result<Empty, Failure> {
            Err(spike_model::DomainError::new(spike_model::ErrorKind::NotOwned, "nope").into())
        });
        let e = r.unwrap_err();
        assert_eq!(e.code, DOMAIN_ERROR);
        assert_eq!(e.data.unwrap()["kind"], json!("not_owned"));
        let r = call(json!({"x": 1}), |_: Empty| Ok(Empty {}));
        assert_eq!(r.unwrap_err().code, INVALID_PARAMS);
    }
}
