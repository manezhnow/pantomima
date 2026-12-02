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

use pantomima_core::{Action, InspectOptions, MouseButton, Pointer, Session, SnapshotOptions, WaitState};
use pantomima_protocol::{ActionRoute, Effect, ErrorKind};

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

#[test]
fn clicks_an_element_without_actions_with_the_pointer() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let tile = within(r#"text="Color tile""#);
    let info = s.info(&tile, T).unwrap();
    assert!(info.bounds.is_some_and(|b| b.width > 0.0 && b.height > 0.0), "{info:?}");
    let r = s.act(&tile, &Action::Click, T).unwrap();
    // Background when the app is already frontmost; foreground when it had to be raised.
    assert!(matches!(r.route, ActionRoute::BackgroundInput | ActionRoute::ForegroundInput), "{r:?}");
    assert_eq!(r.effect, Effect::Unverifiable);
    s.wait_for(&within(r#"text="Tile clicked""#), WaitState::Visible, T).unwrap();
}

#[test]
fn refuses_a_pointer_click_on_a_covered_element() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let e = s.act(&within(r#"text="Hidden tile""#), &Action::Click, T).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable, "{e:?}");
    assert!(e.message.contains("Cover"), "{}", e.message);
    // Give a click that slipped through time to land, then check it did not.
    std::thread::sleep(Duration::from_millis(300));
    assert_eq!(s.count(&within(r#"text="Hidden tile clicked""#)).unwrap(), 0);
}

fn status_becomes(s: &mut Session, text: &str) {
    s.wait_for(&within(&format!("text={text:?}")), WaitState::Visible, T)
        .unwrap_or_else(|e| panic!("status never became {text:?}: {e:?}"));
}

#[test]
fn hovers_right_clicks_and_double_clicks() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let pad = within(r#"text="Pointer pad""#);
    // Point somewhere else first: the pointer may still be over the pad from an earlier test.
    s.act(&within(r#"role=button[name="Save"]"#), &Action::Pointer(Pointer::Hover), T).unwrap();
    status_becomes(&mut s, "Not hovered");
    let r = s.act(&pad, &Action::Pointer(Pointer::Hover), T).unwrap();
    // Hover moves the real cursor.
    assert_eq!((r.route, r.effect), (ActionRoute::ForegroundInput, Effect::Unverifiable));
    status_becomes(&mut s, "Hovered");
    s.act(&pad, &Action::Pointer(Pointer::Click { button: MouseButton::Right, count: 1 }), T).unwrap();
    status_becomes(&mut s, "Right clicked");
    s.act(&pad, &Action::Pointer(Pointer::Click { button: MouseButton::Left, count: 2 }), T).unwrap();
    status_becomes(&mut s, "Double clicked");
}

#[test]
fn scrolls_the_wheel() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let pad = within(r#"text="Pointer pad""#);
    s.act(&pad, &Action::Pointer(Pointer::Scroll { dx: 0, dy: 3 }), T).unwrap();
    status_becomes(&mut s, "Scrolled 3");
    s.act(&pad, &Action::Pointer(Pointer::Scroll { dx: 0, dy: -1 }), T).unwrap();
    status_becomes(&mut s, "Scrolled 2");
}

#[test]
fn drags_onto_a_target() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let r = s.drag(&within(r#"text="Drag source""#), &within(r#"text="Drop target""#), T).unwrap();
    // Posted to the app: background, unless the app had to be raised first.
    assert!(matches!(r.route, ActionRoute::BackgroundInput | ActionRoute::ForegroundInput), "{r:?}");
    assert_eq!(r.effect, Effect::Unverifiable);
    status_becomes(&mut s, "Dropped on target");
}

#[test]
fn refuses_pointer_gestures_on_a_covered_element() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let e = s.act(&within(r#"text="Hidden tile""#), &Action::Pointer(Pointer::Hover), T).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable, "{e:?}");
    let e = s.drag(&within(r#"text="Drag source""#), &within(r#"text="Hidden tile""#), T).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable, "a covered drop target: {e:?}");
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
