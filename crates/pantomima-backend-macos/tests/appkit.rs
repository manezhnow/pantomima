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
fn subtree_reads_match_the_node_by_node_default() {
    if !enabled() {
        return;
    }
    let (_app, _s) = start();
    let mut b = pantomima_backend_macos::connect().unwrap();
    let roots = b.roots().unwrap();
    let window = roots
        .into_iter()
        .find(|r| b.info(r).is_ok_and(|i| i.name == "Pantomima Test App"))
        .expect("the test app's window is a root");
    for depth in [None, Some(1), Some(3)] {
        // The live window can change between two reads (the title bar's buttons add a group on
        // hover), so compare back-to-back reads a few times and require one match.
        let mut last = String::new();
        let matched = (0..5).any(|_| {
            let native = b.subtree(&window, depth).unwrap();
            let default = pantomima_core::read_subtree(&mut *b, &window, depth).unwrap();
            if native == default {
                return true;
            }
            last = first_difference(&native, &default);
            std::thread::sleep(Duration::from_millis(300));
            false
        });
        assert!(matched, "depth {depth:?}: {last}");
    }
    let tree = b.subtree(&window, None).unwrap();
    assert!(tree.iter().any(|t| t.info.role == pantomima_protocol::Role::Row && !t.info.name.is_empty()));
}

fn first_difference(native: &[pantomima_core::TreeNode], default: &[pantomima_core::TreeNode]) -> String {
    let at = native.iter().zip(default).position(|(n, d)| n != d).unwrap_or(native.len().min(default.len()));
    format!(
        "{} vs {} elements; first difference at {at}:\n native {:?}\ndefault {:?}",
        native.len(),
        default.len(),
        native.get(at),
        default.get(at)
    )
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

/// Poll an element until `check` holds, or fail after `T` with what it last read.
fn eventually(s: &mut Session, selector: &str, what: &str, check: impl Fn(&pantomima_protocol::ElementInfo) -> bool) {
    let deadline = std::time::Instant::now() + T;
    loop {
        let info = s.info(selector, T).unwrap();
        if check(&info) {
            return;
        }
        assert!(std::time::Instant::now() < deadline, "{selector} never became {what}: {info:?}");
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
    for line in [r#"table "Fruits""#, r#"row "Banana""#, r#"tablist "Sections""#, r#"tab "General" [selected]"#] {
        assert!(snap.contains(line), "missing `{line}` in\n{snap}");
    }
    let size = s.info(&within("testid=size"), T).unwrap();
    assert_eq!(size.role, pantomima_protocol::Role::Combobox, "{size:?}");
    assert_eq!(size.value.as_deref(), Some("Small"), "{size:?}");
    let volume = s.info(&within("testid=volume"), T).unwrap();
    assert_eq!(volume.role, pantomima_protocol::Role::Slider, "{volume:?}");
    assert_eq!(volume.value.as_deref(), Some("20"));
}

#[test]
fn selects_rows_and_tabs() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let banana = within(r#"role=row[name="Banana"]"#);
    let r = s.act(&banana, &Action::Select, T).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::Semantic, Effect::Confirmed), "{}", dump(&mut s));
    assert!(s.info(&banana, T).unwrap().states.selected);
    s.wait_for(&within(r#"text="Fruit: Banana""#), WaitState::Visible, T).unwrap();

    let r = s.act(&within("testid=fruits"), &Action::SelectOption("Cherry".into()), T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
    s.wait_for(&within(r#"text="Fruit: Cherry""#), WaitState::Visible, T).unwrap();

    let r = s.act(&within(r#"role=tab[name="Advanced"]"#), &Action::Select, T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed, "{}", dump(&mut s));
    s.wait_for(&within(r#"text="Tab: Advanced""#), WaitState::Visible, T).unwrap();
    eventually(&mut s, &within(r#"role=tab[name="General"]"#), "deselected", |i| !i.states.selected);
    s.act(&within("role=tablist"), &Action::SelectOption("General".into()), T).unwrap();
    s.wait_for(&within(r#"text="Tab: General""#), WaitState::Visible, T).unwrap();
}

#[test]
fn selects_pop_up_options() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let size = within("testid=size");
    let r = s.act(&size, &Action::SelectOption("Large".into()), T).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::Semantic, Effect::Confirmed), "{}", dump(&mut s));
    assert_eq!(s.info(&size, T).unwrap().value.as_deref(), Some("Large"));
    s.wait_for(&within(r#"text="Size: Large""#), WaitState::Visible, T).unwrap();

    let e = s.act(&size, &Action::SelectOption("Huge".into()), T).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable, "{e:?}");
    assert!(e.hint.as_deref().is_some_and(|h| h.contains("Medium")), "{e:?}");
}

#[test]
fn opens_menus_and_clicks_items() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let edit = within("testid=edit");
    let r = s.act(&edit, &Action::Expand, T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed, "{}", dump(&mut s));
    s.act(&within(r#"role=menuitem[name="Copy"]"#), &Action::Click, T).unwrap();
    s.wait_for(&within(r#"text="Menu: Copy""#), WaitState::Visible, T).unwrap();

    s.act(&edit, &Action::Expand, T).unwrap();
    let r = s.act(&edit, &Action::Collapse, T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
}

#[test]
fn clicks_items_in_the_menu_bar() {
    if !enabled() {
        return;
    }
    let (app, mut s) = start();
    let pid = app.child.id();
    // The menu bar hangs off the application, not the window; it is listed under the window.
    let format = format!(r#"app={pid} >> role=menuitem[name="Format"]"#);
    assert_eq!(s.count(&format).unwrap(), 1, "{:?}", s.windows().unwrap());
    assert!(s.windows().unwrap().iter().all(|w| w.role != pantomima_protocol::Role::Menubar));
    // `app=` still names the one window, as App.window() expects.
    assert_eq!(s.count(&format!("app={pid}")).unwrap(), 1);
    let item = format!(r#"app={pid} >> role=menuitem[name="Make Plain Text"]"#);
    s.act(&item, &Action::Click, T).unwrap();
    s.wait_for(&within(r#"text="Menu: Make Plain Text""#), WaitState::Visible, T).unwrap();
}

#[test]
fn sets_slider_values() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let volume = within("testid=volume");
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

#[test]
fn presses_keys() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let editor = within("role=textbox");
    s.act(&editor, &Action::Fill(String::new()), T).unwrap();
    let r = s.act(&editor, &Action::Press(s.chord("x").unwrap()), T).unwrap();
    assert_eq!(r.route, ActionRoute::BackgroundInput);
    s.act(&editor, &Action::Press(s.chord("Shift+y").unwrap()), T).unwrap();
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
    s.act(&editor, &Action::Press(s.chord("Enter").unwrap()), T).unwrap();
    s.wait_for(&within(r#"text="Entered: xY""#), WaitState::Visible, T).unwrap();
}

fn status_becomes(s: &mut Session, text: &str) {
    if let Err(e) = s.wait_for(&within(&format!("text={text:?}")), WaitState::Visible, T) {
        let snap = s.snapshot(&SnapshotOptions { scope: Some(WINDOW.into()), depth: None });
        let tree = snap.map(|s| s.text).unwrap_or_default();
        panic!("status never became {text:?}: {e:?}\n{tree}");
    }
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
