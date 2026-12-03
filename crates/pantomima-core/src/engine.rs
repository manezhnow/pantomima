use std::collections::HashMap;
use std::time::{Duration, Instant};

use pantomima_protocol::{ActionResult, Effect, ElementInfo, ErrorData, ErrorKind, Rect, Role, Snapshot};

use crate::backend::{Action, Backend, BackendError, CaptureKind, Image, NodeId, Pointer, TreeNode};
use crate::selector::{Part, Selector, SelectorError};

pub const DEFAULT_TIMEOUT: Duration = Duration::from_millis(5000);
const POLL_INTERVAL: Duration = Duration::from_millis(50);
/// How long the engine re-reads an element whose backend saw no change after an action.
const SETTLE_LIMIT: Duration = Duration::from_millis(1500);
const SETTLE_POLL: Duration = Duration::from_millis(25);

/// An engine error with the data clients and agents need to recover.
#[derive(Debug, Clone, PartialEq)]
pub struct EngineError {
    pub kind: ErrorKind,
    pub message: String,
    pub candidates: Vec<ElementInfo>,
    pub hint: Option<String>,
}

impl EngineError {
    pub fn new(kind: ErrorKind, message: impl Into<String>) -> Self {
        EngineError { kind, message: message.into(), candidates: Vec::new(), hint: None }
    }

    pub fn hint(mut self, hint: impl Into<String>) -> Self {
        self.hint = Some(hint.into());
        self
    }

    pub fn data(&self) -> ErrorData {
        ErrorData { kind: self.kind, candidates: self.candidates.clone(), hint: self.hint.clone() }
    }
}

impl std::fmt::Display for EngineError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(&self.message)
    }
}

impl From<BackendError> for EngineError {
    fn from(e: BackendError) -> Self {
        match e {
            BackendError::Unsupported(m) => EngineError::new(ErrorKind::Unsupported, m),
            BackendError::NoSuchOption { option, options } => {
                EngineError::new(ErrorKind::NotActionable, format!("no option named `{option}`"))
                    .hint(format!("the options are: {}", options.join(", ")))
            }
            BackendError::NotActionable(m) | BackendError::OffScreen(m) => {
                EngineError::new(ErrorKind::NotActionable, m)
            }
            other => EngineError::new(ErrorKind::Backend, other.to_string()),
        }
    }
}

impl From<SelectorError> for EngineError {
    fn from(e: SelectorError) -> Self {
        EngineError::new(ErrorKind::InvalidSelector, e.0)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum WaitState {
    Attached,
    Detached,
    Visible,
    Hidden,
}

#[derive(Debug, Clone, Default)]
pub struct SnapshotOptions {
    /// Limit the snapshot to the subtree of the element this selector matches.
    pub scope: Option<String>,
    /// Levels below the scope (or the windows) to include. `None` = all.
    pub depth: Option<usize>,
}

/// A screenshot, encoded as PNG.
#[derive(Debug, Clone, PartialEq)]
pub struct Capture {
    pub png: Vec<u8>,
    pub width: u32,
    pub height: u32,
    /// Image pixels per unit of `bounds` (2 on a Retina display).
    pub scale: f64,
    /// The area captured, in the coordinates of `ElementInfo.bounds`.
    pub bounds: Rect,
}

/// One driver session: a backend plus the state that lives between calls
/// (the latest snapshot's refs).
pub struct Session {
    pub(crate) backend: Box<dyn Backend>,
    snapshot_seq: u64,
    latest_snapshot: Option<String>,
    refs: HashMap<String, NodeId>,
    /// The window the last `inspect` showed, for when focus moves to an ignored one.
    pub(crate) last_inspected: Option<NodeId>,
    /// Set while recording user actions.
    pub(crate) recording: Option<crate::record::Recording>,
    /// Subtrees read since the current query began. A selector's later parts, and the snapshot or
    /// inspection a query scopes, look inside them instead of reading the same elements again.
    reads: Reads,
}

/// Whole subtrees read during one query, and where each element sits in them.
#[derive(Default)]
struct Reads {
    trees: Vec<Vec<TreeNode>>,
    at: HashMap<NodeId, (usize, usize)>,
}

impl Reads {
    fn clear(&mut self) {
        self.trees.clear();
        self.at.clear();
    }

    /// `node`'s subtree from a tree read earlier, with depths from `node`, if one holds it.
    fn get(&self, node: &NodeId, max_depth: Option<usize>) -> Option<Vec<TreeNode>> {
        let &(t, i) = self.at.get(node)?;
        let tree = &self.trees[t];
        let base = tree[i].depth;
        let end = tree[i + 1..].iter().position(|n| n.depth <= base).map_or(tree.len(), |p| i + 1 + p);
        Some(
            tree[i..end]
                .iter()
                .filter(|n| max_depth.is_none_or(|d| n.depth - base <= d))
                .map(|n| TreeNode { node: n.node.clone(), info: n.info.clone(), depth: n.depth - base })
                .collect(),
        )
    }

    fn add(&mut self, tree: Vec<TreeNode>) {
        let t = self.trees.len();
        for (i, n) in tree.iter().enumerate() {
            self.at.entry(n.node.clone()).or_insert((t, i));
        }
        self.trees.push(tree);
    }
}

impl Session {
    pub fn new(backend: Box<dyn Backend>) -> Self {
        Session {
            backend,
            snapshot_seq: 0,
            latest_snapshot: None,
            refs: HashMap::new(),
            last_inspected: None,
            recording: None,
            reads: Reads::default(),
        }
    }

    pub fn backend_name(&self) -> &'static str {
        self.backend.name()
    }

    /// Parse a key or chord such as `Mod+S` for this session's platform.
    pub fn chord(&self, chord: &str) -> Result<crate::keys::Chord, String> {
        crate::keys::Chord::parse(chord, self.backend.mod_key())
    }

    /// Top-level windows.
    pub fn windows(&mut self) -> Result<Vec<ElementInfo>, EngineError> {
        let roots = self.backend.roots()?;
        roots.iter().map(|n| self.backend.info(n).map_err(Into::into)).collect()
    }

    /// All elements the selector matches right now, in tree order.
    pub fn query(&mut self, selector: &str) -> Result<Vec<NodeId>, EngineError> {
        let nodes = self.query_keeping_reads(selector);
        self.reads.clear();
        nodes
    }

    /// [`Session::query`], keeping the subtrees it read for the caller to look inside; the caller
    /// clears them with [`Session::clear_reads`] when it is done.
    pub(crate) fn query_keeping_reads(&mut self, selector: &str) -> Result<Vec<NodeId>, EngineError> {
        self.reads.clear();
        let selector = Selector::parse(selector)?;
        let mut current: Option<Vec<NodeId>> = None;
        for part in &selector.parts {
            current = Some(match part {
                Part::Ref(r) => vec![self.resolve_ref(r)?],
                Part::App(pid) => self.top_level(|info| info.pid == Some(*pid))?,
                Part::Window(m) => self.top_level(|info| m.matches(&info.name))?,
                Part::Nth(n) => {
                    let set = current.unwrap_or_default();
                    let idx = if *n < 0 { set.len() as i64 + n } else { *n };
                    usize::try_from(idx).ok().and_then(|i| set.get(i).cloned()).into_iter().collect()
                }
                _ => self.find_matching(part, current)?,
            });
        }
        Ok(current.unwrap_or_default())
    }

    pub fn count(&mut self, selector: &str) -> Result<usize, EngineError> {
        Ok(self.query(selector)?.len())
    }

    /// Info for the single element the selector matches.
    ///
    /// Waits up to `timeout` for a match to appear, like Playwright's
    /// `isChecked()` or `inputValue()`: a tree walk can miss an element for a
    /// moment while the app is busy redrawing. Several matches fail at once
    /// (strict mode). A zero timeout reads once and never waits.
    pub fn info(&mut self, selector: &str, timeout: Duration) -> Result<ElementInfo, EngineError> {
        let deadline = Instant::now() + timeout;
        loop {
            let nodes = self.query(selector)?;
            match nodes.len() {
                0 => {}
                1 => match self.backend.info(&nodes[0]) {
                    Ok(info) => return Ok(info),
                    Err(BackendError::Gone) => {}
                    Err(e) => return Err(e.into()),
                },
                _ => return Err(self.strict_violation(selector, &nodes)),
            }
            if Instant::now() >= deadline {
                let message = if timeout.is_zero() {
                    format!("no element matches `{selector}`")
                } else {
                    format!("timed out after {}ms: no element matches `{selector}`", timeout.as_millis())
                };
                return Err(
                    EngineError::new(ErrorKind::Timeout, message).hint("take a snapshot to see what is on screen")
                );
            }
            std::thread::sleep(POLL_INTERVAL);
        }
    }

    pub fn wait_for(&mut self, selector: &str, state: WaitState, timeout: Duration) -> Result<(), EngineError> {
        let deadline = Instant::now() + timeout;
        loop {
            let nodes = self.query(selector)?;
            let done = match state {
                WaitState::Attached => !nodes.is_empty(),
                WaitState::Detached => nodes.is_empty(),
                WaitState::Visible | WaitState::Hidden => {
                    let mut any_visible = false;
                    for n in &nodes {
                        match self.backend.info(n) {
                            Ok(i) if i.states.visible => any_visible = true,
                            _ => {}
                        }
                    }
                    (state == WaitState::Visible) == any_visible
                }
            };
            if done {
                return Ok(());
            }
            if Instant::now() >= deadline {
                return Err(EngineError::new(
                    ErrorKind::Timeout,
                    format!("timed out after {}ms waiting for `{selector}` to be {state:?}", timeout.as_millis()),
                ));
            }
            std::thread::sleep(POLL_INTERVAL);
        }
    }

    /// Wait until exactly one element matches and is actionable, then act on it.
    ///
    /// Several matches fail at once (strict mode). No match, or a match that is
    /// hidden or disabled, is retried until the timeout.
    pub fn act(&mut self, selector: &str, action: &Action, timeout: Duration) -> Result<ActionResult, EngineError> {
        let deadline = Instant::now() + timeout;
        let (node, before) = self.actionable_info(selector, deadline, timeout)?;
        let mut result = self.perform_in_view(&node, action)?;
        if result.effect == Effect::SuspectedNoop {
            result.effect = self.settle_effect(&node, action, &before, deadline);
        }
        Ok(result)
    }

    /// A backend that saw no change right after an action may have looked too early: apps
    /// apply changes asynchronously (a WPF checkbox shows its new state 350-480 ms later). Read
    /// the element again until the change shows or the call's deadline (at most
    /// `SETTLE_LIMIT`) passes. Only changes the engine can see in `ElementInfo` are checked.
    fn settle_effect(&mut self, node: &NodeId, action: &Action, before: &ElementInfo, deadline: Instant) -> Effect {
        let changed = |now: &ElementInfo| -> Option<bool> {
            match action {
                Action::Click => before.states.checked.map(|b| now.states.checked != Some(b)),
                Action::Fill(text) => Some(now.value.as_deref().is_some_and(|v| crate::text::filled(v, text))),
                Action::Select => Some(now.states.selected),
                Action::Expand => Some(now.states.expanded == Some(true)),
                Action::Collapse => Some(now.states.expanded == Some(false)),
                _ => None,
            }
        };
        let limit = deadline.min(Instant::now() + SETTLE_LIMIT);
        loop {
            match self.backend.info(node) {
                Ok(now) => match changed(&now) {
                    Some(true) => return Effect::Confirmed,
                    Some(false) => {}
                    None => return Effect::SuspectedNoop,
                },
                Err(_) => return Effect::SuspectedNoop,
            }
            if Instant::now() >= limit {
                return Effect::SuspectedNoop;
            }
            std::thread::sleep(SETTLE_POLL);
        }
    }

    /// Perform `action`; when the backend refuses because the element is off-screen, scroll it
    /// into view and try once more.
    fn perform_in_view(&mut self, node: &NodeId, action: &Action) -> Result<ActionResult, BackendError> {
        match self.backend.perform(node, action) {
            Err(BackendError::OffScreen(m)) => match self.backend.scroll_into_view(node) {
                Ok(()) => self.backend.perform(node, action),
                Err(_) => Err(BackendError::OffScreen(m)),
            },
            other => other,
        }
    }

    /// Drag the element `selector` matches onto the element `target` matches, with the
    /// pointer. Both must be single, visible and enabled matches, and both share one
    /// `timeout`.
    pub fn drag(&mut self, selector: &str, target: &str, timeout: Duration) -> Result<ActionResult, EngineError> {
        let deadline = Instant::now() + timeout;
        let source = self.actionable(selector, deadline, timeout)?;
        let to = self.actionable(target, deadline, timeout)?;
        Ok(self.perform_in_view(&source, &Action::Pointer(Pointer::DragTo(to)))?)
    }

    /// The single visible, enabled element `selector` matches, waiting until `deadline`.
    fn actionable(&mut self, selector: &str, deadline: Instant, timeout: Duration) -> Result<NodeId, EngineError> {
        Ok(self.actionable_info(selector, deadline, timeout)?.0)
    }

    /// [`Session::actionable`], with the element's info as it was when it became ready.
    fn actionable_info(
        &mut self,
        selector: &str,
        deadline: Instant,
        timeout: Duration,
    ) -> Result<(NodeId, ElementInfo), EngineError> {
        self.wait_ready(selector, deadline, timeout, true, |info| {
            if !info.states.visible {
                Some("not visible")
            } else if !info.states.enabled {
                Some("disabled")
            } else {
                None
            }
        })
    }

    /// A PNG of the single matching element, or of the top-level window or dialog it is
    /// (`CaptureKind::Window`). Waits like actions do for one visible match with bounds;
    /// disabled elements are fine.
    pub fn screenshot(&mut self, selector: &str, kind: CaptureKind, timeout: Duration) -> Result<Capture, EngineError> {
        let (node, _) =
            self.wait_ready(selector, Instant::now() + timeout, timeout, true, |info| match info.bounds {
                _ if !info.states.visible => Some("not visible"),
                Some(b) if b.width >= 1.0 && b.height >= 1.0 => None,
                Some(_) => Some("empty (zero width or height)"),
                None => Some("without bounds"),
            })?;
        if kind == CaptureKind::Window && !self.backend.roots()?.contains(&node) {
            return Err(EngineError::new(
                ErrorKind::InvalidParams,
                format!("`{selector}` is not a top-level window or dialog"),
            )
            .hint("start the selector with window= or app=, or take an element screenshot instead"));
        }
        let image = self.backend.capture(&node, kind)?;
        encode_png(&image)
            .map_err(|e| EngineError::new(ErrorKind::Backend, format!("cannot encode the screenshot: {e}")))
    }

    /// Wait until exactly one element matches and `not_ready` has no objection to it.
    ///
    /// `not_ready` says why an element cannot be used yet ("disabled"). Several matches
    /// fail at once (strict mode); no match, or one that is not ready, is retried until
    /// `deadline`. `timeout` is only for the error message. With `scroll`, an element that
    /// is not visible is scrolled into view once (it may only be scrolled out of its list).
    fn wait_ready(
        &mut self,
        selector: &str,
        deadline: Instant,
        timeout: Duration,
        scroll: bool,
        not_ready: impl Fn(&ElementInfo) -> Option<&'static str>,
    ) -> Result<(NodeId, ElementInfo), EngineError> {
        let mut scrolled: Option<NodeId> = None;
        loop {
            let nodes = self.query(selector)?;
            if nodes.len() > 1 {
                return Err(self.strict_violation(selector, &nodes));
            }
            let mut last = None;
            if let Some(node) = nodes.first() {
                // An element that went away since the query is retried like no match.
                match self.backend.info(node) {
                    Ok(info) => match not_ready(&info) {
                        None => return Ok((node.clone(), info)),
                        Some(_) if scroll && !info.states.visible && scrolled.as_ref() != Some(node) => {
                            scrolled = Some(node.clone());
                            if self.backend.scroll_into_view(node).is_ok() {
                                continue;
                            }
                            last = Some((info, "not visible"));
                        }
                        Some(why) => last = Some((info, why)),
                    },
                    Err(BackendError::Gone) => {}
                    Err(e) => return Err(e.into()),
                }
            }
            if Instant::now() >= deadline {
                return Err(match last {
                    None => EngineError::new(
                        ErrorKind::Timeout,
                        format!("timed out after {}ms: no element matches `{selector}`", timeout.as_millis()),
                    )
                    .hint("take a snapshot to see what is on screen"),
                    Some((info, why)) => {
                        let mut e = EngineError::new(
                            ErrorKind::NotActionable,
                            format!("timed out after {}ms: `{selector}` is {why}", timeout.as_millis()),
                        )
                        .hint(format!("the element exists but is {why}; wait for the app or check its state"));
                        e.candidates = vec![info];
                        e
                    }
                });
            }
            std::thread::sleep(POLL_INTERVAL);
        }
    }

    /// A YAML outline of the visible tree with refs agents can act on.
    pub fn snapshot(&mut self, options: &SnapshotOptions) -> Result<Snapshot, EngineError> {
        let snapshot = self.snapshot_reads(options);
        self.reads.clear();
        snapshot
    }

    fn snapshot_reads(&mut self, options: &SnapshotOptions) -> Result<Snapshot, EngineError> {
        self.reads.clear();
        let roots = match &options.scope {
            None => self.backend.roots()?,
            Some(sel) => {
                let nodes = self.query_keeping_reads(sel)?;
                if nodes.len() > 1 {
                    return Err(self.strict_violation(sel, &nodes));
                }
                nodes
            }
        };
        let id = self.next_snapshot_id();
        let mut refs = HashMap::new();
        let mut text = String::new();
        let mut counter = 0u64;
        for root in &roots {
            self.render(root, options.depth, &id, &mut counter, &mut refs, &mut text)?;
        }
        self.set_refs(&id, refs);
        Ok(Snapshot { snapshot_id: id, text })
    }

    pub(crate) fn next_snapshot_id(&mut self) -> String {
        self.snapshot_seq += 1;
        format!("s{}", self.snapshot_seq)
    }

    /// Make `refs` the ones that resolve, as snapshot `id`.
    pub(crate) fn set_refs(&mut self, id: &str, refs: HashMap<String, NodeId>) {
        self.refs = refs;
        self.latest_snapshot = Some(id.to_string());
    }

    /// Append the outline of `root`'s visible subtree to `out`, recording a ref per element.
    fn render(
        &mut self,
        root: &NodeId,
        max_depth: Option<usize>,
        snapshot_id: &str,
        counter: &mut u64,
        refs: &mut HashMap<String, NodeId>,
        out: &mut String,
    ) -> Result<(), EngineError> {
        let tree = self.subtree(root, max_depth)?;
        // Depth of the hidden element whose subtree is being skipped.
        let mut hidden: Option<usize> = None;
        for (i, t) in tree.iter().enumerate() {
            match hidden {
                Some(h) if t.depth > h => continue,
                _ => hidden = None,
            }
            if !t.info.states.visible {
                hidden = Some(t.depth);
                continue;
            }
            *counter += 1;
            let r = format!("{snapshot_id}e{counter}");
            refs.insert(r.clone(), t.node.clone());
            let has_children = tree.get(i + 1).is_some_and(|next| next.depth > t.depth);

            out.push_str(&"  ".repeat(t.depth));
            out.push_str("- ");
            out.push_str(&outline(&t.info));
            out.push_str(&format!(" [ref={r}]"));
            if let Some(v) = t.info.value.as_deref().filter(|v| !v.is_empty()) {
                out.push_str(&format!(": {}", quote(v)));
            } else if has_children {
                out.push(':');
            }
            out.push('\n');
        }
        Ok(())
    }

    fn resolve_ref(&self, r: &str) -> Result<NodeId, EngineError> {
        let snapshot = r.split_once('e').map(|(s, _)| s).unwrap_or("");
        if self.latest_snapshot.as_deref() != Some(snapshot) {
            return Err(EngineError::new(ErrorKind::StaleRef, format!("ref `{r}` is not from the latest snapshot"))
                .hint("take a new snapshot and use its refs"));
        }
        self.refs.get(r).cloned().ok_or_else(|| EngineError::new(ErrorKind::StaleRef, format!("unknown ref `{r}`")))
    }

    /// Matching descendants of `scopes`, or of the whole desktop (roots
    /// included) when `scopes` is `None`. Tree order, no duplicates.
    /// Top-level elements that pass `keep`, without walking any subtree.
    /// The top-level elements `keep` accepts. Hidden ones are left out when a visible one
    /// matches too: apps keep invisible top-level windows around (the Store Notepad and
    /// Character Map on Windows 11), and `app=<pid>` means the one the user sees.
    fn top_level(&mut self, keep: impl Fn(&ElementInfo) -> bool) -> Result<Vec<NodeId>, EngineError> {
        let mut out = Vec::new();
        for root in self.backend.roots()? {
            match self.backend.info(&root) {
                Ok(info) if keep(&info) => out.push((root, info.states.visible)),
                Ok(_) | Err(BackendError::Gone) => {}
                Err(e) => return Err(e.into()),
            }
        }
        if out.iter().any(|(_, visible)| *visible) {
            out.retain(|(_, visible)| *visible);
        }
        Ok(out.into_iter().map(|(n, _)| n).collect())
    }

    fn find_matching(&mut self, part: &Part, scopes: Option<Vec<NodeId>>) -> Result<Vec<NodeId>, EngineError> {
        let mut out = Vec::new();
        let mut seen = std::collections::HashSet::new();
        let starts = match scopes {
            None => {
                let roots = self.backend.roots()?;
                for r in &roots {
                    self.walk(r, part, true, &mut out, &mut seen)?;
                }
                return Ok(out);
            }
            Some(s) => s,
        };
        for s in &starts {
            self.walk(s, part, false, &mut out, &mut seen)?;
        }
        Ok(out)
    }

    fn walk(
        &mut self,
        node: &NodeId,
        part: &Part,
        include_self: bool,
        out: &mut Vec<NodeId>,
        seen: &mut std::collections::HashSet<NodeId>,
    ) -> Result<(), EngineError> {
        let tree = match self.subtree(node, None) {
            Ok(t) => t,
            Err(BackendError::Gone) => return Ok(()),
            Err(e) => return Err(e.into()),
        };
        let name = part.item_name().map(str::to_owned);
        let mut containers = Vec::new();
        for (i, t) in tree.into_iter().enumerate() {
            if name.is_some() && matches!(t.info.role, Role::Table | Role::List | Role::Tree) {
                containers.push(t.node.clone());
            }
            if i == 0 && !include_self {
                continue;
            }
            if part.matches(&t.info) && seen.insert(t.node.clone()) {
                out.push(t.node);
            }
        }
        // A virtualizing grid or list holds only the rows on screen: ask it for the others by
        // name, so a row scrolled out of view is found, and strictness counts it.
        if let Some(name) = name {
            for c in containers {
                let Ok(Some(items)) = self.backend.find_items(&c, &name) else { continue };
                for item in items {
                    if seen.contains(&item) {
                        continue;
                    }
                    if self.backend.info(&item).is_ok_and(|info| part.matches(&info)) {
                        seen.insert(item.clone());
                        out.push(item);
                    }
                }
            }
        }
        Ok(())
    }

    /// `node`'s subtree: from a tree this query already read when one holds it, else from the
    /// backend. A whole read is kept for the rest of the query.
    pub(crate) fn subtree(&mut self, node: &NodeId, max_depth: Option<usize>) -> Result<Vec<TreeNode>, BackendError> {
        if let Some(tree) = self.reads.get(node, max_depth) {
            return Ok(tree);
        }
        let tree = self.backend.subtree(node, max_depth)?;
        // Only whole reads are kept: a depth-limited one cannot answer for deeper parts.
        if max_depth.is_none() {
            self.reads.add(tree.clone());
        }
        Ok(tree)
    }

    /// Forget the subtrees kept by [`Session::query_keeping_reads`].
    pub(crate) fn clear_reads(&mut self) {
        self.reads.clear();
    }

    pub(crate) fn strict_violation(&mut self, selector: &str, nodes: &[NodeId]) -> EngineError {
        let candidates: Vec<ElementInfo> = nodes.iter().filter_map(|n| self.backend.info(n).ok()).take(10).collect();
        let mut e = EngineError::new(
            ErrorKind::StrictModeViolation,
            format!("`{selector}` matches {} elements; expected one", nodes.len()),
        )
        .hint("narrow the selector, for example with an exact name, a parent, or nth=");
        e.candidates = candidates;
        e
    }
}

/// `button "Save" [disabled]`: an element's role, name and notable states, as
/// snapshots and inspections print them.
pub(crate) fn outline(info: &ElementInfo) -> String {
    let mut out = info.role.as_str().to_string();
    if !info.name.is_empty() {
        out.push_str(&format!(" {}", quote(&info.name)));
    }
    let s = &info.states;
    if !s.enabled {
        out.push_str(" [disabled]");
    }
    if s.focused {
        out.push_str(" [focused]");
    }
    if s.checked == Some(true) {
        out.push_str(" [checked]");
    }
    if let Some(e) = s.expanded {
        out.push_str(if e { " [expanded]" } else { " [collapsed]" });
    }
    if s.selected {
        out.push_str(" [selected]");
    }
    out
}

pub(crate) fn quote(s: &str) -> String {
    format!("\"{}\"", s.replace('\\', "\\\\").replace('"', "\\\""))
}

fn encode_png(image: &Image) -> Result<Capture, String> {
    let expected = image.width as usize * image.height as usize * 4;
    if image.width == 0 || image.height == 0 || image.rgba.len() != expected {
        return Err(format!(
            "the backend returned {} bytes for a {}x{} image",
            image.rgba.len(),
            image.width,
            image.height
        ));
    }
    let mut png = Vec::new();
    let mut encoder = png::Encoder::new(&mut png, image.width, image.height);
    encoder.set_color(png::ColorType::Rgba);
    encoder.set_depth(png::BitDepth::Eight);
    // Screenshots are big and flat; fast compression keeps them quick to take.
    encoder.set_compression(png::Compression::Fast);
    let mut writer = encoder.write_header().map_err(|e| e.to_string())?;
    writer.write_image_data(&image.rgba).map_err(|e| e.to_string())?;
    writer.finish().map_err(|e| e.to_string())?;
    Ok(Capture { png, width: image.width, height: image.height, scale: image.scale, bounds: image.bounds })
}

#[cfg(test)]
mod virtualized_tests {
    use super::*;
    use pantomima_protocol::States;

    /// A window with a grid that holds one realized row, "near", and can look up "far".
    struct Grid;

    fn info(role: Role, name: &str) -> ElementInfo {
        ElementInfo {
            role,
            name: name.into(),
            value: None,
            test_id: None,
            native_role: None,
            pid: Some(1),
            states: States { visible: true, enabled: true, ..Default::default() },
            bounds: None,
        }
    }

    impl Backend for Grid {
        fn name(&self) -> &'static str {
            "grid"
        }
        fn roots(&mut self) -> Result<Vec<NodeId>, BackendError> {
            Ok(vec![NodeId("w".into())])
        }
        fn children(&mut self, node: &NodeId) -> Result<Vec<NodeId>, BackendError> {
            Ok(match node.0.as_str() {
                "w" => vec![NodeId("g".into())],
                "g" => vec![NodeId("near".into())],
                _ => Vec::new(),
            })
        }
        fn info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError> {
            Ok(match node.0.as_str() {
                "w" => info(Role::Window, "Win"),
                "g" => info(Role::Table, "Orders"),
                name => info(Role::Row, name),
            })
        }
        fn find_items(&mut self, container: &NodeId, name: &str) -> Result<Option<Vec<NodeId>>, BackendError> {
            Ok((container.0 == "g")
                .then(|| ["near", "far"].iter().filter(|n| **n == name).map(|n| NodeId((*n).into())).collect()))
        }
        fn perform(&mut self, _: &NodeId, _: &Action) -> Result<ActionResult, BackendError> {
            Err(BackendError::Gone)
        }
    }

    #[test]
    fn a_row_out_of_view_is_found_by_its_exact_name() {
        let mut s = Session::new(Box::new(Grid));
        assert_eq!(s.count(r#"role=table >> role=row[name="far"]"#).unwrap(), 1);
        assert_eq!(s.count(r#"role=row[name="far"]"#).unwrap(), 1);
        // Found in the tree and by the container: counted once.
        assert_eq!(s.count(r#"role=row[name="near"]"#).unwrap(), 1);
        // Only an item role with an exact name asks the container.
        assert_eq!(s.count(r#"role=row[name~="far"]"#).unwrap(), 0);
        assert_eq!(s.count(r#"text="far""#).unwrap(), 0);
        assert_eq!(s.count("role=row").unwrap(), 1);
    }
}
