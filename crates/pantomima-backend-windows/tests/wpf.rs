//! Drives a real WPF app (`fixtures/apps/wpf`) through UI Automation. This is the main Windows e2e
//! suite: WPF exposes native UIA providers, as do the line-of-business apps Pantomima is built for.
//! `tests/winforms.rs` stays as the check for legacy apps that go through the MSAA proxy.
//!
//! The app is MVVM: bindings, commands, a virtualized DataGrid loaded asynchronously, a list of a few
//! thousand realized items, a modal dialog and custom controls. Build it, then run:
//! `dotnet build fixtures/apps/wpf -c Release`
//! `PANTOMIMA_WINDOWS_E2E=1 cargo test -p pantomima-backend-windows --test wpf -- --test-threads=1`.
//! Without `PANTOMIMA_WINDOWS_E2E=1` they return early, so a plain `cargo test` stays green.
//! `PANTOMIMA_WPF_APP` overrides the path of the built executable.
#![cfg(target_os = "windows")]

use std::path::PathBuf;
use std::process::{Child, Command};
use std::time::{Duration, Instant};

use pantomima_core::{Action, InspectOptions, Session, SnapshotOptions, WaitState};
use pantomima_protocol::{ActionRoute, Effect, ElementInfo, ErrorKind};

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

fn exe() -> PathBuf {
    if let Ok(p) = std::env::var("PANTOMIMA_WPF_APP") {
        return p.into();
    }
    PathBuf::from(env!("CARGO_MANIFEST_DIR"))
        .join("../../fixtures/apps/wpf/bin/Release/net10.0-windows/PantomimaWpfTestApp.exe")
}

fn start() -> (App, Session) {
    let exe = exe();
    let child = Command::new(&exe)
        .spawn()
        .unwrap_or_else(|e| panic!("start {} (dotnet build fixtures/apps/wpf -c Release): {e}", exe.display()));
    let mut app = App { child };
    let mut session = Session::new(pantomima_backend_windows::connect().expect("connect to UI Automation"));
    if let Err(e) = session.wait_for(WINDOW, WaitState::Visible, Duration::from_secs(30)) {
        // Say whether the app died, never showed a window, or showed one the selector missed.
        let exited = app.child.try_wait().ok().flatten();
        let windows: Vec<String> = session
            .windows()
            .map(|w| w.into_iter().map(|w| format!("{:?} pid {:?}", w.name, w.pid)).collect())
            .unwrap_or_default();
        panic!("test app window appears: {e:?}\napp {} exited: {exited:?}\nwindows: {windows:#?}", app.child.id());
    }
    (app, session)
}

fn within(selector: &str) -> String {
    format!("{WINDOW} >> {selector}")
}

fn dump(s: &mut Session) -> String {
    s.snapshot(&SnapshotOptions { scope: Some(WINDOW.into()), depth: None }).map(|s| s.text).unwrap_or_default()
}

/// Poll an element until `check` holds, or fail after `T` with what it last read.
fn eventually(s: &mut Session, selector: &str, what: &str, check: impl Fn(&ElementInfo) -> bool) {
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

fn status_is(s: &mut Session, text: &str) {
    eventually(s, &within("testid=status"), &format!("{text:?}"), |i| i.name == text);
}

/// Wait for `selector` to be in the tree (it may be scrolled out of view), retrying while UIA calls
/// time out because the app's UI thread is busy.
fn wait_through_busy_app(s: &mut Session, selector: &str, timeout: Duration) {
    let deadline = Instant::now() + timeout;
    loop {
        let left = deadline.saturating_duration_since(Instant::now());
        match s.wait_for(selector, WaitState::Attached, left) {
            Ok(()) => return,
            Err(e) if e.kind == ErrorKind::Backend && e.message.contains("timed out") && !left.is_zero() => {
                eprintln!("app busy: {}", e.message);
            }
            Err(e) => panic!("{selector}: {e:?}"),
        }
    }
}

/// Select a tab by clicking it (SelectionItem) and wait for its content to come into the tree.
fn open_tab(s: &mut Session, tab: &str, content: &str) {
    let r = s.act(&within(&format!(r#"role=tab[name="{tab}"]"#)), &Action::Click, T).unwrap();
    assert_eq!(r.route, ActionRoute::Semantic);
    s.wait_for(&within(content), WaitState::Visible, Duration::from_secs(15)).unwrap();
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
    let snap = dump(&mut s);
    for line in [
        r#"- window "Pantomima Test App""#,
        r#"menuitem "Edit""#,
        r#"tablist "Sections""#,
        r#"tab "General" [selected]"#,
        r#"tab "Orders""#,
        r#"textbox "Text editor""#,
        r#"button "Save""#,
        r#"button "Cancel" [disabled]"#,
        r#"checkbox "Word wrap""#,
        r#"text "Ready""#,
    ] {
        assert!(snap.contains(line), "missing `{line}` in\n{snap}");
    }
    let save = s.info(&within("testid=save"), T).unwrap();
    assert_eq!(save.name, "Save");
    assert!(save.bounds.is_some_and(|b| b.width > 0.0 && b.height > 0.0));
    // A WPF control's x:Name is its AutomationId.
    assert_eq!(s.info(&within("role=textbox"), T).unwrap().test_id.as_deref(), Some("editor"));
    // Only the selected tab's content is in the tree.
    assert_eq!(s.count(&within("testid=orders")).unwrap(), 0);
}

#[test]
fn fills_clicks_and_toggles() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let r = s.act(&within("role=textbox"), &Action::Fill("hello".into()), T).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::Semantic, Effect::Confirmed));

    // Save is bound to a command that reads the ViewModel, so this also checks the binding updated.
    s.act(&within(r#"role=button[name="Save"]"#), &Action::Click, T).unwrap();
    status_is(&mut s, "Saved: hello");

    let r = s.act(&within("role=checkbox"), &Action::Click, T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
    eventually(&mut s, &within("role=checkbox"), "checked", |i| i.states.checked == Some(true));
}

#[test]
fn waits_for_enabled_and_refuses_disabled() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let e = s.act(&within(r#"role=button[name="Cancel"]"#), &Action::Click, Duration::from_millis(300)).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable);
    // Publish's IsEnabled is bound to the ViewModel, which turns it on after 800 ms.
    s.act(&within(r#"role=button[name="Publish"]"#), &Action::Click, Duration::from_secs(10)).unwrap();
    status_is(&mut s, "Published");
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
fn opens_menus_and_clicks_items() {
    if !enabled() {
        return;
    }
    let (app, mut s) = start();
    let pid = app.child.id();
    // A menu item with a submenu has ExpandCollapse and no Invoke, so a click opens it.
    s.act(&within(r#"role=menuitem[name="Edit"]"#), &Action::Click, T).unwrap();
    // The open menu is a popup window of its own, so look for its items in the whole app.
    s.act(&format!(r#"app={pid} >> role=menuitem[name="Copy"]"#), &Action::Click, T).unwrap();
    status_is(&mut s, "Menu: Copy");
}

#[test]
fn selects_tabs_and_list_items() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    open_tab(&mut s, "Widgets", "testid=fruits");
    eventually(&mut s, &within(r#"role=tab[name="General"]"#), "deselected", |i| !i.states.selected);
    let snap = dump(&mut s);
    for line in [r#"list "Fruits""#, r#"listitem "Banana""#, r#"combobox "Size""#, r#"slider "Volume""#] {
        assert!(snap.contains(line), "missing `{line}` in\n{snap}");
    }
    assert_eq!(s.count(&within("testid=editor")).unwrap(), 0, "the General tab's content left the tree");

    // SelectionItem goes through the ListBox's own peer, so the SelectedItem binding sees it.
    let banana = within(r#"role=listitem[name="Banana"]"#);
    let r = s.act(&banana, &Action::Click, T).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::Semantic, Effect::Confirmed));
    assert!(s.info(&banana, T).unwrap().states.selected);
    status_is(&mut s, "Fruit: Banana");
}

#[test]
fn selects_options_by_name() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    open_tab(&mut s, "Widgets", "testid=fruits");
    let r = s.act(&within("testid=fruits"), &Action::SelectOption("Cherry".into()), T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed);
    status_is(&mut s, "Fruit: Cherry");
    // The tab list picks its tabs by name too.
    s.act(&within("role=tablist"), &Action::SelectOption("General".into()), T).unwrap();
    eventually(&mut s, &within(r#"role=tab[name="General"]"#), "selected", |i| i.states.selected);
    s.wait_for(&within("testid=editor"), WaitState::Visible, T).unwrap();
}

#[test]
fn selects_combobox_options_and_expands() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    open_tab(&mut s, "Widgets", "testid=size");
    let size = within("testid=size");
    // A WPF ComboBox has native ExpandCollapse and Selection patterns, unlike WinForms.
    assert_eq!(s.info(&size, T).unwrap().states.expanded, Some(false));
    let r = s.act(&size, &Action::SelectOption("Large".into()), T).unwrap();
    assert_eq!(r.effect, Effect::Confirmed, "{r:?}");
    status_is(&mut s, "Size: Large");

    let e = s.act(&size, &Action::SelectOption("Huge".into()), T).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable, "{e:?}");
    assert!(e.hint.as_deref().is_some_and(|h| h.contains("Medium")), "{e:?}");
    status_is(&mut s, "Size: Large");

    s.act(&size, &Action::Expand, T).unwrap();
    eventually(&mut s, &size, "expanded", |i| i.states.expanded == Some(true));
    s.act(&size, &Action::Collapse, T).unwrap();
    eventually(&mut s, &size, "collapsed", |i| i.states.expanded == Some(false));
}

#[test]
fn expands_menus() {
    if !enabled() {
        return;
    }
    let (app, mut s) = start();
    let pid = app.child.id();
    s.act(&within(r#"role=menuitem[name="Edit"]"#), &Action::Expand, T).unwrap();
    s.act(&format!(r#"app={pid} >> role=menuitem[name="Paste"]"#), &Action::Click, T).unwrap();
    status_is(&mut s, "Menu: Paste");
}

#[test]
fn sets_slider_values() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    open_tab(&mut s, "Widgets", "testid=volume");
    let volume = within("testid=volume");
    assert_eq!(s.info(&volume, T).unwrap().value.as_deref(), Some("20"));
    let r = s.act(&volume, &Action::Fill("75".into()), T).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::Semantic, Effect::Confirmed));
    // RangeValue goes through the Slider's own peer, so the Value binding sees it.
    status_is(&mut s, "Volume: 75");
    let e = s.act(&volume, &Action::Fill("loud".into()), T).unwrap_err();
    assert_eq!(e.kind, ErrorKind::Unsupported);
}

#[test]
fn clicks_a_custom_control_with_the_pointer() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    // A self-drawn control whose automation peer has a name and bounds but no patterns.
    let tile = within("testid=colorTile");
    let info = s.info(&tile, T).unwrap();
    assert_eq!(info.name, "Color tile");
    assert!(info.bounds.is_some_and(|b| b.width > 0.0 && b.height > 0.0), "{info:?}");
    let r = s.act(&tile, &Action::Click, T).unwrap();
    assert_eq!((r.route, r.effect), (ActionRoute::ForegroundInput, Effect::Unverifiable));
    status_is(&mut s, "Tile clicked");
}

#[test]
fn refuses_a_pointer_click_on_a_covered_control() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let e = s.act(&within("testid=hiddenTile"), &Action::Click, T).unwrap_err();
    assert_eq!(e.kind, ErrorKind::NotActionable, "{e:?}");
    assert!(e.message.contains("Cover"), "{}", e.message);
    // Give a click that slipped through time to land, then check it did not.
    std::thread::sleep(Duration::from_millis(300));
    status_is(&mut s, "Ready");
}

#[test]
fn fill_reaches_a_lost_focus_binding() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    open_tab(&mut s, "Orders", "testid=customer");
    s.wait_for(&within(r#"text="5000 orders loaded""#), WaitState::Visible, Duration::from_secs(15)).unwrap();
    // `Customer` updates its ViewModel property only when the box loses focus, the WPF default.
    // A user types, then clicks Find, which takes focus; a test has to reach the ViewModel too.
    s.act(&within("testid=customer"), &Action::Fill("Ivanov".into()), T).unwrap();
    s.act(&within("testid=find"), &Action::Click, T).unwrap();
    status_is(&mut s, "Found 625 orders for Ivanov");
}

#[test]
fn reads_a_virtualized_grid_loaded_asynchronously() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    open_tab(&mut s, "Orders", "testid=orders");
    s.wait_for(&within(r#"text="5000 orders loaded""#), WaitState::Visible, Duration::from_secs(15)).unwrap();
    let grid = s.info(&within("testid=orders"), T).unwrap();
    assert_eq!(grid.name, "Orders");
    // The first rows are realized and readable; most of the 5000 are not in the tree at all.
    s.wait_for(&within(r#"testid=orders >> text="Petrova""#), WaitState::Visible, T).unwrap();
    let rows = s.count(&within("testid=orders >> role=row")).unwrap();
    eprintln!("realized grid rows: {rows} of 5000\n{}", dump(&mut s).lines().take(40).collect::<Vec<_>>().join("\n"));
    assert!(rows > 0 && rows < 500, "{rows} rows in the tree");
    // A row scrolled out of view is found by its name, and an action on it scrolls it in.
    let far =
        r#"testid=orders >> role=row[name="Order { Id = 4000, Customer = Kowalski, Amount = 22, State = Open }"]"#;
    let started = Instant::now();
    assert_eq!(s.count(&within(far)).unwrap(), 1);
    eprintln!("found row 4000 in {} ms", started.elapsed().as_millis());
    s.act(&within(far), &Action::Select, T).unwrap();
    assert!(s.info(&within(far), T).unwrap().states.selected);
}

#[test]
fn confirms_a_modal_dialog() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    open_tab(&mut s, "Orders", "testid=deleteOrder");
    // ShowDialog blocks the click handler, not the UIA call: WPF's Invoke returns at once.
    s.act(&within("testid=deleteOrder"), &Action::Click, T).unwrap();
    // UIA puts an owned window under its owner; it is found there and as a top-level window.
    let dialog = within(r#"role=window[name="Confirm delete"]"#);
    if let Err(e) = s.wait_for(&dialog, WaitState::Visible, T) {
        panic!("no dialog: {e:?}\n{}", dump(&mut s));
    }
    let top = r#"window="Confirm delete""#;
    s.wait_for(top, WaitState::Visible, T).unwrap();
    let windows: Vec<String> = s.windows().unwrap().into_iter().map(|w| w.name).collect();
    let (d, o) =
        (windows.iter().position(|n| n == "Confirm delete"), windows.iter().position(|n| n == "Pantomima Test App"));
    assert!(d.is_some() && d < o, "the dialog comes just before its owner: {windows:?}");
    assert_eq!(s.count(&format!("{top} >> testid=keep")).unwrap(), 1);
    let pid = s.info(top, T).unwrap().pid.unwrap();
    assert_eq!(s.count(&format!("app={pid} >> testid=keep")).unwrap(), 1);
    s.act(&format!("{dialog} >> testid=confirmDelete"), &Action::Click, T).unwrap();
    s.wait_for(&dialog, WaitState::Detached, T).unwrap();
    status_is(&mut s, "Deleted order 1");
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
}

/// Benchmark budgets, all in one place so backend work (one subtree read instead of a call per
/// node) can tighten them. Generous on purpose: CI runners vary, so these catch order-of-magnitude
/// regressions and the job summary shows the trend.
mod budgets {
    use std::time::Duration;

    pub const GENERAL_SNAPSHOT: Duration = Duration::from_secs(2);
    pub const GENERAL_QUERY: Duration = Duration::from_secs(1);
    pub const GENERAL_CLICK: Duration = Duration::from_secs(1);
    pub const ORDERS_SNAPSHOT: Duration = Duration::from_secs(10);
    pub const ORDERS_QUERY: Duration = Duration::from_secs(5);
    pub const ORDERS_INFO: Duration = Duration::from_secs(5);
    pub const CATALOG_OPEN: Duration = Duration::from_secs(60);
    pub const CATALOG_SNAPSHOT: Duration = Duration::from_secs(60);
    pub const CATALOG_QUERY: Duration = Duration::from_secs(60);
    pub const CATALOG_CLICK: Duration = Duration::from_secs(60);
}

/// One timed operation, for the benchmark report.
struct Sample {
    name: &'static str,
    elements: usize,
    per_op: Duration,
    /// Fails the run when exceeded (see `budgets`).
    budget: Duration,
}

fn time<R>(runs: u32, mut f: impl FnMut() -> R) -> Duration {
    f();
    let start = Instant::now();
    for _ in 0..runs {
        f();
    }
    start.elapsed() / runs
}

/// Times snapshot, query (count), info and click on three screens: the small General tab, the
/// virtualized Orders grid, and the Catalog list of 1500 realized items. Prints a table and, on CI,
/// writes it to the job summary; fails when an operation goes over its budget.
#[test]
fn benchmark() {
    if !enabled() {
        return;
    }
    let (_app, mut s) = start();
    let options = SnapshotOptions { scope: Some(WINDOW.into()), depth: None };
    let mut samples = Vec::new();
    let elements = |s: &mut Session| s.snapshot(&options).unwrap().text.lines().count();

    let n = elements(&mut s);
    samples.push(Sample {
        name: "General: snapshot",
        elements: n,
        per_op: time(10, || s.snapshot(&options).unwrap()),
        budget: budgets::GENERAL_SNAPSHOT,
    });
    samples.push(Sample {
        name: "General: query by test id",
        elements: n,
        per_op: time(10, || s.count(&within("testid=wrap")).unwrap()),
        budget: budgets::GENERAL_QUERY,
    });
    samples.push(Sample {
        name: "General: click",
        elements: n,
        per_op: time(10, || s.act(&within("testid=save"), &Action::Click, T).unwrap()),
        budget: budgets::GENERAL_CLICK,
    });

    open_tab(&mut s, "Orders", "testid=orders");
    s.wait_for(&within(r#"text="5000 orders loaded""#), WaitState::Visible, Duration::from_secs(15)).unwrap();
    let n = elements(&mut s);
    samples.push(Sample {
        name: "Orders (virtualized 5000 rows): snapshot",
        elements: n,
        per_op: time(5, || s.snapshot(&options).unwrap()),
        budget: budgets::ORDERS_SNAPSHOT,
    });
    samples.push(Sample {
        name: "Orders: query by text",
        elements: n,
        per_op: time(5, || s.count(&within(r#"text="Kowalski""#)).unwrap()),
        budget: budgets::ORDERS_QUERY,
    });
    samples.push(Sample {
        name: "Orders: info",
        elements: n,
        per_op: time(5, || s.info(&within("testid=find"), T).unwrap()),
        budget: budgets::ORDERS_INFO,
    });

    // 1500, not more: the backend reads children one parent at a time, and WPF builds the list's
    // item peers on its UI thread to answer. With 3000 items, calls kept outlasting the 5 s UIA
    // timeout on CI for a minute, so the list could not be read until a subtree is read in one request.
    // Selecting the tab makes WPF realize 1500 list items on its UI thread, which can take longer
    // than a UIA call may wait: calls in that window time out, and the wait tries again.
    let opened = Instant::now();
    match s.act(&within(r#"role=tab[name="Catalog"]"#), &Action::Click, T) {
        Ok(_) => {}
        // Selected, but reading the result back ran into the busy UI thread.
        Err(e) if e.kind == ErrorKind::Backend && e.message.contains("timed out") => {
            eprintln!("app busy: {}", e.message)
        }
        Err(e) => panic!("open the Catalog tab: {e:?}"),
    }
    wait_through_busy_app(&mut s, &within(r#"role=listitem[name="Part 1500"]"#), Duration::from_secs(60));
    samples.push(Sample {
        name: "Catalog: open the tab (app realizes 1500 items)",
        elements: 1500,
        per_op: opened.elapsed(),
        budget: budgets::CATALOG_OPEN,
    });
    // The snapshot leaves out items scrolled out of view (it still reads each one), so count them all.
    let n = s.count(&within("role=listitem")).unwrap().max(elements(&mut s));
    samples.push(Sample {
        name: "Catalog (1500 realized items): snapshot",
        elements: n,
        per_op: time(3, || s.snapshot(&options).unwrap()),
        budget: budgets::CATALOG_SNAPSHOT,
    });
    samples.push(Sample {
        name: "Catalog: query the last item",
        elements: n,
        per_op: time(3, || s.count(&within(r#"role=listitem[name="Part 1500"]"#)).unwrap()),
        budget: budgets::CATALOG_QUERY,
    });
    samples.push(Sample {
        // An item on screen: clicking refuses one scrolled out of view. Finding it still walks
        // the whole list, since a selector must match exactly one element.
        name: "Catalog: click an item",
        elements: n,
        per_op: time(3, || {
            s.act(&within(r#"role=listitem[name="Part 0005"]"#), &Action::Click, Duration::from_secs(60)).unwrap()
        }),
        budget: budgets::CATALOG_CLICK,
    });

    let mut report = String::from("### WPF benchmark\n\n| Operation | Elements | Time per op | Per element | Budget |\n| --- | ---: | ---: | ---: | ---: |\n");
    for x in &samples {
        report += &format!(
            "| {} | {} | {:.1} ms | {:.1} µs | {} s |\n",
            x.name,
            x.elements,
            x.per_op.as_secs_f64() * 1e3,
            x.per_op.as_secs_f64() * 1e6 / x.elements.max(1) as f64,
            x.budget.as_secs()
        );
    }
    println!("{report}");
    eprintln!("{report}");
    if let Ok(path) = std::env::var("GITHUB_STEP_SUMMARY") {
        use std::io::Write;
        let _ = std::fs::OpenOptions::new().append(true).open(path).and_then(|mut f| f.write_all(report.as_bytes()));
    }
    let over: Vec<_> = samples.iter().filter(|x| x.per_op > x.budget).map(|x| x.name).collect();
    assert!(over.is_empty(), "over budget: {over:?}\n{report}");
}
