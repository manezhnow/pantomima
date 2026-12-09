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

    /// Drops caches and native handles of reads older than `olderThan`; the engine decides when.
    void Release(Epoch olderThan);

    /// The foreground window and the cursor (`system.foreground`, rule 22).
    ForegroundInfo Foreground();

    // Optional capabilities: null means "unsupported", in hello.capabilities and at once on a call,
    // before any waiting (rule 7).

    /// Window capture without raising the window.
    ICapture? Capture => null;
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
