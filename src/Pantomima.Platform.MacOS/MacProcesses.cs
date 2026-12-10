using System.Collections;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Pantomima.Ports;

namespace Pantomima.Platform.MacOS;

/// A child process this adapter spawned. Until the adapter reaps it (waitpid), its pid cannot be
/// reused, so the pid names this process alone (rule 18).
internal sealed class MacLaunched(int pid, DateTimeOffset startedAt) : LaunchedProcess
{
    public override int Pid { get; } = pid;
    public override DateTimeOffset StartedAt { get; } = startedAt;
    public bool Reaped { get; set; }
}

/// Processes of the apps under test on macOS, in the minimal form the AX adapter's contract suite needs:
/// posix_spawn of a bundle's executable as the driver's child (its stdin and stdout on /dev/null, so it
/// cannot write into the protocol), SIGTERM to close, SIGKILL to kill. The thread "macOS input and
/// processes" replaces this file with the full adapter: LaunchServices (`open -n -a`, fact
/// mac.process.open-a), a process group per launch and closing on driver exit (rule 18).
public sealed unsafe partial class MacProcesses : IProcesses
{
    public LaunchedProcess Start(string path, IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(args);
        var exe = Executable(path);
        var strings = new List<IntPtr>();
        IntPtr Utf8(string s)
        {
            var p = Marshal.StringToCoTaskMemUTF8(s);
            strings.Add(p);
            return p;
        }
        var actions = IntPtr.Zero;
        try
        {
            var argv = new[] { exe }.Concat(args).Select(Utf8).Append(IntPtr.Zero).ToArray();
            var envp = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
                .Select(e => Utf8($"{e.Key}={e.Value}")).Append(IntPtr.Zero).ToArray();
            Check(posix_spawn_file_actions_init(&actions), "posix_spawn_file_actions_init");
            Check(posix_spawn_file_actions_addopen(&actions, 0, "/dev/null", O_RDONLY, 0), "posix_spawn_file_actions_addopen");
            Check(posix_spawn_file_actions_addopen(&actions, 1, "/dev/null", O_WRONLY, 0), "posix_spawn_file_actions_addopen");
            int pid;
            int rc;
            fixed (IntPtr* a = argv)
            fixed (IntPtr* e = envp)
                rc = posix_spawn(&pid, exe, &actions, null, a, e);
            if (rc != 0) throw new PlatformException(PlatformFailure.Other, $"could not start {exe}: posix_spawn errno {rc}");
            return new MacLaunched(pid, DateTimeOffset.UtcNow);
        }
        finally
        {
            if (actions != IntPtr.Zero) _ = posix_spawn_file_actions_destroy(&actions);
            foreach (var p in strings) Marshal.FreeCoTaskMem(p);
        }
    }

    private static void Check(int rc, string what)
    {
        if (rc != 0) throw new PlatformException(PlatformFailure.Other, $"{what} failed: errno {rc}");
    }

    /// `X.app` runs `X.app/Contents/MacOS/X` (or the only file there); anything else runs as given.
    private static string Executable(string path)
    {
        var trimmed = path.TrimEnd('/');
        if (Directory.Exists(trimmed) && trimmed.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
        {
            var macos = Path.Combine(trimmed, "Contents", "MacOS");
            var named = Path.Combine(macos, Path.GetFileNameWithoutExtension(trimmed));
            if (File.Exists(named)) return Path.GetFullPath(named);
            var any = Directory.Exists(macos) ? Directory.EnumerateFiles(macos).FirstOrDefault() : null;
            return any ?? throw new PlatformException(PlatformFailure.AppNotFound, $"{path} has no executable in Contents/MacOS");
        }
        if (File.Exists(path)) return Path.GetFullPath(path);
        throw new PlatformException(PlatformFailure.AppNotFound, $"no such app: {path}");
    }

    private static MacLaunched Own(LaunchedProcess p) =>
        p as MacLaunched ?? throw new PlatformException(PlatformFailure.Other, $"{p} was not launched by this adapter");

    /// waitpid without waiting: reaps the child once it has exited.
    public bool IsRunning(LaunchedProcess process)
    {
        var own = Own(process);
        if (own.Reaped) return false;
        int status;
        var r = waitpid(own.Pid, &status, WNOHANG);
        if (r == 0) return true;
        own.Reaped = true;
        return false;
    }

    public bool IsRunning(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public string Name(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch (ArgumentException)
        {
            throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");
        }
    }

    public void RequestClose(LaunchedProcess process) => Signal(Own(process), SIGTERM);

    public void Kill(LaunchedProcess process) => Signal(Own(process), SIGKILL);

    /// Only an unreaped child is signalled: its pid is still ours.
    private void Signal(MacLaunched own, int signal)
    {
        if (!IsRunning(own)) return;
        if (kill(own.Pid, signal) != 0 && Marshal.GetLastPInvokeError() != ESRCH)
            throw new PlatformException(PlatformFailure.Other, $"signal {signal} to {own.Pid} failed: errno {Marshal.GetLastPInvokeError()}");
    }

    public SelfStats Self() => new(Environment.WorkingSet, null);

    private const int SIGKILL = 9;
    private const int SIGTERM = 15;
    private const int ESRCH = 3;
    private const int WNOHANG = 1;
    private const int O_RDONLY = 0;
    private const int O_WRONLY = 1;

    [LibraryImport("libc", SetLastError = true)]
    private static partial int kill(int pid, int signal);

    [LibraryImport("libc")]
    private static partial int waitpid(int pid, int* status, int options);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int posix_spawn(int* pid, string path, IntPtr* fileActions, IntPtr* attributes, IntPtr* argv, IntPtr* envp);

    [LibraryImport("libc")]
    private static partial int posix_spawn_file_actions_init(IntPtr* actions);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int posix_spawn_file_actions_addopen(IntPtr* actions, int fd, string path, int flags, int mode);

    [LibraryImport("libc")]
    private static partial int posix_spawn_file_actions_destroy(IntPtr* actions);
}
