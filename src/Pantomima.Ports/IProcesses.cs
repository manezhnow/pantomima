namespace Pantomima.Ports;

/// Processes of the apps under test: start, watch, close, kill. Separate from <see cref="IPlatform"/>
/// because it is not accessibility: it owns what the engine launched (rule 18).
public interface IProcesses
{
    /// Starts the app as a child process and returns its pid. Does not wait for a window.
    int Start(string path, IReadOnlyList<string> args);

    bool IsRunning(int pid);

    /// The process's name, for the root of a snapshot.
    string Name(int pid);

    /// Asks the app to close (Windows: WM_CLOSE to its top-level windows; macOS: SIGTERM).
    void RequestClose(int pid);

    /// Ends the process now.
    void Kill(int pid);

    /// The driver process's own resources.
    SelfStats Self();
}
