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
    std::env::var("PANTOMIMA_LINUX_E2E").as_deref() == Ok("1")
}

/// Start the test app and a session, and wait for the app's window.
fn start() -> (App, Session) {
    let script = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../fixtures/apps/gtk3_test_app.py");
    let python = std::env::var("PANTOMIMA_PYTHON").unwrap_or_else(|_| "python3".into());
    let child = Command::new(python).arg(script).spawn().expect("start the GTK test app");
    let app = App { child };
    let mut session = Session::new(pantomima_backend_linux::connect().expect("connect to AT-SPI"));
    // The first start on a fresh runner loads GTK and its typelibs from a cold disk cache and has
    // taken over 10 s; later starts take about a second.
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
    let mut b = pantomima_backend_linux::connect().unwrap();
    let roots = b.roots().unwrap();
    let window = roots
        .into_iter()
        .find(|r| b.info(r).is_ok_and(|i| i.name == "Pantomima Test App"))
        .expect("the test app's window is a root");
    for depth in [None, Some(1), Some(3)] {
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
    let r = s.act(&editor, &Action::Press(s.chord("x").unwrap()), T).unwrap();
    assert_eq!(r.route, ActionRoute::ForegroundInput);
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
    // Enter activates the entry, which the app reports in its status label.
    s.act(&editor, &Action::Press(s.chord("Enter").unwrap()), T).unwrap();
    s.wait_for(&within(r#"text="Entered: xY""#), WaitState::Visible, T).unwrap();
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

#[test]
fn reads_rich_widgets() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let snap = s.snapshot(&SnapshotOptions { scope: Some(WINDOW.into()), depth: None }).unwrap();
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
        assert!(snap.text.contains(line), "missing `{line}` in\n{}", snap.text);
    }
    let size = s.info(&within("role=combobox"), T).unwrap();
    assert_eq!(size.value.as_deref(), Some("Small"));
    assert_eq!(size.states.expanded, Some(false));
    assert_eq!(s.info(&within("role=slider"), T).unwrap().value.as_deref(), Some("20"));
}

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
    s.wait_for(&within(r#"text="Fruit: Banana""#), WaitState::Visible, T).unwrap();

    let r = s.act(&within(r#"role=list[name="Fruits"]"#), &Action::SelectOption("Cherry".into()), T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
    s.wait_for(&within(r#"text="Fruit: Cherry""#), WaitState::Visible, T).unwrap();

    let r = s.act(&within(r#"role=tab[name="Advanced"]"#), &Action::Select, T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
    s.wait_for(&within(r#"text="Tab: Advanced""#), WaitState::Visible, T).unwrap();
    assert!(!s.info(&within(r#"role=tab[name="General"]"#), T).unwrap().states.selected);
    s.act(&within("role=tablist"), &Action::SelectOption("General".into()), T).unwrap();
    s.wait_for(&within(r#"text="Tab: General""#), WaitState::Visible, T).unwrap();
}

#[test]
fn selects_combobox_options_and_expands() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let size = within("role=combobox");
    let r = s.act(&size, &Action::SelectOption("Large".into()), T).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::Semantic, Effect::Confirmed));
    assert_eq!(s.info(&size, T).unwrap().value.as_deref(), Some("Large"));
    s.wait_for(&within(r#"text="Size: Large""#), WaitState::Visible, T).unwrap();

    let e = s.act(&size, &Action::SelectOption("Huge".into()), T).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable, "{e:?}");
    assert!(e.hint.as_deref().is_some_and(|h| h.contains("Medium")), "{e:?}");

    let r = s.act(&size, &Action::Expand, T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
    eventually(&mut s, &size, "expanded", |i| i.states.expanded == Some(true));
    let r = s.act(&size, &Action::Collapse, T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
    eventually(&mut s, &size, "collapsed", |i| i.states.expanded == Some(false));
}

#[test]
fn opens_menus_and_clicks_items() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let edit = within(r#"role=menuitem[name="Edit"]"#);
    let copy = within(r#"role=menuitem[name="Copy"]"#);
    // Closed menus keep their items in the tree, hidden.
    let e = s.act(&copy, &Action::Click, Duration::from_millis(300)).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable);

    let r = s.act(&edit, &Action::Expand, T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
    s.act(&copy, &Action::Click, T).unwrap();
    s.wait_for(&within(r#"text="Menu: Copy""#), WaitState::Visible, T).unwrap();
    s.wait_for(&copy, WaitState::Hidden, T).unwrap();

    s.act(&edit, &Action::Expand, T).unwrap();
    s.wait_for(&within(r#"role=menuitem[name="Paste"]"#), WaitState::Visible, T).unwrap();
    let r = s.act(&edit, &Action::Collapse, T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
    s.wait_for(&within(r#"role=menuitem[name="Paste"]"#), WaitState::Hidden, T).unwrap();
}

#[test]
fn a_menu_item_that_opens_a_modal_dialog_does_not_hang_the_app() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    s.act(&within(r#"role=menuitem[name="File"]"#), &Action::Expand, T).unwrap();
    // GTK 3 runs a menu item's command inside DoAction; Gtk.Dialog.run() would block it, and
    // every AT-SPI call after it, until the dialog closes. A showing menu item is clicked with
    // the pointer instead.
    let reset = within(r#"role=menuitem[name="Reset..."]"#);
    s.wait_for(&reset, WaitState::Visible, T).unwrap();
    s.act(&reset, &Action::Click, T).unwrap();
    let dialog = r#"window="Confirm reset""#;
    s.wait_for(dialog, WaitState::Visible, T).unwrap();
    s.act(&format!(r#"{dialog} >> role=button[name="Reset"]"#), &Action::Click, T).unwrap();
    s.wait_for(dialog, WaitState::Detached, T).unwrap();
    s.wait_for(&within(r#"text="Reset""#), WaitState::Visible, T).unwrap();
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
    s.wait_for(&within(r#"text="Volume: 75""#), WaitState::Visible, T).unwrap();
    let e = s.act(&volume, &Action::Fill("loud".into()), T).unwrap_err();
    assert_eq!(e.kind, ErrorKind::Unsupported);
}

#[test]
fn clicks_an_element_without_actions_with_the_pointer() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let tile = within(r#"role=group[name="Color tile"]"#);
    let info = s.info(&tile, T).unwrap();
    assert!(info.bounds.is_some_and(|b| b.width > 0.0 && b.height > 0.0), "{info:?}");
    let r = s.act(&tile, &Action::Click, T).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::ForegroundInput, Effect::Unverifiable));
    s.wait_for(&within(r#"text="Tile clicked""#), WaitState::Visible, T).unwrap();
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
    let pad = within(r#"role=group[name="Pointer pad"]"#);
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
    let pad = within(r#"role=group[name="Pointer pad"]"#);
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
    let r =
        s.drag(&within(r#"role=group[name="Drag source"]"#), &within(r#"role=group[name="Drop target"]"#), T).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::ForegroundInput, Effect::Unverifiable));
    status_becomes(&mut s, "Dropped on target");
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
