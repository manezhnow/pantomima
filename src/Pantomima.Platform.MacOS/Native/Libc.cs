using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Pantomima.Platform.MacOS.Native;

// Processes (rule 18): posix_spawn into a process group of its own, kqueue EVFILT_PROC as the
// "handle" that a reused pid cannot fool, libproc for paths and start times.
internal static unsafe partial class Libc
{
    private const string Lib = "libc";

    internal const int SIGKILL = 9;
    internal const int SIGTERM = 15;
    internal const int WNOHANG = 1;
    internal const int EPERM = 1;
    internal const int ECHILD = 10;
    internal const int EINTR = 4;

    internal const short POSIX_SPAWN_SETPGROUP = 0x0002;
    internal const short POSIX_SPAWN_CLOEXEC_DEFAULT = 0x4000;

    internal const int O_RDONLY = 0;
    internal const int O_WRONLY = 1;

    [LibraryImport(Lib, SetLastError = true)]
    internal static partial int posix_spawn(out int pid, byte* path, nint* fileActions, nint* attributes, byte** argv, byte** envp);

    [LibraryImport(Lib)]
    internal static partial int posix_spawnattr_init(nint* attributes);

    [LibraryImport(Lib)]
    internal static partial int posix_spawnattr_destroy(nint* attributes);

    [LibraryImport(Lib)]
    internal static partial int posix_spawnattr_setflags(nint* attributes, short flags);

    [LibraryImport(Lib)]
    internal static partial int posix_spawnattr_setpgroup(nint* attributes, int pgroup);

    [LibraryImport(Lib)]
    internal static partial int posix_spawn_file_actions_init(nint* actions);

    [LibraryImport(Lib)]
    internal static partial int posix_spawn_file_actions_destroy(nint* actions);

    [LibraryImport(Lib)]
    internal static partial int posix_spawn_file_actions_addopen(nint* actions, int fd, byte* path, int flags, ushort mode);

    [LibraryImport(Lib)]
    internal static partial int posix_spawn_file_actions_adddup2(nint* actions, int fd, int newFd);

    [LibraryImport(Lib)]
    internal static partial int posix_spawn_file_actions_addinherit_np(nint* actions, int fd);

    [LibraryImport(Lib)]
    internal static partial byte*** _NSGetEnviron();

    [LibraryImport(Lib, SetLastError = true)]
    internal static partial int waitpid(int pid, out int status, int options);

    [LibraryImport(Lib, SetLastError = true)]
    internal static partial int kill(int pid, int signal);

    [LibraryImport(Lib, SetLastError = true)]
    internal static partial int getpgid(int pid);

    [LibraryImport(Lib, SetLastError = true)]
    internal static partial int pipe(int* fds);

    [LibraryImport(Lib, SetLastError = true)]
    internal static partial nint read(int fd, byte* buffer, nint count);

    [LibraryImport(Lib)]
    internal static partial int close(int fd);

    // --- kqueue ---------------------------------------------------------------------------------------

    internal const short EVFILT_PROC = -5;
    internal const ushort EV_ADD = 0x0001;
    internal const ushort EV_ERROR = 0x4000;
    internal const uint NOTE_EXIT = 0x8000_0000;

    [StructLayout(LayoutKind.Sequential)]
    internal struct KEvent
    {
        public nuint Ident;
        public short Filter;
        public ushort Flags;
        public uint FFlags;
        public nint Data;
        public nint UData;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TimeSpec
    {
        public long Seconds;
        public long Nanoseconds;
    }

    [LibraryImport(Lib, SetLastError = true)]
    internal static partial int kqueue();

    [LibraryImport(Lib, SetLastError = true)]
    internal static partial int kevent(int kq, KEvent* changes, int changeCount, KEvent* events, int eventCount, TimeSpec* timeout);

    // --- libproc --------------------------------------------------------------------------------------

    internal const int PROC_ALL_PIDS = 1;
    internal const int PROC_PIDLISTFDS = 1;
    internal const int PROC_PIDTBSDINFO = 3;
    internal const int PROC_PIDPATHINFO_MAXSIZE = 4096;
    internal const int ProcFdInfoSize = 8; // struct proc_fdinfo

    /// struct proc_bsdinfo (sys/proc_info.h), 136 bytes.
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcBsdInfo
    {
        public uint Flags, Status, XStatus, Pid, PPid, Uid, Gid, RUid, RGid, SvUid, SvGid, Rfu1;
        public fixed byte Comm[16];
        public fixed byte Name[32];
        public uint NFiles, PGid, PJobC, ETDev, ETPGid;
        public int Nice;
        public ulong StartSeconds, StartMicroseconds;
    }

    [LibraryImport(Lib)]
    internal static partial int proc_listpids(int type, uint typeInfo, int* buffer, int bufferSize);

    [LibraryImport(Lib)]
    internal static partial int proc_pidpath(int pid, byte* buffer, uint bufferSize);

    [LibraryImport(Lib)]
    internal static partial int proc_pidinfo(int pid, int flavor, ulong arg, void* buffer, int bufferSize);

    /// The executable of a process, or null when it is gone or not ours to read.
    internal static string? PidPath(int pid)
    {
        var buffer = stackalloc byte[PROC_PIDPATHINFO_MAXSIZE];
        var n = proc_pidpath(pid, buffer, PROC_PIDPATHINFO_MAXSIZE);
        return n > 0 ? System.Text.Encoding.UTF8.GetString(buffer, n) : null;
    }

    /// When the process started, or null when it is gone.
    internal static DateTimeOffset? StartTime(int pid)
    {
        ProcBsdInfo info;
        if (proc_pidinfo(pid, PROC_PIDTBSDINFO, 0, &info, sizeof(ProcBsdInfo)) != sizeof(ProcBsdInfo)) return null;
        return DateTimeOffset.FromUnixTimeSeconds((long)info.StartSeconds).AddTicks((long)info.StartMicroseconds * 10);
    }

    /// Every pid on the system now.
    internal static int[] AllPids()
    {
        var count = proc_listpids(PROC_ALL_PIDS, 0, null, 0) / sizeof(int);
        var pids = new int[count + 64];
        fixed (int* p = pids)
        {
            var n = proc_listpids(PROC_ALL_PIDS, 0, p, pids.Length * sizeof(int)) / sizeof(int);
            return pids.AsSpan(0, n).ToArray().Where(x => x > 0).ToArray();
        }
    }
}

/// A kqueue descriptor, closed with close(2).
internal sealed class SafeKqueue : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeKqueue(int fd)
        : base(ownsHandle: true) => SetHandle(fd);

    protected override bool ReleaseHandle() => Libc.close((int)handle) == 0;
}
