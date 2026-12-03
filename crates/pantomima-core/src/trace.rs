//! Time spent in the backend, per method, for finding where a driver call goes.
//!
//! [`Traced`] wraps a backend and adds up how often each method ran and how long it took.
//! The driver turns it on with `PANTOMIMA_TRACE` and writes one line per request, so a slow
//! step splits into backend reads, actions and what is left (engine polling and waits).

use std::collections::BTreeMap;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use pantomima_protocol::{ActionResult, ElementInfo};

use crate::backend::{Action, Backend, BackendError, CaptureKind, Image, NodeId, TreeNode, UserEvent};
use crate::keys::ModKey;

/// Calls and time of one backend method.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct MethodStats {
    pub calls: u64,
    pub time: Duration,
    /// Elements returned, for `subtree`, `children` and `roots`.
    pub nodes: u64,
}

/// Backend methods by name, since the last [`TraceHandle::take`].
pub type Stats = BTreeMap<&'static str, MethodStats>;

/// Reads and resets what a [`Traced`] backend counted.
#[derive(Clone, Default)]
pub struct TraceHandle(Arc<Mutex<Stats>>);

impl TraceHandle {
    pub fn take(&self) -> Stats {
        std::mem::take(&mut *self.0.lock().unwrap_or_else(|e| e.into_inner()))
    }
}

/// A backend that counts its calls and their time.
pub struct Traced {
    inner: Box<dyn Backend>,
    stats: TraceHandle,
}

impl Traced {
    pub fn new(inner: Box<dyn Backend>) -> (Self, TraceHandle) {
        let stats = TraceHandle::default();
        (Traced { inner, stats: stats.clone() }, stats)
    }

    fn time<R>(
        &mut self,
        method: &'static str,
        f: impl FnOnce(&mut dyn Backend) -> R,
        nodes: impl Fn(&R) -> usize,
    ) -> R {
        let t0 = Instant::now();
        let r = f(self.inner.as_mut());
        let elapsed = t0.elapsed();
        let mut stats = self.stats.0.lock().unwrap_or_else(|e| e.into_inner());
        let s = stats.entry(method).or_default();
        s.calls += 1;
        s.time += elapsed;
        s.nodes += nodes(&r) as u64;
        r
    }
}

fn none<R>(_: &R) -> usize {
    0
}

fn len<T>(r: &Result<Vec<T>, BackendError>) -> usize {
    r.as_ref().map_or(0, Vec::len)
}

impl Backend for Traced {
    fn name(&self) -> &'static str {
        self.inner.name()
    }

    fn mod_key(&self) -> ModKey {
        self.inner.mod_key()
    }

    fn roots(&mut self) -> Result<Vec<NodeId>, BackendError> {
        self.time("roots", |b| b.roots(), len)
    }

    fn children(&mut self, node: &NodeId) -> Result<Vec<NodeId>, BackendError> {
        self.time("children", |b| b.children(node), len)
    }

    fn info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError> {
        self.time("info", |b| b.info(node), none)
    }

    fn subtree(&mut self, node: &NodeId, max_depth: Option<usize>) -> Result<Vec<TreeNode>, BackendError> {
        self.time("subtree", |b| b.subtree(node, max_depth), len)
    }

    fn focused_window(&mut self) -> Result<Option<NodeId>, BackendError> {
        self.time("focused_window", |b| b.focused_window(), none)
    }

    fn start_recording(&mut self) -> Result<(), BackendError> {
        self.inner.start_recording()
    }

    fn user_events(&mut self) -> Result<Vec<UserEvent>, BackendError> {
        self.time("user_events", |b| b.user_events(), len)
    }

    fn stop_recording(&mut self) {
        self.inner.stop_recording()
    }

    fn perform(&mut self, node: &NodeId, action: &Action) -> Result<ActionResult, BackendError> {
        self.time("perform", |b| b.perform(node, action), none)
    }

    fn scroll_into_view(&mut self, node: &NodeId) -> Result<(), BackendError> {
        self.time("scroll_into_view", |b| b.scroll_into_view(node), none)
    }

    fn find_items(&mut self, container: &NodeId, name: &str) -> Result<Option<Vec<NodeId>>, BackendError> {
        self.time("find_items", |b| b.find_items(container, name), none)
    }

    fn capture(&mut self, node: &NodeId, kind: CaptureKind) -> Result<Image, BackendError> {
        self.time("capture", |b| b.capture(node, kind), none)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Two;

    impl Backend for Two {
        fn name(&self) -> &'static str {
            "two"
        }
        fn roots(&mut self) -> Result<Vec<NodeId>, BackendError> {
            Ok(vec![NodeId("a".into()), NodeId("b".into())])
        }
        fn children(&mut self, _: &NodeId) -> Result<Vec<NodeId>, BackendError> {
            Ok(Vec::new())
        }
        fn info(&mut self, _: &NodeId) -> Result<ElementInfo, BackendError> {
            Err(BackendError::Gone)
        }
        fn perform(&mut self, _: &NodeId, _: &Action) -> Result<ActionResult, BackendError> {
            Err(BackendError::Gone)
        }
    }

    #[test]
    fn counts_calls_and_nodes_until_taken() {
        let (mut b, stats) = Traced::new(Box::new(Two));
        b.roots().unwrap();
        b.roots().unwrap();
        let _ = b.info(&NodeId("a".into()));
        let s = stats.take();
        assert_eq!((s["roots"].calls, s["roots"].nodes), (2, 4));
        assert_eq!(s["info"].calls, 1);
        assert!(stats.take().is_empty());
    }
}
