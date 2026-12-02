//! Drives a real WinForms app (`fixtures/apps/winforms_test_app.ps1`) through UI Automation.
//!
//! Needs an interactive desktop session. Run with
//! `PANTOMIMA_WINDOWS_E2E=1 cargo test -p pantomima-backend-windows --test winforms -- --test-threads=1`.
//! Without `PANTOMIMA_WINDOWS_E2E=1` they return early, so a plain `cargo test` stays green.
#![cfg(target_os = "windows")]

use std::path::PathBuf;
use std::process::{Child, Command};
use std::time::{Duration, Instant};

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
    std::env::var("PANTOMIMA_WINDOWS_E2E").as_deref() == Ok("1")
}

fn start() -> (App, Session) {
    let script = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../fixtures/apps/winforms_test_app.ps1");
    let child = Command::new("powershell")
        .args(["-NoProfile", "-ExecutionPolicy", "Bypass", "-File"])
        .arg(script)
        .spawn()
        .expect("start the WinForms test app");
    let app = App { child };
    let mut session = Session::new(pantomima_backend_windows::connect().expect("connect to UI Automation"));
    session.wait_for(WINDOW, WaitState::Visible, Duration::from_secs(30)).expect("test app window appears");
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
    let save = s.info(&within("testid=save"), T).unwrap();
    assert_eq!(save.name, "Save");
    assert!(save.bounds.is_some_and(|b| b.width > 0.0 && b.height > 0.0));
}

#[test]
fn fills_clicks_and_toggles() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let r = s.act(&within("role=textbox"), &Action::Fill("hello".into()), Duration::from_secs(5)).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::Semantic, Effect::Confirmed));

    s.act(&within(r#"role=button[name="Save"]"#), &Action::Click, Duration::from_secs(5)).unwrap();
    s.wait_for(&within(r#"text="Saved: hello""#), WaitState::Visible, Duration::from_secs(5)).unwrap();

    let r = s.act(&within("role=checkbox"), &Action::Click, Duration::from_secs(5)).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
    let deadline = Instant::now() + Duration::from_secs(5);
    while s.info(&within("role=checkbox"), T).unwrap().states.checked != Some(true) {
        assert!(Instant::now() < deadline, "checkbox never became checked");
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
    s.act(&within(r#"role=button[name="Publish"]"#), &Action::Click, Duration::from_secs(10)).unwrap();
}

#[test]
fn reports_the_owning_pid() {
    if !enabled() {
        return;
    }
    let (app, mut s) = start();
    let pid = app.child.id();
    assert_eq!(s.info(WINDOW, T).unwrap().pid, Some(pid));
    assert_eq!(s.count(&format!("app={pid} >> role=checkbox")).unwrap(), 1);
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
    // Which window has focus on a CI runner is up to the runner; asking must work.
    let focused = s.focused_window().unwrap();
    eprintln!("focused window: {:?}", focused.map(|_| s.inspect(&InspectOptions::default()).unwrap().window));
}

#[test]
fn records_clicks_and_text_edits() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    s.start_recording(RecordOptions::default()).unwrap();
    s.act(&within("role=textbox"), &Action::Fill("hello".into()), T).unwrap();
    // Click like a person: real (SendInput) pointer input at the button's centre.
    let b = s.info(&within(r#"role=button[name="Save"]"#), T).unwrap().bounds.expect("bounds");
    let centre = uiautomation::types::Point::new((b.x + b.width / 2.0) as i32, (b.y + b.height / 2.0) as i32);
    uiautomation::inputs::Mouse::new().click(&centre).unwrap();

    let mut recorded = Vec::new();
    let deadline = Instant::now() + Duration::from_secs(5);
    while recorded.len() < 2 && Instant::now() < deadline {
        recorded.extend(s.recorded_actions().unwrap());
        std::thread::sleep(Duration::from_millis(100));
    }
    let summary: Vec<(RecordedKind, String, Option<String>)> =
        recorded.iter().map(|a| (a.action, a.info.name.clone(), a.value.clone())).collect();
    assert_eq!(
        summary,
        vec![
            (RecordedKind::Fill, "Text editor".into(), Some("hello".into())),
            (RecordedKind::Click, "Save".into(), None),
        ],
        "{recorded:#?}"
    );
    for a in &recorded {
        assert_eq!(s.count(&a.selector).unwrap(), 1, "{}", a.selector);
    }
    s.stop_recording();
}
