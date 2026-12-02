//! Drives a real WinForms app (`fixtures/apps/winforms_test_app.ps1`) through UI Automation.
//!
//! Needs an interactive desktop session. Run with
//! `PANTOMIMA_WINDOWS_E2E=1 cargo test -p pantomima-backend-windows --test winforms -- --test-threads=1`.
//! Without `PANTOMIMA_WINDOWS_E2E=1` they return early, so a plain `cargo test` stays green.
#![cfg(target_os = "windows")]

use std::path::PathBuf;
use std::process::{Child, Command};
use std::time::{Duration, Instant};

use pantomima_core::{Action, Capture, CaptureKind, InspectOptions, Session, SnapshotOptions, WaitState};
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

/// Width, height and the number of distinct colours of a PNG.
fn decode(png_bytes: &[u8]) -> (u32, u32, usize) {
    let mut reader = png::Decoder::new(std::io::Cursor::new(png_bytes)).read_info().expect("a valid PNG");
    let mut buf = vec![0; reader.output_buffer_size().expect("a sane PNG size")];
    let frame = reader.next_frame(&mut buf).expect("PNG pixels");
    buf.truncate(frame.buffer_size());
    let step = frame.color_type.samples();
    let colours: std::collections::HashSet<&[u8]> = buf.chunks_exact(step).collect();
    (frame.width, frame.height, colours.len())
}

/// The screenshot is a PNG of the element's bounds, at the display's scale, with something drawn in it.
fn assert_matches_bounds(shot: &Capture, bounds: pantomima_protocol::Rect, what: &str) {
    let (w, h, colours) = decode(&shot.png);
    assert_eq!((w, h), (shot.width, shot.height), "{what}: PNG size and reported size differ");
    let expected = ((bounds.width * shot.scale).round(), (bounds.height * shot.scale).round());
    let close = |a: u32, b: f64| (a as f64 - b).abs() <= 1.0;
    assert!(
        close(w, expected.0) && close(h, expected.1),
        "{what}: {w}x{h} px at scale {} for bounds {bounds:?}",
        shot.scale
    );
    assert!(colours > 1, "{what}: the screenshot is a single colour");
}

#[test]
fn takes_screenshots_of_elements_and_windows() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let save = within(r#"role=button[name="Save"]"#);
    let bounds = s.info(&save, T).unwrap().bounds.expect("the Save button has bounds");
    let shot = s.screenshot(&save, CaptureKind::Element, T).unwrap();
    assert_matches_bounds(&shot, bounds, "Save button");

    let bounds = s.info(WINDOW, T).unwrap().bounds.expect("the window has bounds");
    let shot = s.screenshot(WINDOW, CaptureKind::Window, T).unwrap();
    assert_matches_bounds(&shot, bounds, "window");

    let e = s.screenshot(&save, CaptureKind::Window, T).unwrap_err();
    assert_eq!(e.kind, ErrorKind::InvalidParams);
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
