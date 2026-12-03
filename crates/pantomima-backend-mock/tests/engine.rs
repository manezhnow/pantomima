//! Engine behaviour, exercised through the mock backend.

use std::time::{Duration, Instant};

use pantomima_backend_mock::MockBackend;
use pantomima_core::{
    Action, CaptureKind, InspectOptions, MouseButton, Pointer, RecordOptions, Session, SnapshotOptions, WaitState,
};
use pantomima_protocol::{ActionRoute, Effect, ErrorKind, RecordedKind};

fn session() -> Session {
    let json = include_str!("../../../fixtures/notepad.json");
    Session::new(Box::new(MockBackend::from_json(json).unwrap()))
}

const SHORT: Duration = Duration::from_millis(150);
/// How long a state read may wait for its element.
const T: Duration = Duration::from_secs(5);

#[test]
fn lists_windows() {
    let mut s = session();
    let names: Vec<String> = s.windows().unwrap().into_iter().map(|w| w.name).collect();
    assert_eq!(names, vec!["Untitled - Notepad", "Tip of the day"]);
}

#[test]
fn queries_by_role_name_text_and_testid() {
    let mut s = session();
    assert_eq!(s.count(r#"role=button[name="Save"]"#).unwrap(), 1);
    assert_eq!(s.count(r#"role=button[name~="save"]"#).unwrap(), 2);
    assert_eq!(s.count("role=button").unwrap(), 5);
    assert_eq!(s.count(r#"role=window[name~="notepad"] >> role=button"#).unwrap(), 4);
    assert_eq!(s.count("testid=editor").unwrap(), 1);
    assert_eq!(s.count(r#"text="Ready""#).unwrap(), 1);
    assert_eq!(s.info("role=menuitem >> nth=-1", T).unwrap().name, "Edit");
}

#[test]
fn click_and_fill_report_route_and_effect() {
    let mut s = session();
    let r = s.act(r#"role=button[name="Save"]"#, &Action::Click, SHORT).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::Semantic, Effect::Confirmed));
    assert_eq!(s.info("testid=status", T).unwrap().name, "Saved");

    s.act("testid=editor", &Action::Fill("hello".into()), SHORT).unwrap();
    assert_eq!(s.info("testid=editor", T).unwrap().value.as_deref(), Some("hello"));

    s.act("role=checkbox", &Action::Click, SHORT).unwrap();
    assert_eq!(s.info("role=checkbox", T).unwrap().states.checked, Some(true));
}

#[test]
fn pointer_gestures_wait_like_clicks_and_report_input() {
    let mut s = session();
    for pointer in [
        Pointer::Hover,
        Pointer::Click { button: MouseButton::Right, count: 1 },
        Pointer::Click { button: MouseButton::Left, count: 2 },
        Pointer::Scroll { dx: 0, dy: 3 },
    ] {
        // Publish becomes enabled after 300ms: gestures wait for it like clicks do.
        let r = s.act(r#"role=button[name="Publish"]"#, &Action::Pointer(pointer.clone()), Duration::from_secs(2));
        let r = r.unwrap_or_else(|e| panic!("{pointer:?}: {e:?}"));
        assert_eq!((r.route, r.effect), (ActionRoute::ForegroundInput, Effect::Unverifiable), "{pointer:?}");
    }
    let e = s.act(r#"role=button[name="Cancel"]"#, &Action::Pointer(Pointer::Hover), SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable);
}

#[test]
fn drag_needs_one_actionable_source_and_target() {
    let mut s = session();
    let r = s.drag(r#"role=button[name="Save"]"#, "testid=editor", SHORT).unwrap();
    assert_eq!(r.route, ActionRoute::ForegroundInput);
    let e = s.drag(r#"role=button[name="Save"]"#, r#"role=button[name="Cancel"]"#, SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable, "a disabled target: {e:?}");
    let e = s.drag(r#"role=button[name="Save"]"#, "role=button", SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::StrictModeViolation, "several targets: {e:?}");
    let e = s.drag("testid=nope", "testid=editor", SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::Timeout, "no source: {e:?}");
}

#[test]
fn strict_mode_fails_fast_with_candidates() {
    let mut s = session();
    let start = Instant::now();
    let e = s.act(r#"role=button[name~="save"]"#, &Action::Click, Duration::from_secs(5)).unwrap_err();
    assert!(start.elapsed() < Duration::from_secs(1));
    assert_eq!(e.kind, ErrorKind::StrictModeViolation);
    assert_eq!(e.candidates.len(), 2);
    assert!(e.hint.is_some());
}

#[test]
fn disabled_elements_time_out_as_not_actionable() {
    let mut s = session();
    let e = s.act(r#"role=button[name="Cancel"]"#, &Action::Click, SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable);
    assert!(e.message.contains("disabled"));
}

#[test]
fn actions_wait_for_elements_to_become_enabled() {
    let mut s = session();
    let r = s.act(r#"role=button[name="Publish"]"#, &Action::Click, Duration::from_secs(2));
    assert!(r.is_ok(), "{r:?}");
}

#[test]
fn wait_for_visible_and_missing_elements() {
    let mut s = session();
    s.wait_for(r#"role=dialog[name="Tip of the day"]"#, WaitState::Visible, Duration::from_secs(2)).unwrap();
    let e = s.wait_for("role=slider", WaitState::Attached, SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::Timeout);
    s.wait_for("role=slider", WaitState::Detached, SHORT).unwrap();
}

#[test]
fn snapshot_renders_visible_tree_with_refs() {
    let mut s = session();
    let snap = s.snapshot(&SnapshotOptions::default()).unwrap();
    assert_eq!(snap.snapshot_id, "s1");
    let expected = r#"- window "Untitled - Notepad" [ref=s1e1]:
  - menubar "Application" [ref=s1e2]:
    - menuitem "File" [ref=s1e3]
    - menuitem "Edit" [ref=s1e4]
  - textbox "Text editor" [ref=s1e5]
  - group "Actions" [ref=s1e6]:
    - button "Save" [ref=s1e7]
    - button "Save As" [ref=s1e8]
    - button "Cancel" [disabled] [ref=s1e9]
    - button "Publish" [disabled] [ref=s1e10]
    - checkbox "Word wrap" [ref=s1e11]
  - statusbar "Ready" [ref=s1e12]
"#;
    assert_eq!(snap.text, expected);

    s.act("ref=s1e7", &Action::Click, SHORT).unwrap();
    assert_eq!(s.info("testid=status", T).unwrap().name, "Saved");
}

#[test]
fn refs_from_older_snapshots_are_stale() {
    let mut s = session();
    s.snapshot(&SnapshotOptions::default()).unwrap();
    s.snapshot(&SnapshotOptions::default()).unwrap();
    let e = s.act("ref=s1e7", &Action::Click, SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::StaleRef);
    assert!(s.act("ref=s2e7", &Action::Click, SHORT).is_ok());
}

#[test]
fn snapshot_can_be_scoped_and_depth_limited() {
    let mut s = session();
    let snap =
        s.snapshot(&SnapshotOptions { scope: Some(r#"role=group[name="Actions"]"#.into()), depth: Some(0) }).unwrap();
    assert_eq!(snap.text, "- group \"Actions\" [ref=s1e1]\n");
}

#[test]
fn info_waits_for_a_match_unless_timeout_is_zero() {
    let mut s = session();
    let start = Instant::now();
    let e = s.info("role=slider", Duration::ZERO).unwrap_err();
    assert_eq!(e.kind, ErrorKind::Timeout);
    assert!(start.elapsed() < SHORT, "a zero timeout must not wait");

    let start = Instant::now();
    let e = s.info("role=slider", SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::Timeout);
    assert!(start.elapsed() >= SHORT, "should have retried until the timeout");
    assert!(e.message.contains("timed out after 150ms"), "{}", e.message);

    // Strict mode still fails at once, without waiting out the timeout.
    let start = Instant::now();
    let e = s.info("role=button", T).unwrap_err();
    assert_eq!(e.kind, ErrorKind::StrictModeViolation);
    assert!(start.elapsed() < Duration::from_secs(1));
}

#[test]
fn app_scopes_to_one_process() {
    let mut s = session();
    assert_eq!(s.count("app=101").unwrap(), 1);
    assert_eq!(s.count("app=101 >> role=button").unwrap(), 4);
    // The dialog is a top-level element of another process.
    assert_eq!(s.info("app=202", T).unwrap().role, pantomima_protocol::Role::Dialog);
    assert_eq!(s.count("app=202 >> role=button").unwrap(), 1);
    assert_eq!(s.count("app=999").unwrap(), 0);
    assert_eq!(s.count("role=button[pid=202]").unwrap(), 1);
}

#[test]
fn window_matches_top_level_elements_by_title() {
    let mut s = session();
    assert_eq!(s.count(r#"window="Untitled - Notepad""#).unwrap(), 1);
    assert_eq!(s.count(r#"window~="notepad" >> role=button"#).unwrap(), 4);
    // Any role: the dialog is top-level too.
    assert_eq!(s.info(r#"window~="tip""#, T).unwrap().role, pantomima_protocol::Role::Dialog);
    // Only top-level elements: "Actions" is a group inside the window.
    assert_eq!(s.count(r#"window="Actions""#).unwrap(), 0);
}

/// Width, height and RGBA pixels of a PNG.
fn decode(png_bytes: &[u8]) -> (u32, u32, Vec<u8>) {
    let mut reader = png::Decoder::new(std::io::Cursor::new(png_bytes)).read_info().unwrap();
    let mut buf = vec![0; reader.output_buffer_size().unwrap()];
    let frame = reader.next_frame(&mut buf).unwrap();
    buf.truncate(frame.buffer_size());
    (frame.width, frame.height, buf)
}

#[test]
fn screenshots_are_pngs_of_the_bounds() {
    let mut s = session();
    let shot = s.screenshot("testid=save", CaptureKind::Element, SHORT).unwrap();
    assert_eq!((shot.width, shot.height, shot.scale), (80, 24, 1.0));
    assert_eq!(shot.bounds, s.info("testid=save", T).unwrap().bounds.unwrap());
    let (w, h, pixels) = decode(&shot.png);
    assert_eq!((w, h, pixels.len()), (80, 24, 80 * 24 * 4));

    let shot = s.screenshot(r#"window="Untitled - Notepad""#, CaptureKind::Window, SHORT).unwrap();
    assert_eq!((shot.width, shot.height), (640, 480));
    assert_eq!(&shot.png[1..4], b"PNG");
}

#[test]
fn window_screenshots_need_a_top_level_element() {
    let mut s = session();
    let e = s.screenshot("testid=save", CaptureKind::Window, SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::InvalidParams);
    assert!(e.hint.unwrap().contains("window="));
}

#[test]
fn screenshots_wait_for_bounds_and_stay_strict() {
    let mut s = session();
    // The editor has no bounds in the fixture: it never becomes ready.
    let e = s.screenshot("testid=editor", CaptureKind::Element, SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable);
    assert!(e.message.contains("without bounds"), "{}", e.message);
    let e = s.screenshot("role=button", CaptureKind::Element, SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::StrictModeViolation);
    // The dialog appears after 300 ms; the screenshot waits for it.
    let shot = s.screenshot(r#"window="Tip of the day""#, CaptureKind::Window, Duration::from_secs(2)).unwrap();
    assert_eq!((shot.width, shot.height), (320, 160));
}

fn widgets() -> Session {
    let json = include_str!("../../../fixtures/widgets.json");
    Session::new(Box::new(MockBackend::from_json(json).unwrap()))
}

#[test]
fn selects_items_and_options() {
    let mut s = widgets();
    s.act(r#"role=listitem[name="Banana"]"#, &Action::Select, SHORT).unwrap();
    assert!(s.info(r#"role=listitem[name="Banana"]"#, T).unwrap().states.selected);

    s.act(r#"role=tab[name="Advanced"]"#, &Action::Select, SHORT).unwrap();
    assert!(s.info(r#"role=tab[name="Advanced"]"#, T).unwrap().states.selected);
    assert!(!s.info(r#"role=tab[name="General"]"#, T).unwrap().states.selected);

    let r = s.act("role=combobox", &Action::SelectOption("Large".into()), SHORT).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
    assert_eq!(s.info("role=combobox", T).unwrap().value.as_deref(), Some("Large"));

    let e = s.act("role=combobox", &Action::SelectOption("Huge".into()), SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable, "{e:?}");
    assert!(e.hint.as_deref().is_some_and(|h| h.contains("Medium")), "{e:?}");
}

#[test]
fn expands_collapses_and_sets_slider_values() {
    let mut s = widgets();
    s.act("role=combobox", &Action::Expand, SHORT).unwrap();
    assert_eq!(s.info("role=combobox", T).unwrap().states.expanded, Some(true));
    s.act("role=combobox", &Action::Collapse, SHORT).unwrap();
    assert_eq!(s.info("role=combobox", T).unwrap().states.expanded, Some(false));
    let e = s.act("role=slider", &Action::Expand, SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::Unsupported);

    s.act("role=slider", &Action::Fill("75".into()), SHORT).unwrap();
    assert_eq!(s.info("role=slider", T).unwrap().value.as_deref(), Some("75"));
    let e = s.act("role=slider", &Action::Fill("loud".into()), SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::Unsupported);
}

fn inspect(s: &mut Session, options: &InspectOptions) -> pantomima_protocol::Inspection {
    s.inspect(options).unwrap()
}

#[test]
fn inspect_shows_the_focused_window_with_unique_selectors() {
    let mut s = session();
    let i = inspect(&mut s, &InspectOptions::default());
    assert_eq!(i.window.as_ref().unwrap().name, "Untitled - Notepad");
    let line = |name: &str| i.text.lines().find(|l| l.contains(name)).unwrap_or_else(|| panic!("{}", i.text)).trim();
    assert_eq!(
        line("Untitled"),
        r#"- window "Untitled - Notepad" [pid=101] [ref=s1e1]  → window="Untitled - Notepad""#
    );
    assert_eq!(line("\"Save\""), r#"- button "Save" [ref=s1e7]  → testid=save"#);
    assert_eq!(line("Save As"), r#"- button "Save As" [ref=s1e8]  → role=button[name="Save As"]"#);
    assert!(!i.text.contains("Hidden helper"), "hidden elements are not shown");

    // Every suggestion finds its element and nothing else, and so does its ref.
    for e in &i.elements {
        assert_eq!(s.count(&e.selector).unwrap(), 1, "{} for {:?}", e.selector, e.info.name);
        assert_eq!(s.info(&format!("ref={}", e.reference), T).unwrap(), e.info);
    }
    let save = i.elements.iter().find(|e| e.info.name == "Save").unwrap();
    assert_eq!(save.selector, r#"window="Untitled - Notepad" >> testid=save"#);
    assert_eq!(save.depth, 2);
}

#[test]
fn inspect_falls_back_to_parents_and_nth() {
    let json = r#"{"windows": [
        {"role": "window", "name": "Twins", "pid": 7, "children": [
            {"role": "group", "name": "Left", "children": [{"role": "button", "name": "OK"}, {"role": "button"}]},
            {"role": "group", "name": "Right", "children": [{"role": "button", "name": "OK"}, {"role": "button"}]}
        ]},
        {"role": "window", "name": "Twins", "pid": 8, "focused": true, "children": [{"role": "text"}, {"role": "text"}]}
    ]}"#;
    let mut s = Session::new(Box::new(MockBackend::from_json(json).unwrap()));
    let i = inspect(&mut s, &InspectOptions::default());
    assert_eq!(i.window.as_ref().unwrap().pid, Some(8), "the window that reports focus wins");
    let selectors: Vec<&str> = i.elements.iter().map(|e| e.selector.as_str()).collect();
    assert_eq!(selectors, vec!["app=8", "app=8 >> role=text >> nth=0", "app=8 >> role=text >> nth=1"]);

    let i = inspect(&mut s, &InspectOptions { scope: Some("app=7".into()), ..Default::default() });
    let selectors: Vec<&str> = i.elements.iter().map(|e| e.selector.as_str()).collect();
    assert_eq!(
        selectors,
        vec![
            "app=7",
            r#"app=7 >> role=group[name="Left"]"#,
            r#"app=7 >> role=group[name="Left"] >> role=button[name="OK"]"#,
            r#"app=7 >> role=group[name="Left"] >> role=button >> nth=1"#,
            r#"app=7 >> role=group[name="Right"]"#,
            r#"app=7 >> role=group[name="Right"] >> role=button[name="OK"]"#,
            r#"app=7 >> role=group[name="Right"] >> role=button >> nth=1"#,
        ]
    );
    for e in &i.elements {
        assert_eq!(s.count(&e.selector).unwrap(), 1, "{}", e.selector);
    }
}

#[test]
fn inspect_skips_ignored_processes_and_limits_depth() {
    let mut s = session();
    let i = inspect(&mut s, &InspectOptions { depth: Some(1), ..Default::default() });
    assert!(i.elements.iter().all(|e| e.depth <= 1));
    assert!(i.elements.iter().any(|e| e.info.name == "Actions"));
    assert!(!i.elements.iter().any(|e| e.info.name == "Save"));

    // Focus is on pid 101 (the first visible window): ignoring it keeps the last one.
    let i = inspect(&mut s, &InspectOptions { ignore_pids: vec![101], ..Default::default() });
    assert_eq!(i.window.unwrap().pid, Some(101), "nothing else was inspected before, so it stays");
    let mut fresh = session();
    let i = inspect(&mut fresh, &InspectOptions { ignore_pids: vec![101], ..Default::default() });
    assert!(i.window.is_none() && i.elements.is_empty() && i.text.is_empty());
}

#[test]
fn records_actions_as_clicks_and_fills_with_selectors() {
    let mut s = session();
    assert_eq!(s.recorded_actions().unwrap_err().kind, ErrorKind::InvalidParams, "not recording yet");
    s.start_recording(RecordOptions::default()).unwrap();
    s.act("testid=editor", &Action::Fill("hello".into()), SHORT).unwrap();
    s.act(r#"role=checkbox[name="Word wrap"]"#, &Action::Click, SHORT).unwrap();
    s.act("testid=save", &Action::Click, SHORT).unwrap();
    let recorded = s.recorded_actions().unwrap();
    let summary: Vec<(RecordedKind, &str, Option<&str>)> =
        recorded.iter().map(|a| (a.action, a.selector.as_str(), a.value.as_deref())).collect();
    assert_eq!(
        summary,
        vec![
            (RecordedKind::Fill, r#"window="Untitled - Notepad" >> testid=editor"#, Some("hello")),
            (RecordedKind::Click, r#"window="Untitled - Notepad" >> role=checkbox[name="Word wrap"]"#, None),
            (RecordedKind::Click, r#"window="Untitled - Notepad" >> testid=save"#, None),
        ]
    );
    assert!(s.recorded_actions().unwrap().is_empty(), "each action is returned once");
    // A field reported as changed without a new value is not filled again.
    s.act("testid=editor", &Action::Fill("hello".into()), SHORT).unwrap();
    s.act("testid=editor", &Action::Fill("hello!".into()), SHORT).unwrap();
    let values: Vec<Option<String>> = s.recorded_actions().unwrap().into_iter().map(|a| a.value).collect();
    assert_eq!(values, vec![Some("hello!".to_string())]);

    // Events in ignored processes (the recorder's own terminal) are dropped.
    s.start_recording(RecordOptions { ignore_pids: vec![101] }).unwrap();
    s.act("testid=save", &Action::Click, SHORT).unwrap();
    assert!(s.recorded_actions().unwrap().is_empty());
    s.stop_recording();
    assert!(s.recorded_actions().is_err());
}

#[test]
fn scrolls_items_into_view_before_acting() {
    let json = r#"{"windows": [
        {"role": "window", "name": "Files", "children": [{"role": "list", "children": [
            {"role": "listitem", "name": "a.txt"},
            {"role": "listitem", "name": "notepad.exe", "scrolledOut": true},
            {"role": "listitem", "name": "zz.txt", "scrolledOut": true},
            {"role": "listitem", "name": "hidden.txt", "visible": false}
        ]}]}
    ]}"#;
    let mut s = Session::new(Box::new(MockBackend::from_json(json).unwrap()));
    let item = r#"role=listitem[name="notepad.exe"]"#;
    assert!(!s.info(item, T).unwrap().states.visible);
    s.act(item, &Action::Select, SHORT).unwrap();
    assert!(s.info(item, T).unwrap().states.visible, "scrolled into view");
    assert!(s.info(item, T).unwrap().states.selected);

    // A pointer gesture refused as off-screen is scrolled into view and tried again.
    let click =
        Action::Pointer(pantomima_core::Pointer::Click { button: pantomima_protocol::MouseButton::Left, count: 1 });
    s.act(r#"role=listitem[name="zz.txt"]"#, &click, SHORT).unwrap();

    // Hidden is not the same as scrolled out: scrolling does not help, and the action waits and fails.
    let e = s.act(r#"role=listitem[name="hidden.txt"]"#, &Action::Select, SHORT).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable, "{e:?}");
    assert!(e.message.contains("not visible"), "{}", e.message);
}

#[test]
fn reads_trees_with_one_subtree_read_per_root() {
    let backend = MockBackend::from_json(include_str!("../../../fixtures/notepad.json")).unwrap();
    let reads = backend.reads.clone();
    let mut s = Session::new(Box::new(backend));
    s.query("role=button").unwrap();
    s.snapshot(&SnapshotOptions::default()).unwrap();
    s.inspect(&InspectOptions::default()).unwrap();
    let (children, _, subtree) = reads.counts();
    assert_eq!(children, 0, "the engine walked the tree node by node");
    assert!(subtree > 0);
}

#[test]
fn native_subtree_reads_match_the_node_by_node_default() {
    use pantomima_core::{read_subtree, Backend};
    let mut b = MockBackend::from_json(include_str!("../../../fixtures/notepad.json")).unwrap();
    for root in b.roots().unwrap() {
        for depth in [None, Some(0), Some(1), Some(2)] {
            assert_eq!(b.subtree(&root, depth).unwrap(), read_subtree(&mut b, &root, depth).unwrap(), "{depth:?}");
        }
    }
    let gone = pantomima_core::NodeId("9999".into());
    assert_eq!(b.subtree(&gone, None), Err(pantomima_core::BackendError::Gone));
    assert_eq!(read_subtree(&mut b, &gone, None), Err(pantomima_core::BackendError::Gone));
}

/// A session whose backend counts its calls.
fn traced_session() -> (Session, pantomima_core::trace::TraceHandle) {
    let json = include_str!("../../../fixtures/notepad.json");
    let (traced, stats) = pantomima_core::trace::Traced::new(Box::new(MockBackend::from_json(json).unwrap()));
    (Session::new(Box::new(traced)), stats)
}

#[test]
fn a_chained_selector_reads_each_tree_once() {
    let (mut s, stats) = traced_session();
    let window = r#"window="Untitled - Notepad""#;
    let read = s.query(window).unwrap();
    stats.take();
    // The window's tree holds the group and its buttons: the later parts look inside it.
    let chained = format!("{window} >> role=group >> nth=0 >> role=button");
    assert_eq!(s.count(&chained).unwrap(), 4);
    let calls = stats.take();
    assert_eq!(calls["subtree"].calls, 1, "{calls:?}");
    // Every query reads afresh: nothing is kept between calls.
    assert_eq!(s.count(&chained).unwrap(), 4);
    assert_eq!(stats.take()["subtree"].calls, 1);
    // A scoped snapshot looks inside the tree its scope query read, with depths from the scope.
    let snap = s.snapshot(&SnapshotOptions { scope: Some(format!("{window} >> role=group")), depth: None }).unwrap();
    assert_eq!(stats.take()["subtree"].calls, 1);
    assert!(snap.text.starts_with("- group"), "{}", snap.text);
    assert_eq!(read.len(), 1);
}
