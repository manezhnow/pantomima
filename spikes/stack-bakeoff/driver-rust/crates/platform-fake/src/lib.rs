//! An in-memory platform that behaves like the bake-off fixture (WPF/AppKit test app), so the whole
//! driver (rpc, mcp, engine) runs end to end on Linux. Not linked into Windows or macOS builds.
//!
//! Each launched "process" is one fixture: a main window with an editor, Save, a disabled Cancel,
//! Publish (enabled 800 ms after launch), a Word wrap checkbox, a status text, a pointer-only colour
//! tile, and a Catalog tab with 1500 list items (only the first 20 on screen). Time comes from the
//! Clock it is given; it never sleeps.

#![forbid(unsafe_code)]

use std::collections::HashMap;
use std::time::Duration;

use spike_model::{Bounds, Pid, Prop, Role, Route};
use spike_ports::{
    Action, AppTree, Clock, Delivered, Foreground, NodeId, NodeTable, PResult, Platform, PlatformError,
    PlatformErrorKind, Png, ProcessStats, Proof, RawNode, ReadSpec, StateKind, StateValue,
};

/// The window shows this long after the spawn.
pub const WINDOW_DELAY: Duration = Duration::from_millis(300);
/// Publish turns on this long after the spawn, as in the fixture.
pub const PUBLISH_DELAY: Duration = Duration::from_millis(800);
pub const CATALOG_COUNT: usize = 1500;
const CATALOG_ON_SCREEN: usize = 20;
/// A process the fake pretends was started outside the driver, for `app.attach`.
pub const EXTERNAL_PID: Pid = 4242;
/// A path that does not exist.
pub const MISSING_PATH: &str = "/no/such/app";

/// Elements of one fixture, by what they are.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum El {
    Window,
    Tabs,
    Tab(usize),
    Editor,
    Save,
    Cancel,
    Publish,
    Wrap,
    Tile,
    Status,
    Catalog,
    Part(usize),
}

const TABS: [&str; 2] = ["General", "Catalog"];

struct Fixture {
    started: Duration,
    text: String,
    wrap: bool,
    status: String,
    tab: usize,
}

pub struct FakePlatform {
    clock: Box<dyn Clock>,
    apps: HashMap<Pid, Fixture>,
    next_pid: Pid,
    table: NodeTable<(Pid, El)>,
}

impl FakePlatform {
    pub fn new(clock: Box<dyn Clock>) -> FakePlatform {
        let mut apps = HashMap::new();
        apps.insert(EXTERNAL_PID, Fixture::new(Duration::ZERO));
        FakePlatform { clock, apps, next_pid: 41_000, table: NodeTable::default() }
    }

    fn fixture(&mut self, pid: Pid) -> PResult<&mut Fixture> {
        self.apps
            .get_mut(&pid)
            .ok_or_else(|| PlatformError::new(PlatformErrorKind::AppGone, format!("no process {pid}")))
    }

    fn element(&self, node: NodeId) -> PResult<(Pid, El)> {
        self.table.get(node).copied().ok_or_else(|| {
            PlatformError::new(PlatformErrorKind::StaleNode, "this element handle is from a replaced read")
        })
    }
}

impl Fixture {
    fn new(started: Duration) -> Fixture {
        Fixture { started, text: String::new(), wrap: false, status: "Ready".into(), tab: 0 }
    }

    fn publish_enabled(&self, now: Duration) -> bool {
        now >= self.started + PUBLISH_DELAY
    }
}

fn bounds(i: usize) -> Bounds {
    Bounds { x: 10.0, y: 40.0 + 24.0 * i as f64, w: 200.0, h: 22.0 }
}

/// Everything an element has, before the ReadSpec picks.
struct Described {
    role: Role,
    name: String,
    test_id: Option<&'static str>,
    value: Option<String>,
    enabled: bool,
    checked: Option<bool>,
    /// Where it sits, for its bounds.
    slot: usize,
}

fn describe(el: El, f: &Fixture, now: Duration) -> Described {
    let d = |role, name: &str, test_id, slot| Described {
        role,
        name: name.to_string(),
        test_id,
        value: None,
        enabled: true,
        checked: None,
        slot,
    };
    match el {
        El::Window => d(Role::Window, "Pantomima Test App", None, 0),
        El::Tabs => d(Role::Tab, "Sections", Some("sections"), 1),
        El::Tab(i) => d(Role::Tabitem, TABS[i], None, 2),
        El::Editor => Described { value: Some(f.text.clone()), ..d(Role::Textbox, "Text editor", Some("editor"), 3) },
        El::Save => d(Role::Button, "Save", Some("save"), 4),
        El::Cancel => Described { enabled: false, ..d(Role::Button, "Cancel", Some("cancel"), 5) },
        El::Publish => Described { enabled: f.publish_enabled(now), ..d(Role::Button, "Publish", Some("publish"), 6) },
        El::Wrap => Described { checked: Some(f.wrap), ..d(Role::Checkbox, "Word wrap", Some("wrap"), 7) },
        El::Tile => d(Role::Other, "Color tile", Some("colorTile"), 8),
        El::Status => Described { value: Some(f.status.clone()), ..d(Role::Text, &f.status, Some("status"), 9) },
        El::Catalog => d(Role::List, "Catalog", Some("catalog"), 3),
        El::Part(i) => d(Role::Listitem, &format!("Part {:04}", i + 1), None, 4 + i),
    }
}

/// One element as read now, with only the asked properties.
fn raw(id: NodeId, el: El, f: &Fixture, now: Duration, spec: &ReadSpec) -> RawNode {
    let d = describe(el, f, now);
    let has = |p: Prop| spec.props.contains(p);
    let mut n = RawNode::bare(id, d.role);
    n.name = has(Prop::Name).then_some(d.name);
    n.test_id = d.test_id.filter(|_| has(Prop::TestId)).map(String::from);
    n.value = d.value.filter(|_| has(Prop::Value));
    n.enabled = has(Prop::Enabled).then_some(d.enabled);
    n.checked = d.checked.filter(|_| has(Prop::Checked));
    n.bounds = has(Prop::Bounds).then(|| bounds(d.slot));
    n.focused = has(Prop::Focused).then_some(false);
    let offscreen = matches!(el, El::Part(i) if i >= CATALOG_ON_SCREEN);
    n.offscreen = has(Prop::Offscreen).then_some(offscreen);
    n
}

/// The element tree of a fixture: which elements exist now, under which parent.
fn children(el: El, f: &Fixture) -> Vec<El> {
    match el {
        El::Window => vec![El::Tabs, El::Status],
        El::Tabs => {
            let mut v: Vec<El> = (0..TABS.len()).map(El::Tab).collect();
            // Only the selected tab's content is in the tree, as in WPF.
            if f.tab == 0 {
                v.extend([El::Editor, El::Save, El::Cancel, El::Publish, El::Wrap, El::Tile]);
            } else {
                v.push(El::Catalog);
            }
            v
        }
        El::Catalog => (0..CATALOG_COUNT).map(El::Part).collect(),
        _ => Vec::new(),
    }
}

/// One tree read in progress.
struct Walk<'a> {
    pid: Pid,
    generation: u32,
    fixture: &'a Fixture,
    table: &'a mut NodeTable<(Pid, El)>,
    spec: &'a ReadSpec,
    now: Duration,
    /// Elements the read may still return (`maxNodes`).
    left: usize,
}

impl Walk<'_> {
    fn node(&mut self, el: El, depth: u32) -> Option<RawNode> {
        if self.left == 0 {
            return None;
        }
        self.left -= 1;
        let id = self.table.push(self.generation, (self.pid, el))?;
        let mut n = raw(id, el, self.fixture, self.now, self.spec);
        if self.spec.max_depth.is_none_or(|d| depth < d) {
            n.children = children(el, self.fixture).into_iter().filter_map(|c| self.node(c, depth + 1)).collect();
        }
        Some(n)
    }
}

impl Platform for FakePlatform {
    fn name(&self) -> &'static str {
        "fake"
    }

    fn capabilities(&self) -> Vec<&'static str> {
        vec![
            "app.launch",
            "app.attach",
            "app.close",
            "snapshot",
            "locator.count",
            "locator.click",
            "locator.fill",
            "locator.expect",
            "window.screenshot",
            "system.foreground",
            "driver.stats",
        ]
    }

    fn spawn(&mut self, path: &str, _args: &[String]) -> PResult<Pid> {
        if path == MISSING_PATH {
            return Err(PlatformError::new(PlatformErrorKind::AppGone, format!("{path} does not exist")));
        }
        let pid = self.next_pid;
        self.next_pid += 1;
        let now = self.clock.now();
        self.apps.insert(pid, Fixture::new(now));
        Ok(pid)
    }

    fn is_running(&mut self, pid: Pid) -> bool {
        self.apps.contains_key(&pid)
    }

    fn has_window(&mut self, pid: Pid, _budget: Duration) -> PResult<bool> {
        let now = self.clock.now();
        let f = self.fixture(pid)?;
        Ok(now >= f.started + WINDOW_DELAY)
    }

    fn request_close(&mut self, pid: Pid) -> PResult<()> {
        // The fixture quits as soon as it is asked.
        self.fixture(pid)?;
        self.apps.remove(&pid);
        Ok(())
    }

    fn kill(&mut self, pid: Pid) -> PResult<()> {
        self.apps.remove(&pid);
        Ok(())
    }

    fn forget(&mut self, pid: Pid) {
        self.table.forget(pid);
    }

    fn read(&mut self, pid: Pid, spec: &ReadSpec, _budget: Duration) -> PResult<AppTree> {
        let now = self.clock.now();
        if !self.apps.contains_key(&pid) {
            return Err(PlatformError::new(PlatformErrorKind::AppGone, format!("no process {pid}")));
        }
        let generation = self.table.begin(pid, spec.keep);
        let mut walk = Walk {
            pid,
            generation,
            fixture: &self.apps[&pid],
            table: &mut self.table,
            spec,
            now,
            left: spec.max_nodes.unwrap_or(usize::MAX),
        };
        let window = walk.node(El::Window, 0);
        Ok(AppTree { app_name: "PantomimaFakeApp".into(), windows: window.into_iter().collect() })
    }

    fn read_state(&mut self, node: NodeId, kind: StateKind, _budget: Duration) -> PResult<StateValue> {
        let (pid, el) = self.element(node)?;
        let f = self.fixture(pid)?;
        Ok(match (el, kind) {
            (El::Wrap, StateKind::Checked) => StateValue::Bool(f.wrap),
            (El::Editor, StateKind::Value) => StateValue::Text(f.text.clone()),
            (El::Tab(i), StateKind::Selected) => StateValue::Bool(f.tab == i),
            _ => StateValue::Missing,
        })
    }

    fn act(&mut self, node: NodeId, action: &Action, _budget: Duration) -> PResult<Delivered> {
        let (pid, el) = self.element(node)?;
        let now = self.clock.now();
        let f = self.fixture(pid)?;
        let no_route = || PlatformError::new(PlatformErrorKind::NoRoute, format!("{el:?} has no semantic route"));
        match (action, el) {
            (Action::Click, El::Save) => {
                f.status = format!("Saved: {}", f.text);
                Ok(Delivered { route: Route::Invoke, proof: None })
            }
            (Action::Click, El::Publish) if f.publish_enabled(now) => {
                f.status = "Published".into();
                Ok(Delivered { route: Route::Invoke, proof: None })
            }
            (Action::Click, El::Publish | El::Cancel) => {
                Err(PlatformError::new(PlatformErrorKind::NotActionable, "the button is disabled"))
            }
            (Action::Click, El::Wrap) => {
                f.wrap = !f.wrap;
                Ok(Delivered { route: Route::Toggle, proof: Some(Proof::Checked(f.wrap)) })
            }
            (Action::Click, El::Tab(i)) => {
                f.tab = i;
                Ok(Delivered { route: Route::Select, proof: Some(Proof::Selected(true)) })
            }
            (Action::Fill(v), El::Editor) => {
                f.text = v.clone();
                Ok(Delivered { route: Route::Value, proof: Some(Proof::Value(v.clone())) })
            }
            _ => Err(no_route()),
        }
    }

    fn screenshot(&mut self, pid: Pid, _budget: Duration) -> PResult<Png> {
        self.fixture(pid)?;
        let (width, height) = (64u32, 48u32);
        let pixels: Vec<u8> = (0..width * height).flat_map(|i| [(i % 256) as u8, 0x46, 0x82, 0xff]).collect();
        let mut bytes = Vec::new();
        let mut enc = png::Encoder::new(&mut bytes, width, height);
        enc.set_color(png::ColorType::Rgba);
        enc.set_depth(png::BitDepth::Eight);
        let fail = |e: png::EncodingError| PlatformError::new(PlatformErrorKind::Failed, e.to_string());
        let mut w = enc.write_header().map_err(fail)?;
        w.write_image_data(&pixels).map_err(fail)?;
        w.finish().map_err(fail)?;
        Ok(Png { bytes, width, height })
    }

    fn foreground(&mut self) -> PResult<Foreground> {
        Ok(Foreground { pid: 1, title: "fake desktop".into(), cursor_x: 640, cursor_y: 400 })
    }

    fn stats(&mut self) -> PResult<ProcessStats> {
        Ok(ProcessStats { rss_bytes: rss_bytes(), handle_count: None })
    }
}

/// Resident set size from /proc on Linux; 0 where there is none.
fn rss_bytes() -> u64 {
    std::fs::read_to_string("/proc/self/statm")
        .ok()
        .and_then(|s| s.split_whitespace().nth(1).and_then(|p| p.parse::<u64>().ok()))
        .map_or(0, |pages| pages * 4096)
}
