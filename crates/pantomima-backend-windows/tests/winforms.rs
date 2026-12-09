//! Drives a real WinForms app (`fixtures/apps/winforms_test_app.ps1`) through UI Automation.
//!
//! Needs an interactive desktop session. Run with
//! `PANTOMIMA_WINDOWS_E2E=1 cargo test -p pantomima-backend-windows --test winforms -- --test-threads=1`.
//! Without `PANTOMIMA_WINDOWS_E2E=1` they return early, so a plain `cargo test` stays green.
#![cfg(target_os = "windows")]

use std::path::PathBuf;
use std::process::{Child, Command};
use std::time::{Duration, Instant};

use pantomima_core::{
    Action, Capture, CaptureKind, InspectOptions, MouseButton, Pointer, RecordOptions, Session, SnapshotOptions,
    WaitState,
};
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
fn subtree_reads_match_the_node_by_node_default() {
    if !enabled() {
        return;
    }
    let (_app, _s) = start();
    let mut b = pantomima_backend_windows::connect().unwrap();
    let roots = b.roots().unwrap();
    let window = roots
        .into_iter()
        .find(|r| b.info(r).is_ok_and(|i| i.name == "Pantomima Test App"))
        .expect("the test app's window is a root");
    // The app enables "Publish" on a timer; wait for it so the two reads below see the same tree.
    let deadline = Instant::now() + Duration::from_secs(10);
    while !pantomima_core::read_subtree(&mut *b, &window, None)
        .unwrap()
        .iter()
        .any(|n| n.info.name == "Publish" && n.info.states.enabled)
    {
        assert!(Instant::now() < deadline, "Publish becomes enabled");
        std::thread::sleep(Duration::from_millis(50));
    }
    for depth in [None, Some(2)] {
        let native = b.subtree(&window, depth).unwrap();
        let default = pantomima_core::read_subtree(&mut *b, &window, depth).unwrap();
        assert_eq!(native.len(), default.len(), "depth {depth:?}");
        for (n, d) in native.iter().zip(&default) {
            assert_eq!(n, d, "depth {depth:?}");
        }
    }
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

/// Poll an element until `check` holds, or fail after `T` with what it last read.
fn eventually(s: &mut Session, selector: &str, what: &str, check: impl Fn(&pantomima_protocol::ElementInfo) -> bool) {
    let deadline = Instant::now() + T;
    loop {
        let info = s.info(selector, T).unwrap();
        if check(&info) {
            return;
        }
        assert!(Instant::now() < deadline, "{selector} never became {what}: {info:?}");
        std::thread::sleep(Duration::from_millis(50));
    }
}

fn dump(s: &mut Session) -> String {
    s.snapshot(&SnapshotOptions { scope: Some(WINDOW.into()), depth: None }).map(|s| s.text).unwrap_or_default()
}

#[test]
fn reads_rich_widgets() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let snap = dump(&mut s);
    for line in [
        r#"menubar"#,
        r#"menuitem "Edit""#,
        r#"list "Fruits""#,
        r#"listitem "Banana""#,
        r#"combobox "Size""#,
        r#"tablist "Sections""#,
        r#"tab "General" [selected]"#,
        r#"slider "Volume""#,
    ] {
        assert!(snap.contains(line), "missing `{line}` in\n{snap}");
    }
    let size = s.info(&within("role=combobox"), T).unwrap();
    assert_eq!(size.value.as_deref(), Some("Small"), "{size:?}");
    // A WinForms combobox has no ExpandCollapse pattern, so it reports no expanded state;
    // expand and collapse go through its drop-down button instead.
    assert_eq!(s.info(&within("role=slider"), T).unwrap().value.as_deref(), Some("20"));
}

// SelectionItem and RangeValue reach WinForms through the Win32 proxies, which set the
// native control directly: WinForms raises no change events for them, so these tests read
// the result back from the tree instead of the status label.

#[test]
fn selects_list_items_and_tabs() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let banana = within(r#"role=listitem[name="Banana"]"#);
    let r = s.act(&banana, &Action::Select, T).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::Semantic, Effect::Confirmed));
    assert!(s.info(&banana, T).unwrap().states.selected);

    // The combobox has a list of its own, so pick the list box by its AutomationId.
    let r = s.act(&within("testid=fruits"), &Action::SelectOption("Cherry".into()), T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
    assert!(s.info(&within(r#"role=listitem[name="Cherry"]"#), T).unwrap().states.selected);
    assert!(!s.info(&banana, T).unwrap().states.selected);

    let r = s.act(&within(r#"role=tab[name="Advanced"]"#), &Action::Select, T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed, "{}", dump(&mut s));
    eventually(&mut s, &within(r#"role=tab[name="General"]"#), "deselected", |i| !i.states.selected);
    s.act(&within("role=tablist"), &Action::SelectOption("General".into()), T).unwrap();
    eventually(&mut s, &within(r#"role=tab[name="General"]"#), "selected", |i| i.states.selected);
}

#[test]
fn selects_combobox_options_and_expands() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let size = within("role=combobox");
    // WinForms comboboxes have no ExpandCollapse and their open list can't be walked, so the
    // backend picks the option with the keyboard.
    let r = s.act(&size, &Action::SelectOption("Large".into()), T).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::ForegroundInput, Effect::Confirmed));
    s.wait_for(&within(r#"text="Size: Large""#), WaitState::Visible, T).unwrap();
    assert_eq!(s.info(&size, T).unwrap().value.as_deref(), Some("Large"));

    let e = s.act(&size, &Action::SelectOption("Huge".into()), T).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable, "{e:?}");
    assert!(e.hint.as_deref().is_some_and(|h| h.contains("Medium")), "{e:?}");
    assert_eq!(s.info(&size, T).unwrap().value.as_deref(), Some("Large"), "a failed choice restores the old one");

    let r = s.act(&size, &Action::Expand, T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
    let r = s.act(&size, &Action::Collapse, T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
}

#[test]
fn opens_menus_and_clicks_items() {
    if !enabled() {
        return;
    }
    let (app, mut s) = start();
    let pid = app.child.id();
    s.act(&within(r#"role=menuitem[name="Edit"]"#), &Action::Expand, T).unwrap();
    // The open menu is a popup window of its own, so look for its items in the whole app.
    s.act(&format!(r#"app={pid} >> role=menuitem[name="Copy"]"#), &Action::Click, T).unwrap();
    s.wait_for(&within(r#"text="Menu: Copy""#), WaitState::Visible, T).unwrap();
}

#[test]
fn sets_slider_values() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let volume = within("role=slider");
    let r = s.act(&volume, &Action::Fill("75".into()), T).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::Semantic, Effect::Confirmed));
    assert_eq!(s.info(&volume, T).unwrap().value.as_deref(), Some("75"));
    let e = s.act(&volume, &Action::Fill("loud".into()), T).unwrap_err();
    assert_eq!(e.kind, ErrorKind::Unsupported);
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
    assert_eq!((r.route, r.effect), (ActionRoute::ForegroundInput, Effect::Unverifiable));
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
    assert_eq!((r.route, r.effect), (ActionRoute::ForegroundInput, Effect::Unverifiable));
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
