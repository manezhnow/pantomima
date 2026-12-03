use pantomima_protocol::{ActionResult, ElementInfo, MouseButton, Rect};

use crate::keys::{Chord, ModKey};

/// Opaque handle a backend uses to find an element again.
///
/// Each backend decides what goes inside: a UIA runtime id, an AXUIElement
/// pointer key, an AT-SPI bus name plus object path, a mock index.
#[derive(Debug, Clone, PartialEq, Eq, Hash)]
pub struct NodeId(pub String);

#[derive(Debug, Clone, PartialEq)]
pub enum Action {
    Click,
    /// Replace the element's value with this text. On a slider, the text is a number.
    Fill(String),
    /// A key or chord, parsed by [`Chord::parse`] with the backend's [`Backend::mod_key`].
    Press(Chord),
    /// Select this item: a list item, tab, tree item or option.
    Select,
    /// Select the option with exactly this name inside a combobox, list or tab list.
    SelectOption(String),
    /// Open a combobox, menu or tree item.
    Expand,
    /// Close a combobox, menu or tree item.
    Collapse,
    /// A pointer gesture at the centre of the element, always with synthesized pointer
    /// input (never an accessibility action), checked like the pointer click fallback.
    Pointer(Pointer),
}

/// Gestures that only pointer input can make.
#[derive(Debug, Clone, PartialEq)]
pub enum Pointer {
    /// Press and release `button` `count` times in a row (2 is a double click).
    Click { button: MouseButton, count: u32 },
    /// Move the pointer onto the element and leave it there.
    Hover,
    /// Turn the wheel over the element by this many notches: positive `dy` scrolls down,
    /// positive `dx` scrolls right.
    Scroll { dx: i32, dy: i32 },
    /// Press the left button on the element, move to the centre of `to` and release there.
    DragTo(NodeId),
}

/// What a screenshot shows.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CaptureKind {
    /// The element's bounds, cut out of its window (or the screen).
    Element,
    /// A whole top-level window or dialog.
    Window,
}

/// Raw pixels from a backend; the engine turns them into a PNG.
#[derive(Debug, Clone, PartialEq)]
pub struct Image {
    pub width: u32,
    pub height: u32,
    /// `width * height` pixels, 4 bytes each (red, green, blue, alpha), row by row from the top.
    pub rgba: Vec<u8>,
    /// Image pixels per unit of `bounds` (2 on a Retina display).
    pub scale: f64,
    /// The area the pixels show, in the coordinates of `ElementInfo.bounds`.
    pub bounds: Rect,
}

/// Something a person did to an element, as the platform reported it while recording.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum UserEventKind {
    /// Pressed, invoked or clicked.
    Clicked,
    /// A checkbox or toggle changed state.
    Toggled,
    /// A list item, tab or similar became selected.
    Selected,
    /// The element's text value changed.
    ValueChanged,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct UserEvent {
    pub node: NodeId,
    pub kind: UserEventKind,
}

#[derive(Debug, Clone, PartialEq)]
pub enum BackendError {
    /// The platform or this backend cannot do this yet.
    Unsupported(String),
    /// The element no longer exists.
    Gone,
    /// `SelectOption` found no option with this name; `options` are the names it saw.
    NoSuchOption {
        option: String,
        options: Vec<String>,
    },
    /// The element exists but cannot take this action, for example a pointer click
    /// on an element that is covered.
    NotActionable(String),
    /// Like `NotActionable`, because the element is scrolled out of view or off every
    /// screen. The engine scrolls it into view and tries once more.
    OffScreen(String),
    Other(String),
}

impl std::fmt::Display for BackendError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            BackendError::Unsupported(m) => write!(f, "unsupported: {m}"),
            BackendError::Gone => write!(f, "element is gone"),
            BackendError::NoSuchOption { option, options } => {
                write!(f, "no option named `{option}`; options are {options:?}")
            }
            BackendError::NotActionable(m) | BackendError::OffScreen(m) => write!(f, "{m}"),
            BackendError::Other(m) => write!(f, "{m}"),
        }
    }
}

/// One element of a subtree read, as [`Backend::subtree`] returns it.
#[derive(Debug, Clone, PartialEq)]
pub struct TreeNode {
    pub node: NodeId,
    pub info: ElementInfo,
    /// Levels below the element the read started at, which has depth 0.
    pub depth: usize,
}

/// The seam every platform plugs into.
///
/// The engine owns selectors, waiting, strictness and snapshots; a backend only
/// walks its platform's tree and performs actions. Windows, macOS and Linux
/// backends implement this first; Android and iOS later.
pub trait Backend: Send {
    /// Short name such as `windows-uia`, `macos-ax`, `linux-atspi`, `mock`.
    fn name(&self) -> &'static str;

    /// What `Mod` means in a chord on this platform: Control, or Command on macOS.
    fn mod_key(&self) -> ModKey {
        ModKey::Control
    }

    /// Top-level windows, in z-order or creation order.
    fn roots(&mut self) -> Result<Vec<NodeId>, BackendError>;

    fn children(&mut self, node: &NodeId) -> Result<Vec<NodeId>, BackendError>;

    fn info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError>;

    /// `node` and every element under it, at most `max_depth` levels down (all levels for
    /// `None`), in tree order: each element comes before its children, and the children
    /// keep the order [`Backend::children`] gives them (ADR 0005).
    ///
    /// The engine reads trees through this, so a backend whose platform can read a whole
    /// subtree in one call (a UIA cache request with `TreeScope_Subtree`,
    /// `AXUIElementCopyMultipleAttributeValues`) overrides it; the default asks
    /// [`Backend::children`] and [`Backend::info`] node by node. `Gone` when `node` itself is
    /// gone; elements that vanish during the read are left out with their subtrees.
    fn subtree(&mut self, node: &NodeId, max_depth: Option<usize>) -> Result<Vec<TreeNode>, BackendError> {
        read_subtree(self, node, max_depth)
    }

    /// The top-level window that has keyboard focus, as one of [`Backend::roots`].
    ///
    /// `None` when the platform cannot tell; the engine then guesses from the
    /// windows' focused states.
    fn focused_window(&mut self) -> Result<Option<NodeId>, BackendError> {
        Ok(None)
    }

    /// Start listening for what a person does in any app (clicks, toggles,
    /// selections, text edits), for [`Backend::user_events`] to return.
    fn start_recording(&mut self) -> Result<(), BackendError> {
        Err(BackendError::Unsupported(format!("the {} backend cannot record yet", self.name())))
    }

    /// Events since the last call, oldest first. Their nodes resolve with `info`.
    fn user_events(&mut self) -> Result<Vec<UserEvent>, BackendError> {
        Ok(Vec::new())
    }

    fn stop_recording(&mut self) {}

    /// Perform an action. Backends try semantic routes first and report the
    /// route they used and whether the effect was confirmed. A click on an
    /// element with no accessibility action falls back to pointer input at the
    /// centre of its bounds (see [`crate::pointer`]).
    fn perform(&mut self, node: &NodeId, action: &Action) -> Result<ActionResult, BackendError>;

    /// Scroll the containers around the element so that it is in view (UIA ScrollItem,
    /// AXScrollToVisible, AT-SPI ScrollTo). The engine calls this before an action on an element
    /// that is not visible, or whose pointer target is off-screen.
    fn scroll_into_view(&mut self, node: &NodeId) -> Result<(), BackendError> {
        let _ = node;
        Err(BackendError::Unsupported(format!("the {} backend cannot scroll elements into view yet", self.name())))
    }

    /// Items of a virtualizing container (a grid or list that builds only the rows on screen)
    /// whose name is exactly `name`, including items that are not in the tree because they are
    /// scrolled out of view (UIA ItemContainer). `None` when the backend or the container cannot
    /// look items up; the engine then sees only the items in the tree.
    fn find_items(&mut self, container: &NodeId, name: &str) -> Result<Option<Vec<NodeId>>, BackendError> {
        let _ = (container, name);
        Ok(None)
    }

    /// Capture the element's pixels, or its whole window for `CaptureKind::Window` (the engine
    /// only asks that for top-level elements).
    fn capture(&mut self, node: &NodeId, kind: CaptureKind) -> Result<Image, BackendError> {
        let _ = (node, kind);
        Err(BackendError::Unsupported(format!("the {} backend cannot take screenshots yet", self.name())))
    }
}

/// [`Backend::subtree`] node by node, for backends that cannot read a subtree at once.
pub fn read_subtree<B: Backend + ?Sized>(
    backend: &mut B,
    node: &NodeId,
    max_depth: Option<usize>,
) -> Result<Vec<TreeNode>, BackendError> {
    fn below<B: Backend + ?Sized>(
        backend: &mut B,
        node: &NodeId,
        depth: usize,
        max_depth: Option<usize>,
        out: &mut Vec<TreeNode>,
    ) -> Result<(), BackendError> {
        if max_depth.is_some_and(|d| depth >= d) {
            return Ok(());
        }
        let children = match backend.children(node) {
            Ok(c) => c,
            Err(BackendError::Gone) => return Ok(()),
            Err(e) => return Err(e),
        };
        for child in children {
            match backend.info(&child) {
                Ok(info) => {
                    out.push(TreeNode { node: child.clone(), info, depth: depth + 1 });
                    below(backend, &child, depth + 1, max_depth, out)?;
                }
                Err(BackendError::Gone) => {}
                Err(e) => return Err(e),
            }
        }
        Ok(())
    }

    let info = backend.info(node)?;
    let mut out = vec![TreeNode { node: node.clone(), info, depth: 0 }];
    below(backend, node, 0, max_depth, &mut out)?;
    Ok(out)
}
