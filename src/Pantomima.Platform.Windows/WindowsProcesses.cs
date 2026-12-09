using System.Collections.Concurrent;
using System.Diagnostics;
using Pantomima.Ports;
using Pantomima.Platform.Windows.Native;

namespace Pantomima.Platform.Windows;

/// Processes of the apps under test on Windows. Job objects and AUMID launch (rule 18) come in
/// phase 2.
public sealed class WindowsProcesses : IProcesses
{
    private readonly ConcurrentDictionary<int, Process> _children = new();


    public int Start(string path, IReadOnlyList<string> args)
    {
        if (!File.Exists(path)) throw new PlatformException(PlatformFailure.AppNotFound, $"no such file: {path}");
        var psi = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            // The driver's stdin/stdout carry the protocol: the app must not inherit them (anything
            // it printed would corrupt the stream). Its stdout is drained and dropped; stderr is shared.
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(path)),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            var p = Process.Start(psi) ?? throw new PlatformException(PlatformFailure.Other, $"could not start {path}");
            p.OutputDataReceived += static (_, _) => { };
            p.BeginOutputReadLine();
            _children[p.Id] = p;
            return p.Id;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new PlatformException(PlatformFailure.Other, $"could not start {path}: {e.Message}", null, e);
        }
    }

    public bool IsRunning(int pid)
    {
        try
        {
            if (_children.TryGetValue(pid, out var child)) return !child.HasExited;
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
        catch (System.ComponentModel.Win32Exception)
        {
            return true; // exists, but we may not query it
        }
    }

    public void RequestClose(int pid)
    {
        foreach (var hwnd in TopLevel.VisibleUnownedWindows(pid)) User32.PostMessageW(hwnd, User32.WM_CLOSE, 0, 0);
    }

    public void Kill(int pid)
    {
        try
        {
            if (_children.TryRemove(pid, out var child)) child.Kill();
            else
            {
                using var p = Process.GetProcessById(pid);
                p.Kill();
            }
        }
        catch (ArgumentException) { /* gone */ }
        catch (InvalidOperationException) { /* gone */ }
        catch (System.ComponentModel.Win32Exception) { /* exiting */ }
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

    public SelfStats Self()
    {
        using var me = Process.GetCurrentProcess();
        return new SelfStats(me.WorkingSet64, me.HandleCount);
    }
}
