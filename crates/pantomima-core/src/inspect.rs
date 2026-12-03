//! `inspect`: the tree of one window, with refs and a selector for every element.
//!
//! An inspection is a snapshot (its refs replace the previous snapshot's) that also
//! suggests, for each element, the shortest selector that matches it and nothing
//! else. Suggestions are checked with the same matching the engine uses for
//! queries, over the whole window, hidden elements included, so pasting one into a
//! test finds the same element.

use std::collections::HashMap;

use pantomima_protocol::{ElementInfo, InspectedElement, Inspection};

use crate::backend::{BackendError, NodeId};
use crate::engine::{outline, quote, EngineError, Session};
use crate::selector::{Part, Selector};

#[derive(Debug, Clone, Default)]
pub struct InspectOptions {
    /// Inspect the element this selector matches instead of the focused window.
    pub scope: Option<String>,
    /// Levels below the window to show. `None` = all. Selectors are unique across
    /// the whole window either way.
    pub depth: Option<usize>,
    /// Never inspect windows of these processes, such as the terminal running the
    /// inspector: while one of them has focus, show the window inspected last.
    pub ignore_pids: Vec<u32>,
}

/// One element of the walked tree, in pre-order.
pub(crate) struct Item {
    pub(crate) node: NodeId,
    pub(crate) info: ElementInfo,
    pub(crate) depth: usize,
    /// Index just past this element's subtree.
    pub(crate) end: usize,
    pub(crate) shown: bool,
}

impl Session {
    /// The top-level window with keyboard focus: the platform's answer when it
    /// has one, otherwise the first visible window that reports focus, otherwise
    /// the first visible window.
    pub fn focused_window(&mut self) -> Result<Option<NodeId>, EngineError> {
        let roots = self.backend.roots()?;
        if let Some(n) = self.backend.focused_window()? {
            if roots.contains(&n) {
                return Ok(Some(n));
            }
        }
        let mut first_visible = None;
        for r in roots {
            match self.backend.info(&r) {
                Ok(i) if i.states.visible && i.states.focused => return Ok(Some(r)),
                Ok(i) if i.states.visible && first_visible.is_none() => first_visible = Some(r),
                Ok(_) | Err(BackendError::Gone) => {}
                Err(e) => return Err(e.into()),
            }
        }
        Ok(first_visible)
    }

    /// The focused window's tree (or the scope's), with refs and selectors.
    pub fn inspect(&mut self, options: &InspectOptions) -> Result<Inspection, EngineError> {
        self.clear_reads();
        let inspection = self.inspect_reads(options);
        self.clear_reads();
        inspection
    }

    fn inspect_reads(&mut self, options: &InspectOptions) -> Result<Inspection, EngineError> {
        let target = match &options.scope {
            Some(sel) => {
                let nodes = self.query_keeping_reads(sel)?;
                if nodes.len() > 1 {
                    return Err(self.strict_violation(sel, &nodes));
                }
                nodes.into_iter().next()
            }
            None => {
                let focused = self.focused_window()?;
                let ignored = |s: &mut Self, n: &NodeId| match s.backend.info(n) {
                    Ok(i) => i.pid.is_some_and(|p| options.ignore_pids.contains(&p)),
                    Err(_) => true,
                };
                let target = match focused {
                    Some(f) if !ignored(self, &f) => Some(f),
                    _ => self.last_inspected.clone().filter(|l| self.backend.info(l).is_ok()),
                };
                self.last_inspected = target.clone();
                target
            }
        };

        let id = self.next_snapshot_id();
        let Some(root) = target else {
            self.set_refs(&id, HashMap::new());
            return Ok(Inspection { snapshot_id: id, window: None, elements: Vec::new(), text: String::new() });
        };

        let items = self.collect(&root, options.depth)?;
        let Some(window) = items.first().map(|i| i.info.clone()) else {
            self.set_refs(&id, HashMap::new());
            return Ok(Inspection { snapshot_id: id, window: None, elements: Vec::new(), text: String::new() });
        };
        let base = match &options.scope {
            Some(sel) => sel.clone(),
            None => self.window_selector(&root, &window)?,
        };

        let mut refs = HashMap::new();
        let mut elements = Vec::new();
        let mut text = String::new();
        for (i, item) in items.iter().enumerate().filter(|(_, it)| it.shown) {
            let r = format!("{id}e{}", elements.len() + 1);
            refs.insert(r.clone(), item.node.clone());
            let relative = if i == 0 { None } else { Some(suggest(&items, i)) };
            let selector = match &relative {
                None => base.clone(),
                Some(rel) => format!("{base} >> {rel}"),
            };

            text.push_str(&"  ".repeat(item.depth));
            text.push_str("- ");
            text.push_str(&outline(&item.info));
            if i == 0 {
                if let Some(pid) = item.info.pid {
                    text.push_str(&format!(" [pid={pid}]"));
                }
            }
            text.push_str(&format!(" [ref={r}]"));
            if let Some(v) = item.info.value.as_deref().filter(|v| !v.is_empty()) {
                text.push_str(&format!(": {}", quote(v)));
            }
            text.push_str(&format!("  → {}\n", relative.as_deref().unwrap_or(&base)));

            elements.push(InspectedElement { reference: r, depth: item.depth, selector, info: item.info.clone() });
        }
        self.set_refs(&id, refs);
        Ok(Inspection { snapshot_id: id, window: Some(window), elements, text })
    }

    /// `node` and every element under it, hidden ones included: queries match those too.
    /// Empty when `node` is gone.
    pub(crate) fn collect(&mut self, node: &NodeId, max_depth: Option<usize>) -> Result<Vec<Item>, EngineError> {
        let tree = match self.subtree(node, None) {
            Ok(t) => t,
            Err(BackendError::Gone) => return Ok(Vec::new()),
            Err(e) => return Err(e.into()),
        };
        let mut items: Vec<Item> = Vec::with_capacity(tree.len());
        // Indices of the ancestors of the next element, nearest last.
        let mut open: Vec<usize> = Vec::new();
        for t in tree {
            while let Some(&a) = open.last() {
                if items[a].depth < t.depth {
                    break;
                }
                items[a].end = items.len();
                open.pop();
            }
            let parent_shown = open.last().is_none_or(|&p| items[p].shown);
            let shown = parent_shown && t.info.states.visible && max_depth.is_none_or(|d| t.depth <= d);
            open.push(items.len());
            items.push(Item { node: t.node, info: t.info, depth: t.depth, end: 0, shown });
        }
        let len = items.len();
        for a in open {
            items[a].end = len;
        }
        Ok(items)
    }

    /// `window="Title"` when the title is unique among top-level windows, else
    /// `app=pid` when the process has one window, else the title plus `nth=`.
    pub(crate) fn window_selector(&mut self, root: &NodeId, info: &ElementInfo) -> Result<String, EngineError> {
        let mut tops = Vec::new();
        for r in self.backend.roots()? {
            match self.backend.info(&r) {
                Ok(i) => tops.push((r, i)),
                Err(BackendError::Gone) => {}
                Err(e) => return Err(e.into()),
            }
        }
        let same_name: Vec<&NodeId> = tops.iter().filter(|(_, i)| i.name == info.name).map(|(n, _)| n).collect();
        if !info.name.is_empty() && same_name.len() == 1 {
            return Ok(format!("window={}", quote(&info.name)));
        }
        if let Some(pid) = info.pid {
            let same_pid: Vec<&NodeId> = tops.iter().filter(|(_, i)| i.pid == Some(pid)).map(|(n, _)| n).collect();
            if same_pid.len() == 1 {
                return Ok(format!("app={pid}"));
            }
        }
        let (base, set) = if info.name.is_empty() {
            ("window~=\"\"".to_string(), tops.iter().map(|(n, _)| n).collect::<Vec<_>>())
        } else {
            (format!("window={}", quote(&info.name)), same_name)
        };
        let nth = set.iter().position(|n| *n == root).unwrap_or(0);
        Ok(format!("{base} >> nth={nth}"))
    }
}

/// A selector for `items[i]`, relative to `items[0]` (the window or scope).
///
/// In order: a unique test id, a unique role and name, a unique role; then the
/// same under the nearest ancestor that has a unique test id or role and name;
/// then role and name (or role) with `nth=`, under that ancestor if there is one.
pub(crate) fn suggest(items: &[Item], i: usize) -> String {
    let own = candidates(&items[i].info);
    if let Some(c) = own.iter().find(|c| count_within(items, 0, &c.1) == 1) {
        return c.0.clone();
    }
    // The nearest ancestor with a unique selector of its own, if any.
    let mut nearest_anchor = None;
    for a in ancestors(items, i) {
        // A bare role is too fragile to anchor on.
        let Some(anchor) = candidates(&items[a].info)
            .into_iter()
            .filter(|c| c.0.starts_with("testid=") || c.0.contains('['))
            .find(|c| count_within(items, 0, &c.1) == 1)
        else {
            continue;
        };
        if let Some(c) = own.iter().find(|c| count_within(items, a, &c.1) == 1) {
            return format!("{} >> {}", anchor.0, c.0);
        }
        nearest_anchor.get_or_insert((a, anchor.0));
    }
    // Role and name if there is a name, else the role alone, which every element
    // has; counted under the nearest anchor, so the index survives changes elsewhere.
    let best = if items[i].info.name.is_empty() { &own[own.len() - 1] } else { &own[own.len() - 2] };
    let (from, prefix) = match &nearest_anchor {
        Some((a, sel)) => (*a, format!("{sel} >> ")),
        None => (0, String::new()),
    };
    let nth = items[from + 1..i].iter().filter(|it| best.1.matches(&it.info)).count();
    format!("{prefix}{} >> nth={nth}", best.0)
}

/// Own selectors for an element, most specific first, each with its parsed part.
fn candidates(info: &ElementInfo) -> Vec<(String, Part)> {
    let mut out = Vec::new();
    if let Some(id) = info.test_id.as_deref().filter(|s| !s.is_empty()) {
        let bare = id.chars().all(|c| c.is_ascii_alphanumeric() || "_-.:".contains(c));
        out.push(format!("testid={}", if bare { id.to_string() } else { quote(id) }));
    }
    let role = info.role.as_str();
    if !info.name.is_empty() {
        out.push(format!("role={role}[name={}]", quote(&info.name)));
    }
    out.push(format!("role={role}"));
    out.into_iter()
        .filter_map(|s| {
            let part = Selector::parse(&s).ok()?.parts.into_iter().next()?;
            Some((s, part))
        })
        .collect()
}

/// Matches of `part` strictly inside the subtree of `items[k]`.
fn count_within(items: &[Item], k: usize, part: &Part) -> usize {
    items[k + 1..items[k].end].iter().filter(|it| part.matches(&it.info)).count()
}

/// Ancestors of `items[i]`, nearest first, without the root.
fn ancestors(items: &[Item], i: usize) -> Vec<usize> {
    let mut out = Vec::new();
    let mut depth = items[i].depth;
    for j in (1..i).rev() {
        if items[j].depth < depth {
            out.push(j);
            depth = items[j].depth;
        }
    }
    out
}
