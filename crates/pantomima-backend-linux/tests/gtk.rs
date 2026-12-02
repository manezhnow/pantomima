//! Drives a real GTK 3 app (`fixtures/apps/gtk3_test_app.py`) through AT-SPI.
//!
//! These tests need a desktop session with the AT-SPI bus. Run them with
//! `scripts/with-linux-desktop.sh cargo test -p pantomima-backend-linux --test gtk -- --test-threads=1`.
//! Without `PANTOMIMA_LINUX_E2E=1` they return early, so a plain `cargo test` stays green on
//! machines without a desktop.
#![cfg(target_os = "linux")]

use std::path::PathBuf;
use std::process::{Child, Command};
use std::time::Duration;

use pantomima_core::{Action, InspectOptions, RecordOptions, Session, SnapshotOptions, WaitState};
use pantomima_protocol::{ActionRoute, Effect, ErrorKind, RecordedKind};

const WINDOW: &str = r#"window="Pantomima Test App""#;
/// How long a state read may wait for its element.
const T: Duration = Duration::from_secs(5);

struct App {
    child: Child,
}

impl Drop for App {
    fn drop(&mut self) {
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}

fn enabled() -> bool {
    std::env::var("PANTOMIMA_LINUX_E2E").as_deref() == Ok("1")
}

/// Start the test app and a session, and wait for the app's window.
fn start() -> (App, Session) {
    let script = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../fixtures/apps/gtk3_test_app.py");
    let python = std::env::var("PANTOMIMA_PYTHON").unwrap_or_else(|_| "python3".into());
    let child = Command::new(python).arg(script).spawn().expect("start the GTK test app");
    let app = App { child };
    let mut session = Session::new(pantomima_backend_linux::connect().expect("connect to AT-SPI"));
    session.wait_for(WINDOW, WaitState::Visible, Duration::from_secs(10)).expect("test app window appears");
    (app, session)
}

fn within(selector: &str) -> String {
    format!("{WINDOW} >> {selector}")
}

#[test]
fn reads_the_tree() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let snap = s.snapshot(&SnapshotOptions { scope: Some(WINDOW.into()), depth: None }).unwrap();
    for line in [
        r#"- window "Pantomima Test App""#,
        r#"textbox "Text editor""#,
        r#"button "Save""#,
        r#"button "Cancel" [disabled]"#,
        r#"checkbox "Word wrap""#,
        r#"text "Ready""#,
    ] {
        assert!(snap.text.contains(line), "missing `{line}` in\n{}", snap.text);
    }
    let save = s.info(&within(r#"role=button[name="Save"]"#), T).unwrap();
    // at-spi2-core renamed "push button" to "button"; both map to Role::Button.
    assert!(matches!(save.native_role.as_deref(), Some("push button" | "button")), "{:?}", save.native_role);
    assert!(save.bounds.is_some_and(|b| b.width > 0.0 && b.height > 0.0));
}

#[test]
fn fills_and_clicks() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let r = s.act(&within("role=textbox"), &Action::Fill("hello".into()), Duration::from_secs(5)).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::Semantic, Effect::Confirmed));
    assert_eq!(s.info(&within("role=textbox"), T).unwrap().value.as_deref(), Some("hello"));

    s.act(&within(r#"role=button[name="Save"]"#), &Action::Click, Duration::from_secs(5)).unwrap();
    s.wait_for(&within(r#"text="Saved: hello""#), WaitState::Visible, Duration::from_secs(5)).unwrap();

    s.act(&within("role=checkbox"), &Action::Click, Duration::from_secs(5)).unwrap();
    let deadline = std::time::Instant::now() + Duration::from_secs(5);
    while s.info(&within("role=checkbox"), T).unwrap().states.checked != Some(true) {
        assert!(std::time::Instant::now() < deadline, "checkbox never became checked");
        std::thread::sleep(Duration::from_millis(50));
    }
}

#[test]
fn waits_for_enabled_and_refuses_disabled() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let e = s.act(&within(r#"role=button[name="Cancel"]"#), &Action::Click, Duration::from_millis(300)).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable);
    // Publish becomes sensitive 800 ms after start.
    s.act(&within(r#"role=button[name="Publish"]"#), &Action::Click, Duration::from_secs(5)).unwrap();
}

#[test]
fn reports_the_owning_pid() {
    if !enabled() {
        return;
    }
    let (app, mut s) = start();
    let pid = app.child.id();
    assert_eq!(s.info(WINDOW, T).unwrap().pid, Some(pid));
    assert_eq!(s.info(&format!("role=window[pid={pid}] >> role=checkbox"), T).unwrap().name, "Word wrap");
}

#[test]
fn presses_keys() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let editor = within("role=textbox");
    s.act(&editor, &Action::Fill(String::new()), T).unwrap();
    let r = s.act(&editor, &Action::Press("x".into()), T).unwrap();
    assert_eq!(r.route, ActionRoute::ForegroundInput);
    s.act(&editor, &Action::Press("Shift+y".into()), T).unwrap();
    let deadline = std::time::Instant::now() + T;
    while s.info(&editor, T).unwrap().value.as_deref() != Some("xY") {
        assert!(
            std::time::Instant::now() < deadline,
            "typed text never arrived: {:?}",
            s.info(&editor, T).unwrap().value
        );
        std::thread::sleep(Duration::from_millis(50));
    }
    // Enter activates the entry, which the app reports in its status label.
    s.act(&editor, &Action::Press("Enter".into()), T).unwrap();
    s.wait_for(&within(r#"text="Entered: xY""#), WaitState::Visible, T).unwrap();
}

/// Not a pass/fail check: prints how long a snapshot of the test app takes, so CI
/// logs show the cost of a tree walk on each platform.
#[test]
fn snapshot_timing() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let options = SnapshotOptions { scope: Some(WINDOW.into()), depth: None };
    let first = s.snapshot(&options).unwrap();
    let elements = first.text.lines().count();
    let runs = 20;
    let start = std::time::Instant::now();
    for _ in 0..runs {
        s.snapshot(&options).unwrap();
    }
    let per = start.elapsed() / runs;
    let per_element = per / elements as u32;
    println!("snapshot of {elements} elements: {per:?} per snapshot, {per_element:?} per element");
    eprintln!("snapshot of {elements} elements: {per:?} per snapshot, {per_element:?} per element");
}

#[test]
fn inspect_suggests_selectors_that_find_each_element() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let i = s.inspect(&InspectOptions { scope: Some(WINDOW.into()), ..Default::default() }).unwrap();
    assert_eq!(i.window.as_ref().map(|w| w.name.as_str()), Some("Pantomima Test App"));
    assert!(i.elements.len() > 5, "{}", i.text);
    for e in &i.elements {
        assert_eq!(s.count(&e.selector).unwrap(), 1, "`{}` in\n{}", e.selector, i.text);
    }
    let save = i.elements.iter().find(|e| e.info.name == "Save").expect("a Save button");
    assert!(save.selector.starts_with(WINDOW), "{}", save.selector);
    // The test app's window is the only one, so it is the focused one too.
    let focused = s.inspect(&InspectOptions::default()).unwrap();
    assert_eq!(focused.window.map(|w| w.name), Some("Pantomima Test App".into()), "{}", focused.text);
}

/// Click like a person: a real (XTest) pointer click at the element's centre.
fn mouse_click(s: &mut Session, selector: &str) {
    let b = s.info(selector, T).unwrap().bounds.expect("bounds");
    let (x, y) = ((b.x + b.width / 2.0) as i32, (b.y + b.height / 2.0) as i32);
    let session = zbus::blocking::Connection::session().unwrap();
    let address: String = session
        .call_method(Some("org.a11y.Bus"), "/org/a11y/bus", Some("org.a11y.Bus"), "GetAddress", &())
        .unwrap()
        .body()
        .deserialize()
        .unwrap();
    let a11y = zbus::blocking::connection::Builder::address(address.as_str()).unwrap().build().unwrap();
    // Press and release at once: quicker than a person, so only X RECORD sees it.
    for kind in ["b1p", "b1r"] {
        a11y.call_method(
            Some("org.a11y.atspi.Registry"),
            "/org/a11y/atspi/registry/deviceeventcontroller",
            Some("org.a11y.atspi.DeviceEventController"),
            "GenerateMouseEvent",
            &(x, y, kind),
        )
        .unwrap();
    }
}

#[test]
fn records_clicks_and_text_edits() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    s.start_recording(RecordOptions::default()).unwrap();
    s.act(&within("role=textbox"), &Action::Fill("hello".into()), T).unwrap();
    mouse_click(&mut s, &within(r#"role=button[name="Save"]"#));
    let mut recorded = Vec::new();
    let deadline = std::time::Instant::now() + Duration::from_secs(5);
    while recorded.len() < 2 && std::time::Instant::now() < deadline {
        recorded.extend(s.recorded_actions().unwrap());
        std::thread::sleep(Duration::from_millis(100));
    }
    let summary: Vec<(RecordedKind, String, Option<String>)> =
        recorded.into_iter().map(|a| (a.action, a.selector, a.value)).collect();
    assert_eq!(
        summary,
        vec![
            (RecordedKind::Fill, within(r#"role=textbox[name="Text editor"]"#), Some("hello".into())),
            (RecordedKind::Click, within(r#"role=button[name="Save"]"#), None),
        ]
    );
    s.stop_recording();
}
