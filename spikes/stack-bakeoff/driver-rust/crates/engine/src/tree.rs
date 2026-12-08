//! Turning a platform read into the wire tree, with refs. Pure.

use spike_model::{Node, Role};
use spike_ports::{AppTree, NodeId, RawNode};

/// The refs of one app's latest snapshot: `e{first}` .. `e{first + ids.len() - 1}`. Refs are
/// numbered on from one snapshot to the next, so a ref from an older snapshot is recognisably stale
/// rather than silently pointing at whatever took its number.
#[derive(Debug, Clone, Default, PartialEq)]
pub struct RefMap {
    pub first: u64,
    /// `None` for the synthetic application root.
    pub ids: Vec<Option<NodeId>>,
}

/// Where a ref string points.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RefLookup {
    Node(NodeId),
    Root,
    Stale,
    Unknown,
}

impl RefMap {
    pub fn next_first(&self) -> u64 {
        self.first + self.ids.len() as u64
    }

    pub fn lookup(&self, r: &str) -> RefLookup {
        let Some(n) = r.strip_prefix('e').and_then(|n| n.parse::<u64>().ok()) else {
            return RefLookup::Unknown;
        };
        if n < self.first {
            return RefLookup::Stale;
        }
        match self.ids.get((n - self.first) as usize) {
            Some(Some(id)) => RefLookup::Node(*id),
            Some(None) => RefLookup::Root,
            None => RefLookup::Unknown,
        }
    }
}

/// The wire tree: a synthetic `application` root over the windows, refs numbered from `first` in
/// document order. Also returns the node count and the ref map.
pub fn build(tree: AppTree, first: u64, max_depth: Option<u32>, max_nodes: Option<usize>) -> (Node, RefMap) {
    let mut refs = RefMap { first, ids: vec![None] };
    let mut root = Node {
        ref_: format!("e{first}"),
        role: Role::Application,
        name: Some(tree.app_name),
        test_id: None,
        value: None,
        enabled: None,
        checked: None,
        bounds: None,
        focused: None,
        offscreen: None,
        children: Vec::new(),
    };
    let budget = max_nodes.unwrap_or(usize::MAX);
    if max_depth != Some(0) {
        for w in tree.windows {
            if refs.ids.len() >= budget {
                break;
            }
            root.children.push(convert(w, 1, max_depth, budget, &mut refs));
        }
    }
    (root, refs)
}

fn convert(raw: RawNode, depth: u32, max_depth: Option<u32>, budget: usize, refs: &mut RefMap) -> Node {
    let r = format!("e{}", refs.next_first());
    refs.ids.push(Some(raw.id));
    let mut children = Vec::new();
    if max_depth.is_none_or(|d| depth < d) {
        for c in raw.children {
            if refs.ids.len() >= budget {
                break;
            }
            children.push(convert(c, depth + 1, max_depth, budget, refs));
        }
    }
    Node {
        ref_: r,
        role: raw.role,
        name: raw.name,
        test_id: raw.test_id,
        value: raw.value,
        enabled: raw.enabled,
        checked: raw.checked,
        bounds: raw.bounds,
        focused: raw.focused,
        offscreen: raw.offscreen,
        children,
    }
}

pub fn count(n: &Node) -> usize {
    1 + n.children.iter().map(count).sum::<usize>()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn raw(index: u32, role: Role, children: Vec<RawNode>) -> RawNode {
        let mut n = RawNode::bare(NodeId { generation: 3, index }, role);
        n.children = children;
        n
    }

    fn app() -> AppTree {
        let w = raw(
            0,
            Role::Window,
            vec![raw(1, Role::Button, vec![]), raw(2, Role::Group, vec![raw(3, Role::Text, vec![])])],
        );
        AppTree { app_name: "Fixture".into(), windows: vec![w] }
    }

    #[test]
    fn refs_follow_document_order_from_first() {
        let (root, refs) = build(app(), 1, None, None);
        assert_eq!(root.ref_, "e1");
        assert_eq!(root.name.as_deref(), Some("Fixture"));
        assert_eq!(count(&root), 5);
        assert_eq!(root.children[0].children[1].children[0].ref_, "e5");
        assert_eq!(refs.lookup("e5"), RefLookup::Node(NodeId { generation: 3, index: 3 }));
        assert_eq!(refs.lookup("e1"), RefLookup::Root);
        assert_eq!(refs.lookup("e6"), RefLookup::Unknown);
        assert_eq!(refs.lookup("x"), RefLookup::Unknown);

        let (_, next) = build(app(), refs.next_first(), None, None);
        assert_eq!(next.first, 6);
        assert_eq!(next.lookup("e5"), RefLookup::Stale);
        assert_eq!(next.lookup("e10"), RefLookup::Node(NodeId { generation: 3, index: 3 }));
    }

    #[test]
    fn depth_and_max_nodes_cut_the_tree() {
        let (root, _) = build(app(), 1, Some(0), None);
        assert_eq!(count(&root), 1);
        let (root, _) = build(app(), 1, Some(1), None);
        assert_eq!(count(&root), 2);
        let (root, _) = build(app(), 1, Some(2), None);
        assert_eq!(count(&root), 4);
        let (root, refs) = build(app(), 1, None, Some(3));
        assert_eq!(count(&root), 3);
        assert_eq!(refs.ids.len(), 3);
    }
}
