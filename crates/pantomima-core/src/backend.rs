use pantomima_protocol::{ActionResult, ElementInfo, MouseButton};

/// Opaque handle a backend uses to find an element again.
///
/// Each backend decides what goes inside: a UIA runtime id, an AXUIElement
/// pointer key, an AT-SPI bus name plus object path, a mock index.
#[derive(Debug, Clone, PartialEq, Eq, Hash)]
pub struct NodeId(pub String);

#[derive(Debug, Clone, PartialEq)]
pub enum Action {
    Click,
    /// Replace the element's value with this text.
    Fill(String),
    /// A key or chord such as `Enter` or `Mod+S` (`Mod` is Ctrl, or Cmd on macOS).
    Press(String),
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

#[derive(Debug, Clone, PartialEq)]
pub enum BackendError {
    /// The platform or this backend cannot do this yet.
    Unsupported(String),
    /// The element no longer exists.
    Gone,
    /// The element exists but cannot take this action, for example a pointer click
    /// on an element that is off-screen or covered.
    NotActionable(String),
    Other(String),
}

impl std::fmt::Display for BackendError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            BackendError::Unsupported(m) => write!(f, "unsupported: {m}"),
            BackendError::Gone => write!(f, "element is gone"),
            BackendError::NotActionable(m) => write!(f, "{m}"),
            BackendError::Other(m) => write!(f, "{m}"),
        }
    }
}

/// The seam every platform plugs into.
///
/// The engine owns selectors, waiting, strictness and snapshots; a backend only
/// walks its platform's tree and performs actions. Windows, macOS and Linux
/// backends implement this first; Android and iOS later.
pub trait Backend: Send {
    /// Short name such as `windows-uia`, `macos-ax`, `linux-atspi`, `mock`.
    fn name(&self) -> &'static str;

    /// Top-level windows, in z-order or creation order.
    fn roots(&mut self) -> Result<Vec<NodeId>, BackendError>;

    fn children(&mut self, node: &NodeId) -> Result<Vec<NodeId>, BackendError>;

    fn info(&mut self, node: &NodeId) -> Result<ElementInfo, BackendError>;

    /// The top-level window that has keyboard focus, as one of [`Backend::roots`].
    ///
    /// `None` when the platform cannot tell; the engine then guesses from the
    /// windows' focused states.
    fn focused_window(&mut self) -> Result<Option<NodeId>, BackendError> {
        Ok(None)
    }

    /// Perform an action. Backends try semantic routes first and report the
    /// route they used and whether the effect was confirmed. A click on an
    /// element with no accessibility action falls back to pointer input at the
    /// centre of its bounds (see [`crate::pointer`]).
    fn perform(&mut self, node: &NodeId, action: &Action) -> Result<ActionResult, BackendError>;
}
