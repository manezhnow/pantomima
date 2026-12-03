//! Experiment E5 (see experiments/README.md): what a long list costs through the current engine,
//! and through the UI Automation searches earlier versions used (a filter in the cache request,
//! FindFirst by name, ItemContainerPattern + Realize, ScrollItemPattern). It prints `EXP {json}`
//! lines and asserts nothing.
//! `PANTOMIMA_WINDOWS_E2E=1 cargo test -p pantomima-backend-windows --test experiments -- --nocapture --test-threads=1`
#![cfg(target_os = "windows")]

use std::process::{Child, Command};
use std::time::{Duration, Instant};

use pantomima_core::{Action, Session, WaitState};
use uiautomation::core::{UICacheRequest, UIElement};
use uiautomation::patterns::{UIItemContainerPattern, UIScrollItemPattern, UIVirtualizedItemPattern};
use uiautomation::types::{ControlType, TreeScope, UIProperty};
use uiautomation::variants::Variant;
use uiautomation::UIAutomation;

const FULL: &[UIProperty] = &[
    UIProperty::RuntimeId,
    UIProperty::ControlType,
    UIProperty::LocalizedControlType,
    UIProperty::Name,
    UIProperty::AutomationId,
    UIProperty::ProcessId,
    UIProperty::BoundingRectangle,
    UIProperty::IsOffscreen,
    UIProperty::IsEnabled,
    UIProperty::HasKeyboardFocus,
    UIProperty::IsValuePatternAvailable,
    UIProperty::ValueValue,
    UIProperty::ValueIsReadOnly,
    UIProperty::IsTogglePatternAvailable,
    UIProperty::ToggleToggleState,
    UIProperty::IsExpandCollapsePatternAvailable,
    UIProperty::ExpandCollapseExpandCollapseState,
    UIProperty::IsSelectionItemPatternAvailable,
    UIProperty::SelectionItemIsSelected,
    UIProperty::IsRangeValuePatternAvailable,
    UIProperty::RangeValueValue,
    UIProperty::NativeWindowHandle,
    UIProperty::FrameworkId,
    UIProperty::ClassName,
];
const SLIM: &[UIProperty] = &[UIProperty::RuntimeId, UIProperty::ControlType, UIProperty::Name];

struct App(Child);
impl Drop for App {
    fn drop(&mut self) {
        let _ = self.0.kill();
        let _ = self.0.wait();
    }
}

fn enabled() -> bool {
    std::env::var("PANTOMIMA_WINDOWS_E2E").as_deref() == Ok("1")
}

fn request(a: &UIAutomation, props: &[UIProperty], scope: TreeScope) -> UICacheRequest {
    let r = a.create_cache_request().unwrap();
    for p in props {
        r.add_property(*p).unwrap();
    }
    r.set_tree_scope(scope).unwrap();
    r.set_tree_filter(a.get_control_view_condition().unwrap()).unwrap();
    r
}

/// Best of three, in ms, with what the last run returned.
fn best<T>(mut f: impl FnMut() -> T) -> (u128, T) {
    let mut best = u128::MAX;
    let mut last = None;
    for _ in 0..3 {
        let t = Instant::now();
        let v = f();
        best = best.min(t.elapsed().as_millis());
        last = Some(v);
    }
    (best, last.unwrap())
}

fn esc(s: &str) -> String {
    s.replace('\\', "\\\\").replace('"', "\\\"")
}

fn line(target: &str, method: &str, ms: u128, result: &str) {
    println!(r#"EXP {{"exp":"E5","target":"{target}","method":"{method}","ms":{ms},"result":"{}"}}"#, esc(result));
}

fn top_window(a: &UIAutomation, pid: u32) -> UIElement {
    let deadline = Instant::now() + Duration::from_secs(30);
    loop {
        let root = a.get_root_element().unwrap();
        let cond = a.create_property_condition(UIProperty::ProcessId, Variant::from(pid as i32), None).unwrap();
        if let Ok(w) = root.find_first(TreeScope::Children, &cond) {
            return w;
        }
        assert!(Instant::now() < deadline, "no window for pid {pid}");
        std::thread::sleep(Duration::from_millis(200));
    }
}

fn first_of(a: &UIAutomation, under: &UIElement, ct: ControlType) -> UIElement {
    let cond = a.create_property_condition(UIProperty::ControlType, Variant::from(ct as i32), None).unwrap();
    under.find_first(TreeScope::Descendants, &cond).unwrap()
}

/// The UIA searches on one list. `name` is an item far below the first screen.
fn probe(a: &UIAutomation, target: &str, list: &UIElement, item_type: ControlType, name: &str) {
    let items = a.create_property_condition(UIProperty::ControlType, Variant::from(item_type as i32), None).unwrap();
    let full = request(a, FULL, TreeScope::Element);
    let slim = request(a, SLIM, TreeScope::Element);
    let (ms, n) = best(|| list.find_all_build_cache(TreeScope::Descendants, &items, &full).map(|v| v.len()));
    line(target, "find_all items, 24 properties", ms, &format!("{n:?}"));
    let (ms, n) = best(|| list.find_all_build_cache(TreeScope::Descendants, &items, &slim).map(|v| v.len()));
    line(target, "find_all items, 3 properties", ms, &format!("{n:?}"));
    let by_name = a
        .create_and_condition(
            items.clone(),
            a.create_property_condition(UIProperty::Name, Variant::from(name), None).unwrap(),
        )
        .unwrap();
    let (ms, found) = best(|| {
        list.find_first_build_cache(TreeScope::Descendants, &by_name, &full)
            .map(|e| e.get_cached_name().unwrap_or_default())
    });
    line(target, "find_first item by name (filter in UIA)", ms, &format!("{found:?}"));
    match list.get_pattern::<UIItemContainerPattern>() {
        Ok(p) => {
            // A null start: search from the first item. The crate wants an element, so start
            // from the list's first child; good enough for a far item.
            let first = list.find_first(TreeScope::Children, &items);
            let r = first.and_then(|f| {
                let t = Instant::now();
                let e = p.find_item_by_property(f, UIProperty::Name, Variant::from(name))?;
                let found_ms = t.elapsed().as_millis();
                let realized = e.get_pattern::<UIVirtualizedItemPattern>().and_then(|v| v.realize()).is_ok();
                Ok((found_ms, realized, t.elapsed().as_millis(), e.get_name().unwrap_or_default()))
            });
            line(
                target,
                "ItemContainer.FindItemByProperty + Realize",
                r.as_ref().map(|x| x.2).unwrap_or(0),
                &format!("{r:?}"),
            );
        }
        Err(e) => {
            line(target, "ItemContainer.FindItemByProperty + Realize", 0, &format!("no ItemContainerPattern: {e}"))
        }
    }
    if let Ok(e) = list.find_first(TreeScope::Descendants, &by_name) {
        let t = Instant::now();
        let r = e.get_pattern::<UIScrollItemPattern>().and_then(|p| p.scroll_into_view());
        let ms = t.elapsed().as_millis();
        std::thread::sleep(Duration::from_millis(300));
        line(target, "ScrollItem.ScrollIntoView", ms, &format!("{r:?}, offscreen after: {:?}", e.is_offscreen()));
    }
}

/// The same questions through the current engine.
fn engine(s: &mut Session, target: &str, scope: &str, item_role: &str, name: &str) {
    let (ms, n) = best(|| s.count(&format!("{scope} >> role={item_role}")).map_err(|e| e.message));
    line(target, "engine count items", ms, &format!("{n:?}"));
    let t = Instant::now();
    let r = s.info(&format!(r#"{scope} >> role={item_role}[name="{name}"]"#), Duration::from_secs(10));
    line(
        target,
        "engine find item by name",
        t.elapsed().as_millis(),
        &format!("{:?}", r.map(|i| (i.name, i.states.visible)).map_err(|e| e.message)),
    );
    let t = Instant::now();
    let r = s.act(&format!(r#"{scope} >> role={item_role}[name="{name}"]"#), &Action::Select, Duration::from_secs(30));
    line(
        target,
        "engine select far item",
        t.elapsed().as_millis(),
        &format!("{:?}", r.map(|r| r.effect).map_err(|e| e.message)),
    );
}

#[test]
fn e5_seven_zip_system32() {
    if !enabled() {
        return;
    }
    let exe = r"C:\Program Files\7-Zip\7zFM.exe";
    let app = App(Command::new(exe).arg(r"C:\Windows\System32").spawn().expect("7-Zip"));
    let a = UIAutomation::new().unwrap();
    let w = top_window(&a, app.0.id());
    std::thread::sleep(Duration::from_secs(2));
    let list = first_of(&a, &w, ControlType::List);
    probe(&a, "7zip-system32", &list, ControlType::ListItem, "notepad.exe");
    let mut s = Session::new(pantomima_backend_windows::connect().unwrap());
    engine(&mut s, "7zip-system32", &format!("app={}", app.0.id()), "listitem", "notepad.exe");
}

#[test]
fn e5_wpf_orders_grid() {
    if !enabled() {
        return;
    }
    let exe = std::env::var("PANTOMIMA_WPF_APP").map(std::path::PathBuf::from).unwrap_or_else(|_| {
        std::path::PathBuf::from(env!("CARGO_MANIFEST_DIR"))
            .join("../../fixtures/apps/wpf/bin/Release/net10.0-windows/PantomimaWpfTestApp.exe")
    });
    let app = App(Command::new(exe).spawn().expect("WPF test app"));
    let mut s = Session::new(pantomima_backend_windows::connect().unwrap());
    let win = r#"window="Pantomima Test App""#;
    s.wait_for(win, WaitState::Visible, Duration::from_secs(30)).unwrap();
    s.act(&format!(r#"{win} >> role=tab[name="Orders"]"#), &Action::Select, Duration::from_secs(10)).unwrap();
    s.wait_for(&format!(r#"{win} >> text="5000 orders loaded""#), WaitState::Visible, Duration::from_secs(20)).unwrap();
    // E6: before anything here realizes it, the engine finds row 4000 by name.
    let far_sel =
        r#"testid=orders >> role=row[name="Order { Id = 4000, Customer = Kowalski, Amount = 22, State = Open }"]"#;
    let t = Instant::now();
    let r = s.count(&format!("{win} >> {far_sel}")).map_err(|e| e.message);
    line("wpf-orders", "E6 engine count far row by name, cold", t.elapsed().as_millis(), &format!("{r:?}"));
    let (ms, r) = best(|| s.count(&format!("{win} >> {far_sel}")).map_err(|e| e.message));
    line("wpf-orders", "E6 engine count far row by name, warm", ms, &format!("{r:?}"));
    let t = Instant::now();
    let r = s
        .act(&format!("{win} >> {far_sel}"), &Action::Select, Duration::from_secs(10))
        .map(|r| r.effect)
        .map_err(|e| e.message);
    line("wpf-orders", "E6 engine select far row", t.elapsed().as_millis(), &format!("{r:?}"));
    let a = UIAutomation::new().unwrap();
    let w = top_window(&a, app.0.id());
    let grid = first_of(&a, &w, ControlType::DataGrid);
    // Rows are named after their item; take the name of the first row to learn the pattern.
    let rows = a
        .create_property_condition(UIProperty::ControlType, Variant::from(ControlType::DataItem as i32), None)
        .unwrap();
    let first = grid.find_first(TreeScope::Children, &rows).map(|r| r.get_name().unwrap_or_default());
    line("wpf-orders", "first row name", 0, &format!("{first:?}"));
    // The grid realizes only the rows on screen; ItemContainer can find any.
    match grid.get_pattern::<UIItemContainerPattern>() {
        Ok(p) => {
            let start = grid.find_first(TreeScope::Children, &rows).unwrap();
            let t = Instant::now();
            let mut e = start.clone();
            // Walk to the 4000th item by FindItemByProperty with no property filter is not
            // possible through this crate; count steps of "next item" instead.
            let mut steps = 0;
            while steps < 3999 {
                match p.find_item_by_property(
                    e.clone(),
                    UIProperty::ControlType,
                    Variant::from(ControlType::DataItem as i32),
                ) {
                    Ok(next) => {
                        e = next;
                        steps += 1;
                    }
                    Err(_) => break,
                }
            }
            let walked = t.elapsed().as_millis();
            let realized = e.get_pattern::<UIVirtualizedItemPattern>().and_then(|v| v.realize());
            line(
                "wpf-orders",
                "ItemContainer walk to row 4000 + Realize",
                t.elapsed().as_millis(),
                &format!("steps {steps}, walk {walked} ms, realize {realized:?}, name {:?}", e.get_name()),
            );
        }
        Err(e) => line("wpf-orders", "ItemContainer", 0, &format!("no ItemContainerPattern: {e}")),
    }
    let far = "Order { Id = 4000, Customer = Kowalski, Amount = 22, State = Open }";
    if let Ok(p) = grid.get_pattern::<UIItemContainerPattern>() {
        // Start after row 1: the crate has no way to pass a null start element.
        let start = grid.find_first(TreeScope::Children, &rows).unwrap();
        let t = Instant::now();
        let found = p.find_item_by_property(start, UIProperty::Name, Variant::from(far));
        let found_ms = t.elapsed().as_millis();
        let realized = found.as_ref().map_err(|e| e.to_string()).and_then(|e| {
            e.get_pattern::<UIVirtualizedItemPattern>().and_then(|v| v.realize()).map_err(|e| e.to_string())
        });
        line(
            "wpf-orders",
            "ItemContainer.FindItemByProperty(Name) + Realize",
            t.elapsed().as_millis(),
            &format!("find {found_ms} ms, found {:?}, realize {realized:?}", found.map(|e| e.get_name())),
        );
    }
    let (ms, n) = best(|| s.count(&format!("{win} >> testid=orders >> role=row")).map_err(|e| e.message));
    line("wpf-orders", "engine count role=row", ms, &format!("{n:?}"));
    let (ms, n) = best(|| s.count(&format!("{win} >> testid=orders >> role=listitem")).map_err(|e| e.message));
    line("wpf-orders", "engine count role=listitem (rows are DataItem)", ms, &format!("{n:?}"));
    let t = Instant::now();
    let r = s.count(&format!(r#"{win} >> testid=orders >> role=listitem[name="{far}"]"#)).map_err(|e| e.message);
    line("wpf-orders", "engine count far row by name", t.elapsed().as_millis(), &format!("{r:?}"));
}
