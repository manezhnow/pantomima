namespace Pantomima.Ports;

/// The platform port: everything the engine needs from an OS accessibility API, and nothing that
/// waits. Every call does one bounded piece of work and returns; the engine owns all waiting.
/// `budget` is the time left until the caller's deadline: adapters set their IPC timeouts (UIA
/// connection/transaction timeout, AX messaging timeout) from it.
///
/// Failures are <see cref="PlatformException"/>s whose <see cref="PlatformFailure"/> tells the
/// engine whether to retry (Busy, Gone) or give up.
public interface IPlatform
{
    /// "windows" or "macos".
    string Name { get; }

    /// Wire methods that work on this platform.
    IReadOnlyList<string> Capabilities { get; }

    /// Starts the app as a child process and returns its pid. Does not wait for a window.
    int Start(string path, IReadOnlyList<string> args);

    bool IsRunning(int pid);

    /// True when the process shows at least one top-level window (Windows: visible; macOS: AX
    /// reports one).
    bool HasWindow(int pid, TimeSpan budget);

    /// Asks the app to close (Windows: WM_CLOSE to its top-level windows; macOS: SIGTERM).
    void RequestClose(int pid);

    /// Ends the process now.
    void Kill(int pid);

    /// Reads every top-level window of the app, with the fields of `spec`, in as few OS calls as the
    /// platform allows.
    RawTree ReadTree(int pid, ReadSpec spec, TimeSpan budget);

    /// Re-reads one element (for proofs).
    RawNode ReadNode(NodeId node, ReadSpec spec, TimeSpan budget);

    /// Clicks through the first semantic route the element offers.
    Delivered Click(NodeId node, TimeSpan budget);

    /// Sets the element's value through its value route.
    Delivered Fill(NodeId node, string value, TimeSpan budget);

    /// The app's frontmost window, captured without bringing it forward.
    Png Screenshot(int pid, TimeSpan budget);

    ForegroundInfo Foreground();

    SelfStats Stats();
}
