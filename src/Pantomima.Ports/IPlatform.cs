using Pantomima.Model;

namespace Pantomima.Ports;

/// The platform port (ADR 0006): everything the engine needs from an OS accessibility API, and
/// nothing that waits. Every call does one bounded piece of work within its <see cref="Budget"/> and
/// returns; the engine owns all waiting, retries and the judgement of effects.
///
/// Failures are <see cref="PlatformException"/>s whose <see cref="PlatformFailure"/> tells the
/// engine whether to retry (Busy, Gone) or give up.
public interface IPlatform
{
    Conventions Conventions { get; }

    /// The app's visible top-level windows, frontmost first.
    IReadOnlyList<NodeId> Roots(int pid, Epoch e, Budget b);

    /// One read of the subtree at `at`, with only the fields of `spec`, in as few OS calls as the
    /// platform allows.
    ReadResult Read(NodeId at, ReadSpec spec, Epoch e, Budget b);

    /// A semantic action only. No route: <see cref="PlatformFailure.NoSemanticRoute"/>; the engine,
    /// not the adapter, decides on a pointer fallback.
    Delivered Invoke(NodeId n, SemanticOp op, Budget b);

    /// Reads what a node's fields do not hold: the selected option of a combobox or list, the text of
    /// a document. Empty when the element has none of it; never waits for it to appear.
    Observed Probe(NodeId n, ProbeQuery q, Budget b);

    /// Drops caches and native handles of reads older than `olderThan`; the engine decides when.
    void Release(Epoch olderThan);

    /// The foreground window and the cursor (`system.foreground`, rule 22).
    ForegroundInfo Foreground();

    // Optional capabilities: null means "unsupported", in hello.capabilities and at once on a call,
    // before any waiting (rule 7).

    /// Window capture without raising the window.
    ICapture? Capture => null;

    /// Pointer input: hit test, raise, click.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720", Justification = "the port's name for pointer input (ADR 0006)")]
    IPointerInput? Pointer => null;

    /// Items of virtualizing lists and grids that are not in the tree yet (UIA ItemContainer).
    IItemLookup? Items => null;
}

/// Virtualizing containers (fact win.wpf.virtualized-rows): a list or grid shows only the items
/// around the visible ones in the tree; this finds the rest without reading them. A container is a
/// node read with <see cref="ReadField.ItemContainer"/> = true.
public interface IItemLookup
{
    /// The container's item, matched on the selector's name, else its testId, whether or not it is in
    /// the tree now. Does not scroll or change the UI. Null: no such item.
    NodeId? Find(NodeId container, Selector item, Budget b);

    /// Brings a found item into the tree and into view (VirtualizedItem.Realize, then
    /// ScrollItem.ScrollIntoView). Changes what the list shows: only actions call it.
    void Realize(NodeId item, Budget b);

    /// How many items the container has, realized or not; null when the container does not say.
    int? Count(NodeId container, Budget b);
}

/// The subtree a read returned.
public sealed record ReadResult(RawNode Root)
{
    /// The adapter stopped at <see cref="ReadSpec.MaxNodes"/>.
    public bool Truncated { get; init; }
}

/// A semantic action.
public abstract record SemanticOp
{
    /// The element's primary action: Invoke, else Toggle, else SelectionItem.Select, else
    /// ExpandCollapse (Windows); AXPress and friends (macOS). The route taken is reported back.
    public static SemanticOp Activate { get; } = new ActivateOp();

    public static SemanticOp SetValue(string value) => new SetValueOp(value);
}

public sealed record ActivateOp : SemanticOp;

public sealed record SetValueOp(string Value) : SemanticOp;

/// Captures an app's window.
public interface ICapture
{
    /// The app's frontmost window, captured without bringing it forward.
    Png Window(int pid, Budget b);
}

/// The pointer, for elements without a semantic route or whose route does nothing (probe Algo,
/// condition 1). The engine decides where to click and whether it may: the adapter only answers what
/// is at a point and moves the pointer. Coordinates are in <see cref="Conventions.Units"/>, like bounds.
public interface IPointerInput
{
    /// What receives a click at (x, y) now, seen from `target`: the target itself, something inside
    /// it, or something else (another window, an overlay), described for the error message.
    Hit HitTest(NodeId target, int x, int y, Budget b);

    /// Brings the target's windows to the top of the z-order, without activating them.
    void Raise(NodeId target, Budget b);

    /// A left click at (x, y): move, press, release. Pacing between the steps is the adapter's.
    void Click(int x, int y, Budget b);
}

public enum HitKind
{
    /// The point is on the target.
    Target,

    /// The point is on a descendant of the target (a button's text block).
    Inside,

    /// Something else is on top at the point.
    Other,

    /// Nothing answers at the point (off every screen).
    Nothing,
}

/// The answer of a hit test. `What` describes the element on top when it is not the target.
public sealed record Hit(HitKind Kind, string? What = null)
{
    public bool OnTarget => Kind is HitKind.Target or HitKind.Inside;
}

/// What <see cref="IPlatform.Probe"/> reads.
public enum ProbeQuery
{
    /// The names of the selected items (UIA Selection, AXSelectedChildren): a combobox's option.
    SelectedItems,

    /// The element's text content (UIA TextPattern document range, AXValue of a text area), apart
    /// from its accessible name.
    Text,
}

/// The values a probe read, in the element's order.
public sealed record Observed(IReadOnlyList<string> Values)
{
    public static Observed None { get; } = new([]);
}
