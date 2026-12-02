//! Drives a real AppKit app (`fixtures/apps/appkit_test_app.swift`) through the Accessibility API.
//!
//! The process running the tests must be trusted for Accessibility. Run them with
//! `PANTOMIMA_MACOS_E2E=1 cargo test -p pantomima-backend-macos --test appkit -- --test-threads=1`.
//! Without `PANTOMIMA_MACOS_E2E=1` they return early, so a plain `cargo test` stays green.
#![cfg(target_os = "macos")]

use std::path::PathBuf;
use std::process::{Child, Command};
use std::sync::OnceLock;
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
    std::env::var("PANTOMIMA_MACOS_E2E").as_deref() == Ok("1")
}

/// Compile the test app once per test run, so killing it kills the app itself.
fn app_binary() -> &'static PathBuf {
    static BINARY: OnceLock<PathBuf> = OnceLock::new();
    BINARY.get_or_init(|| {
        let source = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../fixtures/apps/appkit_test_app.swift");
        let binary = PathBuf::from(env!("CARGO_TARGET_TMPDIR")).join("appkit_test_app");
        let status = Command::new("swiftc").arg("-O").arg("-o").arg(&binary).arg(&source).status().expect("run swiftc");
        assert!(status.success(), "swiftc failed to build the test app");
        binary
    })
}

/// Start the test app and a session, and wait for the app's window.
fn start() -> (App, Session) {
    let child = Command::new(app_binary()).spawn().expect("start the AppKit test app");
    let app = App { child };
    let mut session = Session::new(pantomima_backend_macos::connect().expect("connect to the Accessibility API"));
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
    assert_eq!(save.native_role.as_deref(), Some("AXButton"));
    assert!(save.bounds.is_some_and(|b| b.width > 0.0 && b.height > 0.0), "{:?}", save.bounds);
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
    // Publish becomes enabled 800 ms after launch.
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
    assert_eq!(s.count(&format!("app={pid} >> role=checkbox")).unwrap(), 1);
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
    assert_eq!(r.route, ActionRoute::BackgroundInput);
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
    // Enter fires the field's action, which the app reports in its status label.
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
    // AppKit's title bar buttons have unnamed children that come back as new,
    // distinct elements from one read to the next, so only named elements are
    // held to a unique match.
    for e in i.elements.iter().filter(|e| !e.info.name.is_empty() || e.info.test_id.is_some()) {
        assert_eq!(s.count(&e.selector).unwrap(), 1, "`{}` in\n{}", e.selector, i.text);
    }
    let save = i.elements.iter().find(|e| e.info.name == "Save").expect("a Save button");
    assert!(save.selector.starts_with(WINDOW), "{}", save.selector);
    // Which window has focus on a CI runner is up to the runner; asking must work.
    let focused = s.focused_window().unwrap();
    eprintln!("focused window: {:?}", focused.map(|_| s.inspect(&InspectOptions::default()).unwrap().window));
}

#[repr(C)]
#[derive(Clone, Copy)]
struct CGPoint {
    x: f64,
    y: f64,
}

#[link(name = "CoreGraphics", kind = "framework")]
extern "C" {
    fn CGEventCreateMouseEvent(
        source: *const std::ffi::c_void,
        kind: u32,
        at: CGPoint,
        button: u32,
    ) -> *mut std::ffi::c_void;
    fn CGEventPost(tap: u32, event: *mut std::ffi::c_void);
}

#[link(name = "CoreFoundation", kind = "framework")]
extern "C" {
    fn CFRelease(cf: *const std::ffi::c_void);
}

/// Click like a person: real (HID-level) mouse events at the element's centre.
fn mouse_click(s: &mut Session, selector: &str) {
    let b = s.info(selector, T).unwrap().bounds.expect("bounds");
    let at = CGPoint { x: b.x + b.width / 2.0, y: b.y + b.height / 2.0 };
    for kind in [1u32, 2] {
        unsafe {
            let event = CGEventCreateMouseEvent(std::ptr::null(), kind, at, 0);
            assert!(!event.is_null());
            CGEventPost(0, event);
            CFRelease(event);
        }
        std::thread::sleep(Duration::from_millis(50));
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
