using System.Runtime.InteropServices;
using System.Text;
using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS;

/// A process this adapter started (rule 18). macOS has no process handles, so a kqueue watching the
/// pid for NOTE_EXIT stands in for one: it is registered while the process runs and fires when that
/// process ends, so a later process that reuses the pid is never taken for it.
internal sealed class MacLaunched(int pid, DateTimeOffset startedAt, SafeKqueue exit, bool child, bool ownGroup) : LaunchedProcess
{
    public override int Pid { get; } = pid;
    public override DateTimeOffset StartedAt { get; } = startedAt;

    public SafeKqueue Exit { get; } = exit;

    /// Spawned by the driver itself (a plain executable): the driver reaps it.
    public bool Child { get; } = child;

    /// Leads a process group of its own, so the group can be signalled (fact mac.process.ls-own-group).
    public bool OwnGroup { get; } = ownGroup;

    public bool Exited { get; set; }
}

/// Processes of the apps under test on macOS (rule 18). An app bundle (`.app`) starts through
/// LaunchServices with `open -n -a` (fact mac.process.open-a): a new instance even when one is open,
/// leading a process group of its own; the driver finds it as the one new process running the bundle's
/// executable. A plain executable is spawned by the driver into a new process group. Close is SIGTERM
/// to the process; kill is SIGKILL to its group. Both check the kqueue first, never a bare pid.
public sealed unsafe class MacProcesses : IProcesses
{
    private const string Open = "/usr/bin/open";

    public LaunchedProcess Start(string path, IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(args);
        var full = Path.GetFullPath(path).TrimEnd('/');
        if (full.EndsWith(".app", StringComparison.OrdinalIgnoreCase) && Directory.Exists(full)) return OpenBundle(full, args);
        if (File.Exists(full)) return SpawnExecutable(full, args);
        throw new PlatformException(PlatformFailure.AppNotFound, $"no such app or file: {path}");
    }

    public bool IsRunning(LaunchedProcess process)
    {
        var p = Own(process);
        if (p.Exited) return false;
        if (p.Child)
        {
            // Reap our own child: until then its pid cannot be reused, and a zombie answers kill(0).
            var r = Libc.waitpid(p.Pid, out _, Libc.WNOHANG);
            if (r == p.Pid || (r == -1 && Marshal.GetLastPInvokeError() == Libc.ECHILD)) return !(p.Exited = true);
        }
        Libc.KEvent ev;
        var zero = new Libc.TimeSpec();
        var n = Libc.kevent((int)p.Exit.DangerousGetHandle(), null, 0, &ev, 1, &zero);
        if (n > 0 && ev.Filter == Libc.EVFILT_PROC && (ev.FFlags & Libc.NOTE_EXIT) != 0) p.Exited = true;
        return !p.Exited;
    }

    public bool IsRunning(int pid) => Libc.kill(pid, 0) == 0 || Marshal.GetLastPInvokeError() == Libc.EPERM;

    /// SIGTERM: AppKit apps end at once unless they handle it (they get no chance to ask about unsaved
    /// documents). Only a process that is still the one launched (kqueue) gets it.
    public void RequestClose(LaunchedProcess process)
    {
        if (IsRunning(process)) _ = Libc.kill(process.Pid, Libc.SIGTERM);
    }

    /// SIGKILL to the app's process group (the app and the helpers it started), or to the app alone
    /// when it does not lead a group.
    public void Kill(LaunchedProcess process)
    {
        var p = Own(process);
        if (!IsRunning(p)) return;
        _ = Libc.kill(p.OwnGroup ? -p.Pid : p.Pid, Libc.SIGKILL);
        if (p.Child) _ = Libc.waitpid(p.Pid, out _, 0); // SIGKILL cannot be caught: this returns at once
    }

    public string Name(int pid)
    {
        var path = Libc.PidPath(pid) ?? throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");
        return Path.GetFileName(path);
    }

    public SelfStats Self()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        var fds = Libc.proc_pidinfo(Environment.ProcessId, Libc.PROC_PIDLISTFDS, 0, null, 0);
        return new SelfStats(me.WorkingSet64, fds > 0 ? fds / Libc.ProcFdInfoSize : null);
    }

    // --- app bundles through LaunchServices -------------------------------------------------------

    private static MacLaunched OpenBundle(string bundle, IReadOnlyList<string> args)
    {
        var executables = bundle + "/Contents/MacOS/";
        var before = Running(executables);
        var argv = new List<string> { Open, "-n", "-a", bundle };
        if (args.Count > 0)
        {
            argv.Add("--args");
            argv.AddRange(args);
        }
        var (pid, error) = Spawn(Open, argv, ownGroup: false, captureStderr: true);
        var status = WaitForExit(pid);
        var message = error is null ? "" : ReadAll(error.Value).Trim();
        if (status != 0)
        {
            throw new PlatformException(PlatformFailure.Other, $"open -n -a {bundle} failed ({status}): {message}",
                "the bundle must be a runnable app; LaunchServices also needs a GUI login session (fact mac.process.launch-gui-context)");
        }

        // `open` returns once LaunchServices has created the process (fact mac.process.ls-own-group).
        var started = Running(executables).Except(before).ToList();
        if (started.Count != 1)
        {
            throw new PlatformException(PlatformFailure.Other,
                started.Count == 0
                    ? $"open -n -a {bundle} succeeded, but no new process runs from {executables}"
                    : $"{started.Count} new processes run from {executables} (pids {string.Join(", ", started)}); cannot tell which one this launch started",
                "launch from a GUI login session (fact mac.process.launch-gui-context)");
        }
        return Watch(started[0], child: false);
    }

    /// Pids whose executable lies in `directory`.
    private static HashSet<int> Running(string directory) =>
        Libc.AllPids().Where(pid => Libc.PidPath(pid)?.StartsWith(directory, StringComparison.Ordinal) == true).ToHashSet();

    // --- plain executables ------------------------------------------------------------------------

    private static MacLaunched SpawnExecutable(string path, IReadOnlyList<string> args)
    {
        var (pid, _) = Spawn(path, [path, .. args], ownGroup: true, captureStderr: false);
        return Watch(pid, child: true);
    }

    private static MacLaunched Watch(int pid, bool child)
    {
        var kq = Libc.kqueue();
        if (kq < 0) throw Failure("kqueue");
        var exit = new SafeKqueue(kq);
        var change = new Libc.KEvent { Ident = (nuint)pid, Filter = Libc.EVFILT_PROC, Flags = Libc.EV_ADD, FFlags = Libc.NOTE_EXIT };
        var zero = new Libc.TimeSpec();
        var registered = Libc.kevent(kq, &change, 1, null, 0, &zero) == 0;
        var started = Libc.StartTime(pid);
        var launched = new MacLaunched(pid, started ?? DateTimeOffset.UtcNow, exit, child, Libc.getpgid(pid) == pid);
        if (!registered || started is null) launched.Exited = true; // it ended already: nothing of the user's can be taken for it
        return launched;
    }

    /// posix_spawn with stdin and stdout on /dev/null (the driver's carry the protocol), stderr the
    /// driver's own or a pipe, and no other descriptor of the driver.
    private static (int Pid, int? Stderr) Spawn(string path, List<string> argv, bool ownGroup, bool captureStderr)
    {
        nint attributes = 0, actions = 0;
        var pipeFds = stackalloc int[2];
        int? readEnd = null;
        var strings = new List<nint>();
        try
        {
            if (captureStderr)
            {
                if (Libc.pipe(pipeFds) != 0) throw Failure("pipe");
                readEnd = pipeFds[0];
            }
            Check(Libc.posix_spawnattr_init(&attributes), "posix_spawnattr_init");
            var flags = Libc.POSIX_SPAWN_CLOEXEC_DEFAULT;
            if (ownGroup) flags |= Libc.POSIX_SPAWN_SETPGROUP;
            Check(Libc.posix_spawnattr_setflags(&attributes, flags), "posix_spawnattr_setflags");
            if (ownGroup) Check(Libc.posix_spawnattr_setpgroup(&attributes, 0), "posix_spawnattr_setpgroup");

            Check(Libc.posix_spawn_file_actions_init(&actions), "posix_spawn_file_actions_init");
            var devNull = Utf8("/dev/null", strings);
            Check(Libc.posix_spawn_file_actions_addopen(&actions, 0, devNull, Libc.O_RDONLY, 0), "addopen stdin");
            Check(Libc.posix_spawn_file_actions_addopen(&actions, 1, devNull, Libc.O_WRONLY, 0), "addopen stdout");
            Check(captureStderr
                ? Libc.posix_spawn_file_actions_adddup2(&actions, pipeFds[1], 2)
                : Libc.posix_spawn_file_actions_addinherit_np(&actions, 2), "stderr");

            var args = stackalloc byte*[argv.Count + 1];
            for (var i = 0; i < argv.Count; i++) args[i] = Utf8(argv[i], strings);
            args[argv.Count] = null;
            var rc = Libc.posix_spawn(out var pid, Utf8(path, strings), &actions, &attributes, args, *Libc._NSGetEnviron());
            if (rc != 0)
            {
                throw new PlatformException(rc is 2 ? PlatformFailure.AppNotFound : PlatformFailure.Other,
                    $"could not start {path}: {new System.ComponentModel.Win32Exception(rc).Message} ({rc})",
                    rc is 1 or 13 ? "apps on the system volume start only through LaunchServices: pass the .app bundle (fact mac.process.open-a)" : null);
            }
            return (pid, readEnd);
        }
        catch
        {
            if (readEnd is { } r) _ = Libc.close(r);
            readEnd = null;
            throw;
        }
        finally
        {
            if (captureStderr) _ = Libc.close(pipeFds[1]);
            if (attributes != 0) _ = Libc.posix_spawnattr_destroy(&attributes);
            if (actions != 0) _ = Libc.posix_spawn_file_actions_destroy(&actions);
            foreach (var s in strings) Marshal.FreeHGlobal(s);
        }
    }

    private static byte* Utf8(string s, List<nint> owned)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        var p = Marshal.AllocHGlobal(bytes.Length + 1);
        owned.Add(p);
        Marshal.Copy(bytes, 0, p, bytes.Length);
        ((byte*)p)[bytes.Length] = 0;
        return (byte*)p;
    }

    /// The exit status of a child the driver spawned for itself (`open`), which ends on its own.
    private static int WaitForExit(int pid)
    {
        while (true)
        {
            if (Libc.waitpid(pid, out var status, 0) == pid) return (status & 0x7F) == 0 ? (status >> 8) & 0xFF : 128 + (status & 0x7F);
            if (Marshal.GetLastPInvokeError() != Libc.EINTR) throw Failure("waitpid");
        }
    }

    private static string ReadAll(int fd)
    {
        try
        {
            var output = new List<byte>();
            var buffer = stackalloc byte[4096];
            nint n;
            while ((n = Libc.read(fd, buffer, 4096)) > 0) output.AddRange(new ReadOnlySpan<byte>(buffer, (int)n));
            return Encoding.UTF8.GetString(output.ToArray());
        }
        finally
        {
            _ = Libc.close(fd);
        }
    }

    private static MacLaunched Own(LaunchedProcess process) =>
        process as MacLaunched ?? throw new ArgumentException("not a process this adapter started", nameof(process));

    private static void Check(int rc, string call)
    {
        if (rc != 0) throw new PlatformException(PlatformFailure.Other, $"{call} failed ({rc})");
    }

    private static PlatformException Failure(string call) =>
        new(PlatformFailure.Other, $"{call} failed: errno {Marshal.GetLastPInvokeError()}");
}
