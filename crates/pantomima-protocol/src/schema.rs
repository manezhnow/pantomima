//! The protocol as one JSON Schema document (ADR 0002).
//!
//! `protocol/pantomima.schema.json` is generated from the Rust types here and committed.
//! A test fails when it is out of date; regenerate it with
//! `PANTOMIMA_UPDATE_SCHEMA=1 cargo test -p pantomima-protocol`.
//! Clients check their own protocol types against that file in their tests.

use schemars::generate::{SchemaGenerator, SchemaSettings};
use schemars::{JsonSchema, Schema};
use serde_json::{json, Map, Value};

use crate::*;

/// Where the generated schema lives, relative to the repository root.
pub const SCHEMA_PATH: &str = "protocol/pantomima.schema.json";

/// How one side of a method is described: no params at all, or a type.
type Part = Option<fn(&mut SchemaGenerator) -> Schema>;

struct Method {
    name: &'static str,
    /// `None`: the method takes no params (`null` or absent).
    params: Part,
    /// True when the params object may be left out entirely.
    params_optional: bool,
    result: fn(&mut SchemaGenerator) -> Schema,
}

fn of<T: JsonSchema>(g: &mut SchemaGenerator) -> Schema {
    g.subschema_for::<T>()
}

macro_rules! method {
    ($name:literal, none => $result:ty) => {
        Method { name: $name, params: None, params_optional: true, result: of::<$result> }
    };
    ($name:literal, optional $params:ty => $result:ty) => {
        Method { name: $name, params: Some(of::<$params>), params_optional: true, result: of::<$result> }
    };
    ($name:literal, $params:ty => $result:ty) => {
        Method { name: $name, params: Some(of::<$params>), params_optional: false, result: of::<$result> }
    };
}

/// Every method the driver answers. The driver's tests check that it dispatches each one.
fn methods() -> Vec<Method> {
    vec![
        method!("hello", none => Hello),
        method!("windows.list", none => Vec<ElementInfo>),
        method!("snapshot", optional SnapshotParams => Snapshot),
        method!("inspect", optional InspectParams => Inspection),
        method!("recorder.start", optional RecorderStartParams => ()),
        method!("recorder.poll", none => Vec<RecordedAction>),
        method!("recorder.stop", none => ()),
        method!("locator.count", LocatorParams => usize),
        method!("locator.info", LocatorParams => ElementInfo),
        method!("locator.click", ClickParams => ActionResult),
        method!("locator.fill", FillParams => ActionResult),
        method!("locator.press", PressParams => ActionResult),
        method!("locator.select", LocatorParams => ActionResult),
        method!("locator.selectOption", SelectOptionParams => ActionResult),
        method!("locator.expand", LocatorParams => ActionResult),
        method!("locator.collapse", LocatorParams => ActionResult),
        method!("locator.hover", LocatorParams => ActionResult),
        method!("locator.scroll", ScrollParams => ActionResult),
        method!("locator.dragTo", DragToParams => ActionResult),
        method!("locator.waitFor", WaitForParams => ()),
        method!("element.screenshot", LocatorParams => Screenshot),
        method!("window.screenshot", LocatorParams => Screenshot),
        method!("app.launch", LaunchParams => Launched),
        method!("app.close", PidParams => Closed),
        method!("shutdown", none => ()),
    ]
}

/// The names of every method, in the order the schema lists them.
pub fn method_names() -> Vec<&'static str> {
    methods().iter().map(|m| m.name).collect()
}

/// The whole protocol as a JSON Schema (2020-12) document.
///
/// Params are described as the driver reads them and results as it writes them, so a field
/// the driver always sends is required even where Rust would accept it missing.
pub fn schema() -> Value {
    let mut params_gen = SchemaSettings::draft2020_12().for_deserialize().into_generator();
    let mut results_gen = SchemaSettings::draft2020_12().for_serialize().into_generator();

    let mut methods_json = Map::new();
    for m in methods() {
        let mut entry = Map::new();
        if let Some(params) = m.params {
            entry.insert("params".into(), params(&mut params_gen).to_value());
        }
        entry.insert("paramsOptional".into(), json!(m.params_optional));
        entry.insert("result".into(), (m.result)(&mut results_gen).to_value());
        methods_json.insert(m.name.into(), Value::Object(entry));
    }
    // Errors travel in `error.data`, written by the driver.
    let error_data = results_gen.subschema_for::<ErrorData>().to_value();

    let mut defs = Map::new();
    for (name, def) in params_gen.take_definitions(true).into_iter().chain(results_gen.take_definitions(true)) {
        match defs.get(&name) {
            Some(existing) if existing != &def => panic!(
                "`{name}` is used in params and in results and reads differently in each; \
                 give it `skip_serializing_if` matching its `default`s so both agree"
            ),
            _ => {
                defs.insert(name, def);
            }
        }
    }

    json!({
        "$schema": "https://json-schema.org/draft/2020-12/schema",
        "$id": "https://github.com/manezhnow/pantomima/blob/main/protocol/pantomima.schema.json",
        "title": "Pantomima driver protocol",
        "description": "Generated from crates/pantomima-protocol; do not edit. \
                        Regenerate with `PANTOMIMA_UPDATE_SCHEMA=1 cargo test -p pantomima-protocol`.",
        "protocolVersion": PROTOCOL_VERSION,
        "methods": methods_json,
        "errorData": error_data,
        "$defs": defs,
    })
}

#[cfg(test)]
mod tests {
    use std::path::PathBuf;

    use super::*;

    fn committed_path() -> PathBuf {
        PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../..").join(SCHEMA_PATH)
    }

    fn render() -> String {
        serde_json::to_string_pretty(&schema()).unwrap() + "\n"
    }

    #[test]
    fn committed_schema_is_up_to_date() {
        let path = committed_path();
        let fresh = render();
        if std::env::var_os("PANTOMIMA_UPDATE_SCHEMA").is_some() {
            std::fs::create_dir_all(path.parent().unwrap()).unwrap();
            std::fs::write(&path, &fresh).unwrap();
            return;
        }
        // Ignore CRLF from a Windows checkout.
        let committed = std::fs::read_to_string(&path).unwrap_or_default().replace("\r\n", "\n");
        assert!(
            committed == fresh,
            "{SCHEMA_PATH} is out of date with the protocol types. Regenerate it with \
             `PANTOMIMA_UPDATE_SCHEMA=1 cargo test -p pantomima-protocol` and commit it, \
             together with the client mirrors (see ARCHITECTURE.md, Protocol)."
        );
    }

    #[test]
    fn every_method_is_listed_once() {
        let names = method_names();
        let mut sorted = names.clone();
        sorted.sort();
        sorted.dedup();
        assert_eq!(sorted.len(), names.len(), "a method is listed twice");
    }

    #[test]
    fn docs_list_the_same_methods() {
        let docs =
            std::fs::read_to_string(PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../docs/protocol.md")).unwrap();
        let section = docs.split("\n## Methods").nth(1).unwrap().split("\n## ").next().unwrap();
        let mut documented: Vec<&str> =
            section.lines().filter_map(|l| l.strip_prefix("| `")).filter_map(|l| l.split('`').next()).collect();
        let mut listed = method_names();
        documented.sort();
        listed.sort();
        assert_eq!(documented, listed, "the method table in docs/protocol.md and the schema disagree");
    }

    #[test]
    fn results_require_what_the_driver_always_sends() {
        let s = schema();
        let states = &s["$defs"]["States"]["required"];
        for field in ["visible", "enabled", "focused", "selected"] {
            assert!(states.as_array().unwrap().iter().any(|f| f == field), "States.{field} should be required");
        }
        let info = &s["$defs"]["ElementInfo"]["required"];
        assert!(!info.as_array().unwrap().iter().any(|f| f == "value"), "ElementInfo.value is optional");
    }
}
