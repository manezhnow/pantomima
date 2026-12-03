//! Experiment: what one children cache request over a big Win32 list costs, per property.
//! Not part of the product; run on Windows with 7-Zip installed.
#[cfg(not(target_os = "windows"))]
fn main() {}

#[cfg(target_os = "windows")]
fn main() {
    use std::time::{Duration, Instant};
    use uiautomation::types::{ControlType, ElementMode, TreeScope, UIProperty};
    use uiautomation::variants::Variant;
    use uiautomation::UIAutomation;

    let folder = std::env::args().nth(1).unwrap_or_else(|| r"C:\Windows\System32".into());
    let child = std::process::Command::new(r"C:\Program Files\7-Zip\7zFM.exe").arg(&folder).spawn().unwrap();
    std::thread::sleep(Duration::from_secs(4));
    let a = UIAutomation::new().unwrap();
    let root = a.get_root_element().unwrap();
    let by_pid = a.create_property_condition(UIProperty::ProcessId, Variant::from(child.id() as i32), None).unwrap();
    let win = root.find_first(TreeScope::Children, &by_pid).unwrap();
    let is_list = a.create_property_condition(UIProperty::ControlType, Variant::from(ControlType::List as i32), None).unwrap();
    let list = win.find_first(TreeScope::Descendants, &is_list).unwrap();
    println!("list: {:?} framework {:?}", list.get_name(), list.get_framework_id());

    let all = [
        UIProperty::RuntimeId, UIProperty::ControlType, UIProperty::LocalizedControlType, UIProperty::Name,
        UIProperty::AutomationId, UIProperty::ProcessId, UIProperty::BoundingRectangle, UIProperty::IsOffscreen,
        UIProperty::IsEnabled, UIProperty::HasKeyboardFocus, UIProperty::IsValuePatternAvailable,
        UIProperty::ValueValue, UIProperty::ValueIsReadOnly, UIProperty::IsTogglePatternAvailable,
        UIProperty::ToggleToggleState, UIProperty::IsExpandCollapsePatternAvailable,
        UIProperty::ExpandCollapseExpandCollapseState, UIProperty::IsSelectionItemPatternAvailable,
        UIProperty::SelectionItemIsSelected, UIProperty::IsRangeValuePatternAvailable, UIProperty::RangeValueValue,
        UIProperty::NativeWindowHandle, UIProperty::FrameworkId,
    ];
    let time = |props: &[UIProperty], mode: ElementMode, filter: bool| -> (f64, usize) {
        let r = a.create_cache_request().unwrap();
        for p in props {
            r.add_property(*p).unwrap();
        }
        r.set_tree_scope(TreeScope::Children).unwrap();
        if filter {
            r.set_tree_filter(a.get_control_view_condition().unwrap()).unwrap();
        } else {
            r.set_tree_filter(a.create_true_condition().unwrap()).unwrap();
        }
        r.set_element_mode(mode).unwrap();
        let mut best = f64::MAX;
        let mut n = 0;
        for _ in 0..3 {
            let t0 = Instant::now();
            let u = list.build_updated_cache(&r).unwrap();
            n = u.get_cached_children().map(|c| c.len()).unwrap_or(0);
            best = best.min(t0.elapsed().as_secs_f64() * 1000.0);
        }
        (best, n)
    };
    let base = [UIProperty::RuntimeId, UIProperty::ControlType];
    let (b, n) = time(&base, ElementMode::Full, true);
    println!("children: {n}");
    println!("{:>9.1} ms  base (RuntimeId, ControlType)", b);
    let (t, _) = time(&all, ElementMode::Full, true);
    println!("{t:>9.1} ms  all {} properties", all.len());
    let (t, _) = time(&all, ElementMode::None, true);
    println!("{t:>9.1} ms  all, ElementMode::None");
    let (t, _) = time(&all, ElementMode::Full, false);
    println!("{t:>9.1} ms  all, raw view (no control-view filter)");
    for p in &all[2..] {
        let mut props = base.to_vec();
        props.push(*p);
        let (t, _) = time(&props, ElementMode::Full, true);
        println!("{:>9.1} ms  +{:<5.1} base + {:?}", t, t - b, p);
    }
    // One item at a time, as walking does, for a sense of per-item cost.
    let items = list.find_all(TreeScope::Children, &a.create_true_condition().unwrap()).unwrap();
    let t0 = Instant::now();
    for it in items.iter().take(200) {
        let _ = it.get_name();
    }
    println!("{:>9.3} ms  per item: one live Name read", t0.elapsed().as_secs_f64() * 1000.0 / 200.0);
    let _ = std::process::Command::new("taskkill").args(["/PID", &child.id().to_string(), "/F"]).status();
}
