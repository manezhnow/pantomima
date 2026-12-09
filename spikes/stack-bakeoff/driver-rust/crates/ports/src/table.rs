use crate::{Keep, NodeId, Pid};

/// Native element handles of the latest read, per app and `Keep`, behind `NodeId`s. A new read of
/// the same app and kind replaces the old table, so its NodeIds become stale. Adapters share this
/// so stale-handle detection works the same everywhere.
#[derive(Debug)]
pub struct NodeTable<T> {
    next_generation: u32,
    tables: Vec<Table<T>>,
}

#[derive(Debug)]
struct Table<T> {
    pid: Pid,
    keep: Keep,
    generation: u32,
    items: Vec<T>,
}

impl<T> Default for NodeTable<T> {
    fn default() -> Self {
        NodeTable { next_generation: 1, tables: Vec::new() }
    }
}

impl<T> NodeTable<T> {
    /// Start a new table for `pid` and `keep`, dropping the one it replaces. Returns its generation.
    pub fn begin(&mut self, pid: Pid, keep: Keep) -> u32 {
        self.tables.retain(|t| !(t.pid == pid && t.keep == keep));
        let generation = self.next_generation;
        self.next_generation = self.next_generation.wrapping_add(1).max(1);
        self.tables.push(Table { pid, keep, generation, items: Vec::new() });
        generation
    }

    /// Add a handle to the table `generation`. `None` when that table is gone.
    pub fn push(&mut self, generation: u32, item: T) -> Option<NodeId> {
        let table = self.tables.iter_mut().find(|t| t.generation == generation)?;
        let index = u32::try_from(table.items.len()).ok()?;
        table.items.push(item);
        Some(NodeId { generation, index })
    }

    /// The handle behind `id`, or `None` when its table was replaced.
    pub fn get(&self, id: NodeId) -> Option<&T> {
        self.tables.iter().find(|t| t.generation == id.generation)?.items.get(id.index as usize)
    }

    /// The app a NodeId belongs to.
    pub fn pid_of(&self, id: NodeId) -> Option<Pid> {
        self.tables.iter().find(|t| t.generation == id.generation).map(|t| t.pid)
    }

    pub fn forget(&mut self, pid: Pid) {
        self.tables.retain(|t| t.pid != pid);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_new_read_of_the_same_kind_makes_old_ids_stale() {
        let mut t = NodeTable::default();
        let g1 = t.begin(7, Keep::Snapshot);
        let a = t.push(g1, "a").unwrap();
        let g2 = t.begin(7, Keep::Probe);
        let b = t.push(g2, "b").unwrap();
        // A probe does not touch the snapshot's table.
        assert_eq!(t.get(a), Some(&"a"));
        assert_eq!(t.get(b), Some(&"b"));
        let g3 = t.begin(7, Keep::Snapshot);
        assert_eq!(t.get(a), None);
        assert_eq!(t.push(g1, "late"), None);
        let c = t.push(g3, "c").unwrap();
        assert_eq!(t.get(c), Some(&"c"));
        assert_eq!(t.pid_of(c), Some(7));
        t.forget(7);
        assert_eq!(t.get(b), None);
    }
}
