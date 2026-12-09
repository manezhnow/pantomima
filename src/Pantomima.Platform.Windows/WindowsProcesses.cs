using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Pantomima.Ports;
using Pantomima.Platform.Windows.Native;

namespace Pantomima.Platform.Windows;

/// A process this adapter started: its handle (so the pid cannot be reused under it), its start time
/// and its job object. Fact win.process.job-object.
internal sealed class WindowsLaunched(SafeProcessHandle process, SafeKernelHandle? job, int pid, DateTimeOffset startedAt) : LaunchedProcess
{
    public SafeProcessHandle Process { get; } = process;

    /// The app's own job, with kill-on-close: the app and every process it starts die with the job's
    /// last handle, so with the driver too, however the driver ends. Null when a packaged app could
    /// not be put in a job.
    public SafeKernelHandle? Job { get; } = job;

    public override int Pid { get; } = pid;
    public override DateTimeOffset StartedAt { get; } = startedAt;
}

/// Processes of the apps under test on Windows (rule 18). Each launched app gets its own job object
/// with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE, and is in it before its first instruction (created
/// suspended). Close and kill go through the handle and the job, never through a pid or a name.
public sealed class WindowsProcesses : IProcesses, IPackagedApps
{
    public IPackagedApps? Packaged => this;

    public LaunchedProcess Start(string path, IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!File.Exists(path)) throw new PlatformException(PlatformFailure.AppNotFound, $"no such file: {path}");
        var full = Path.GetFullPath(path);
        var job = NewJob();
        try
        {
            return CreateInJob(full, CommandLine(full, args), Path.GetDirectoryName(full)!, job);
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    public bool IsRunning(LaunchedProcess process) =>
        !Own(process).Process.IsClosed && Kernel32.WaitForSingleObject(Own(process).Process, 0) == Kernel32.WAIT_TIMEOUT;

    public bool IsRunning(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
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
        catch (System.ComponentModel.Win32Exception)
        {
            return true; // exists, but we may not query it
        }
    }

    /// WM_CLOSE to the app's top-level windows (fact win.window.wm-close), Store frames included.
    public void RequestClose(LaunchedProcess process)
    {
        foreach (var hwnd in TopLevel.VisibleUnownedWindows(Own(process).Pid)) User32.PostMessageW(hwnd, User32.WM_CLOSE, 0, 0);
    }

    /// Ends the app's job (the app and what it started), or the app alone when it has no job.
    public void Kill(LaunchedProcess process)
    {
        var p = Own(process);
        if (p.Job is { IsClosed: false } job && Kernel32.TerminateJobObject(job, 1)) return;
        _ = Kernel32.TerminateProcess(p.Process, 1); // fails only when it already exited
    }

    public string Name(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch (ArgumentException)
        {
            throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");
        }
    }

    public SelfStats Self()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        return new SelfStats(me.WorkingSet64, me.HandleCount);
    }

    // --- packaged apps (fact win.store.launch-stub) -----------------------------------------------

    [HandlesComFailures("ActivateApplication is PreserveSig: its HRESULT is checked, not thrown")]
    public LaunchedProcess Activate(string appUserModelId, IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _ = Ole32.CoInitializeEx(0, Ole32.COINIT_MULTITHREADED);
        var manager = CreateActivationManager();
        Kernel32.GetSystemTimeAsFileTime(out var before);
        var arguments = args.Count == 0 ? null : CommandLine(null, args);
        // AO_NONE: with AO_NOERRORUI, Calculator 11.2607 on Windows 11 26200 fails with 0x80040904
        // although it starts (fact win.store.launch-stub); an unknown AUMID shows no dialog either way.
        var hr = manager.ActivateApplication(appUserModelId, arguments, Activation.AO_NONE, out var pid);
        if (hr < 0) throw ActivationFailure(appUserModelId, hr);

        const uint access = Kernel32.PROCESS_TERMINATE | Kernel32.PROCESS_SET_QUOTA | Kernel32.PROCESS_QUERY_LIMITED_INFORMATION | Kernel32.SYNCHRONIZE;
        var raw = Kernel32.OpenProcess(access, false, pid);
        if (raw == 0) raw = Kernel32.OpenProcess(Kernel32.PROCESS_TERMINATE | Kernel32.PROCESS_QUERY_LIMITED_INFORMATION | Kernel32.SYNCHRONIZE, false, pid);
        if (raw == 0)
        {
            throw new PlatformException(PlatformFailure.PermissionDenied,
                $"{appUserModelId} started as pid {pid}, but the driver may not open it (error {Marshal.GetLastPInvokeError()})");
        }
        var process = new SafeProcessHandle(raw, ownsHandle: true);
        var started = StartTime(process);
        // Single-instance apps hand back their running copy: the user's app, never ours (rule 18).
        if (started.ToFileTime() < before)
        {
            process.Dispose();
            throw new PlatformException(PlatformFailure.AlreadyRunning,
                $"{appUserModelId} is already running (pid {pid}, started {started:O}, before this launch)");
        }
        // Store apps may already be in a job of their own; nested jobs work since Windows 8, and if
        // the OS still refuses, the app is owned by its handle alone and killed with TerminateProcess.
        var job = NewJob();
        if (!Kernel32.AssignProcessToJobObject(job, process))
        {
            job.Dispose();
            job = null;
        }
        return new WindowsLaunched(process, job, (int)pid, started);
    }

    private static IApplicationActivationManager CreateActivationManager()
    {
        var iid = typeof(IApplicationActivationManager).GUID;
        var hr = Ole32.CoCreateInstance(Activation.CLSID_ApplicationActivationManager, 0, Activation.CLSCTX_INPROC_SERVER_OR_LOCAL, iid, out var p);
        if (hr < 0 || p == 0)
            throw new PlatformException(PlatformFailure.Unsupported, $"no application activation manager on this Windows (0x{hr:X8})");
        return Ole32.Wrap<IApplicationActivationManager>(p);
    }

    /// HRESULTs of an id that names no installed packaged app.
    private static readonly int[] NotInstalled =
    [
        unchecked((int)0x80070002), // ERROR_FILE_NOT_FOUND
        unchecked((int)0x80070003), // ERROR_PATH_NOT_FOUND
        unchecked((int)0x80070490), // ERROR_NOT_FOUND
        unchecked((int)0x80070057), // E_INVALIDARG: not an AUMID
        unchecked((int)0x80270254), // E_APPLICATION_NOT_REGISTERED
        unchecked((int)0x80073CF1), // ERROR_PACKAGE_NOT_FOUND (seen on windows-latest for an unknown package)
    ];

    private static PlatformException ActivationFailure(string aumid, int hr) =>
        NotInstalled.Contains(hr)
            ? new PlatformException(PlatformFailure.AppNotFound, $"no packaged app with AUMID {aumid} (0x{hr:X8})",
                "list installed apps with Get-StartApps in PowerShell; the AUMID is the AppID column")
            : new PlatformException(PlatformFailure.Other, $"could not activate {aumid} (0x{hr:X8})");

    // --- processes in jobs -----------------------------------------------------------------------

    private static WindowsLaunched Own(LaunchedProcess process) =>
        process as WindowsLaunched ?? throw new ArgumentException("not a process this adapter started", nameof(process));

    private static unsafe SafeKernelHandle NewJob()
    {
        var job = new SafeKernelHandle(Kernel32.CreateJobObject(0, null));
        if (job.IsInvalid) throw Win32Failure("CreateJobObject");
        var limits = new Kernel32.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        limits.BasicLimitInformation.LimitFlags = Kernel32.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (!Kernel32.SetInformationJobObject(job, Kernel32.JobObjectExtendedLimitInformation, &limits, (uint)sizeof(Kernel32.JOBOBJECT_EXTENDED_LIMIT_INFORMATION)))
        {
            var e = Win32Failure("SetInformationJobObject");
            job.Dispose();
            throw e;
        }
        return job;
    }

    /// Creates the process suspended, puts it in the job, then lets it run: nothing it starts can
    /// escape the job. The app gets NUL for stdin and stdout (the driver's carry the protocol) and the
    /// driver's stderr; no other handle of the driver is inherited.
    private static unsafe WindowsLaunched CreateInJob(string path, string commandLine, string directory, SafeKernelHandle job)
    {
        var security = new Kernel32.SECURITY_ATTRIBUTES { nLength = (uint)sizeof(Kernel32.SECURITY_ATTRIBUTES), bInheritHandle = 1 };
        var nul = Kernel32.CreateFile("NUL", Kernel32.GENERIC_READ | Kernel32.GENERIC_WRITE, Kernel32.FILE_SHARE_READ | Kernel32.FILE_SHARE_WRITE,
            &security, Kernel32.OPEN_EXISTING, 0, 0);
        if (nul is 0 or -1) throw Win32Failure("CreateFile(NUL)");
        nint err = 0;
        var stderr = Kernel32.GetStdHandle(Kernel32.STD_ERROR_HANDLE);
        if (stderr is not (0 or -1)
            && !Kernel32.DuplicateHandle(Kernel32.GetCurrentProcess(), stderr, Kernel32.GetCurrentProcess(), out err, 0, true, Kernel32.DUPLICATE_SAME_ACCESS))
        {
            err = 0;
        }
        nint attributes = 0;
        try
        {
            var inherit = err != 0 ? stackalloc nint[] { nul, err } : stackalloc nint[] { nul };
            nuint size = 0;
            _ = Kernel32.InitializeProcThreadAttributeList(0, 1, 0, ref size);
            attributes = Marshal.AllocHGlobal((nint)size);
            if (!Kernel32.InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) throw Win32Failure("InitializeProcThreadAttributeList");
            fixed (nint* list = inherit)
            {
                if (!Kernel32.UpdateProcThreadAttribute(attributes, 0, Kernel32.PROC_THREAD_ATTRIBUTE_HANDLE_LIST, list, (nuint)(inherit.Length * sizeof(nint)), 0, 0))
                    throw Win32Failure("UpdateProcThreadAttribute");
            }

            var startup = new Kernel32.STARTUPINFOEXW();
            startup.StartupInfo.cb = (uint)sizeof(Kernel32.STARTUPINFOEXW);
            startup.StartupInfo.dwFlags = Kernel32.STARTF_USESTDHANDLES;
            startup.StartupInfo.hStdInput = nul;
            startup.StartupInfo.hStdOutput = nul;
            startup.StartupInfo.hStdError = err != 0 ? err : nul;
            startup.lpAttributeList = attributes;
            Kernel32.PROCESS_INFORMATION info;
            var cmd = (commandLine + '\0').ToCharArray(); // CreateProcessW may write to it
            fixed (char* app = path)
            fixed (char* line = cmd)
            fixed (char* dir = directory)
            {
                if (!Kernel32.CreateProcess(app, line, 0, 0, true, Kernel32.CREATE_SUSPENDED | Kernel32.EXTENDED_STARTUPINFO_PRESENT, 0, dir, &startup, &info))
                {
                    var code = Marshal.GetLastPInvokeError();
                    throw new PlatformException(code is 2 or 3 ? PlatformFailure.AppNotFound : PlatformFailure.Other,
                        $"could not start {path}: {new System.ComponentModel.Win32Exception(code).Message}");
                }
            }

            var process = new SafeProcessHandle(info.hProcess, ownsHandle: true);
            try
            {
                if (!Kernel32.AssignProcessToJobObject(job, process))
                {
                    var e = Win32Failure("AssignProcessToJobObject");
                    _ = Kernel32.TerminateProcess(process, 1);
                    throw e;
                }
                var started = StartTime(process);
                if (Kernel32.ResumeThread(info.hThread) == uint.MaxValue)
                {
                    var e = Win32Failure("ResumeThread");
                    _ = Kernel32.TerminateJobObject(job, 1);
                    throw e;
                }
                return new WindowsLaunched(process, job, (int)info.dwProcessId, started);
            }
            catch
            {
                process.Dispose();
                throw;
            }
            finally
            {
                Kernel32.CloseHandle(info.hThread);
            }
        }
        finally
        {
            if (attributes != 0)
            {
                Kernel32.DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
            }
            Kernel32.CloseHandle(nul);
            if (err != 0) Kernel32.CloseHandle(err);
        }
    }

    private static DateTimeOffset StartTime(SafeProcessHandle process) =>
        Kernel32.GetProcessTimes(process, out var creation, out _, out _, out _)
            ? DateTimeOffset.FromFileTime(creation)
            : throw Win32Failure("GetProcessTimes");

    private static PlatformException Win32Failure(string call)
    {
        var code = Marshal.GetLastPInvokeError();
        return new PlatformException(PlatformFailure.Other, $"{call} failed: {new System.ComponentModel.Win32Exception(code).Message} ({code})");
    }

    /// The command line of `path` with `args`, quoted the way the MSVC runtime (CommandLineToArgvW)
    /// splits it back; without `path`, the arguments alone (packaged activation).
    internal static string CommandLine(string? path, IReadOnlyList<string> args)
    {
        var sb = new StringBuilder();
        if (path is not null) Quote(sb, path);
        foreach (var a in args)
        {
            if (sb.Length > 0) sb.Append(' ');
            Quote(sb, a);
        }
        return sb.ToString();
    }

    private static void Quote(StringBuilder sb, string arg)
    {
        if (arg.Length > 0 && !arg.Any(c => char.IsWhiteSpace(c) || c == '"'))
        {
            sb.Append(arg);
            return;
        }
        sb.Append('"');
        for (var i = 0; i < arg.Length; i++)
        {
            var backslashes = 0;
            while (i < arg.Length && arg[i] == '\\')
            {
                backslashes++;
                i++;
            }
            if (i == arg.Length)
            {
                sb.Append('\\', backslashes * 2); // before the closing quote
                break;
            }
            if (arg[i] == '"') sb.Append('\\', backslashes * 2 + 1).Append('"');
            else sb.Append('\\', backslashes).Append(arg[i]);
        }
        sb.Append('"');
    }
}
