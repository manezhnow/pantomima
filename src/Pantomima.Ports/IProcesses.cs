namespace Pantomima.Ports;

/// Processes of the apps under test: start, watch, close, kill. Separate from <see cref="IPlatform"/>
/// because it is not accessibility: it owns what the engine launched (rule 18).
///
/// Rule 18: the adapter remembers every process it started and recognises it by its handle and start
/// time (<see cref="LaunchedProcess"/>), never by name or bare pid, so a reused pid or a copy the user
/// opened is never closed. Closing and killing take only a <see cref="LaunchedProcess"/>: an attached
/// app (a bare pid) cannot be closed through this port at all.
public interface IProcesses
{
    /// Starts the executable as a new process this driver owns (Windows: in the driver's job object,
    /// so it dies with the driver). Does not wait for a window and never hands back a process that
    /// was already running.
    LaunchedProcess Start(string path, IReadOnlyList<string> args);

    /// Whether this launched process is still running (by its handle, not by its pid).
    bool IsRunning(LaunchedProcess process);

    /// Whether some process has this pid now (attached apps, which the driver does not own).
    bool IsRunning(int pid);

    /// The process's name, for the root of a snapshot.
    string Name(int pid);

    /// Asks the app to close (Windows: WM_CLOSE to its top-level windows; macOS: SIGTERM).
    void RequestClose(LaunchedProcess process);

    /// Ends the process now.
    void Kill(LaunchedProcess process);

    /// The driver process's own resources.
    SelfStats Self();

    // Optional capabilities: null means "unsupported", in hello.capabilities and at once on a call,
    // before any waiting (rule 7).

    /// Packaged apps started by their Application User Model ID (Windows: IApplicationActivationManager).
    IPackagedApps? Packaged => null;
}

/// A process this driver started, as the adapter that started it knows it: its pid and start time,
/// and (in the adapter's subclass) the open process handle. Opaque to the engine apart from
/// <see cref="Pid"/>, which it reports and uses to find windows.
public abstract class LaunchedProcess
{
    public abstract int Pid { get; }

    /// When the OS created the process. With the pid, it names one process for good: a later process
    /// with the same pid has a later start time.
    public abstract DateTimeOffset StartedAt { get; }

    public override string ToString() => $"pid {Pid} started {StartedAt:O}";
}

/// Starts packaged apps (MSIX, Store) by their Application User Model ID.
public interface IPackagedApps
{
    /// Activates the app and returns its new process. Activation hands back the running instance when
    /// the app is single-instance and already open: that is the user's app, not ours, so the adapter
    /// fails with <see cref="PlatformFailure.AlreadyRunning"/> instead of returning it (rule 18).
    /// An unknown id is <see cref="PlatformFailure.AppNotFound"/>.
    LaunchedProcess Activate(string appUserModelId, IReadOnlyList<string> args);
}
