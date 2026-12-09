using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS;

/// The macOS adapter over the Accessibility (AX) API. Never moves the cursor, never activates an
/// app: every action is an AX action or an attribute write. Never waits for an effect.
public sealed class MacPlatform : IPlatform
{
    private readonly AxTreeReader _reader = new();
    private readonly ConcurrentDictionary<int, Process> _children = new();

    public string Name => "macos";

    public IReadOnlyList<string> Capabilities { get; } =
    [
        "hello", "app.launch", "app.attach", "app.close", "snapshot", "locator.count", "locator.click", "locator.fill",
        "locator.expect", "window.screenshot", "system.foreground", "driver.stats",
    ];

    // --- processes -------------------------------------------------------------------------------

    public int Start(string path, IReadOnlyList<string> args)
    {
        string exe;
        if (Directory.Exists(path) && path.TrimEnd('/').EndsWith(".app", StringComparison.OrdinalIgnoreCase)) exe = BundleExecutable(path);
        else if (File.Exists(path)) exe = path;
        else throw new PlatformException(PlatformFailure.AppNotFound, $"no such app: {path}");
        if (!File.Exists(exe)) throw new PlatformException(PlatformFailure.AppNotFound, $"the bundle's executable is missing: {exe}");

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            // The driver's stdin/stdout carry the protocol: the app must not inherit them (anything
            // it printed would corrupt the stream). Its stdout is drained and dropped; stderr is shared.
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            var p = Process.Start(psi) ?? throw new PlatformException(PlatformFailure.Other, $"could not start {exe}");
            p.OutputDataReceived += static (_, _) => { };
            p.BeginOutputReadLine();
            _children[p.Id] = p;
            return p.Id;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new PlatformException(PlatformFailure.Other, $"could not start {exe}: {e.Message}", null, e);
        }
    }

    /// `Contents/MacOS/<CFBundleExecutable>`, through CFBundle (reads binary and XML Info.plist).
    /// Falls back to the bundle's name when Info.plist has no CFBundleExecutable.
    private static string BundleExecutable(string bundlePath)
    {
        using var path = CF.String(Path.GetFullPath(bundlePath));
        using var url = new CFRef(CF.CFURLCreateWithFileSystemPath(IntPtr.Zero, path.DangerousGetHandle(), CF.PosixPathStyle, true));
        using var bundle = new CFRef(CF.CFBundleCreate(IntPtr.Zero, url.DangerousGetHandle()));
        if (!bundle.IsInvalid)
        {
            using var exeUrl = new CFRef(CF.CFBundleCopyExecutableURL(bundle.DangerousGetHandle()));
            if (!exeUrl.IsInvalid)
            {
                using var exePath = new CFRef(CF.CFURLCopyFileSystemPath(exeUrl.DangerousGetHandle(), CF.PosixPathStyle));
                if (CF.ToStringOrNull(exePath.DangerousGetHandle()) is { Length: > 0 } s)
                    // CFBundleCopyExecutableURL may answer relative to Contents/MacOS: anchor it.
                    return Path.IsPathRooted(s) ? s : Path.Combine(Path.GetFullPath(bundlePath), "Contents", "MacOS", s);
            }
        }
        return Path.Combine(bundlePath, "Contents", "MacOS", Path.GetFileNameWithoutExtension(bundlePath.TrimEnd('/')));
    }

    public bool IsRunning(int pid)
    {
        if (_children.TryGetValue(pid, out var child)) return !child.HasExited;
        if (LibC.kill(pid, 0) == 0) return true;
        return Marshal.GetLastPInvokeError() == 1; // EPERM: it exists, it is just not ours
    }

    public void RequestClose(int pid)
    {
        if (LibC.kill(pid, LibC.SIGTERM) != 0 && Marshal.GetLastPInvokeError() != 3 /* ESRCH */)
            throw new PlatformException(PlatformFailure.Other, $"SIGTERM to {pid} failed: errno {Marshal.GetLastPInvokeError()}");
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
    }

    // --- reading ---------------------------------------------------------------------------------

    /// The AX messaging timeout follows the caller's remaining deadline.
    /// Set on the system-wide element, it is the global timeout every AX call of this process uses.
    private static void SetTimeout(TimeSpan budget)
    {
        using var systemWide = new CFRef(AX.AXUIElementCreateSystemWide());
        _ = AX.AXUIElementSetMessagingTimeout(systemWide.DangerousGetHandle(), (float)Math.Clamp(budget.TotalSeconds, 0.05, 30));
    }

    public bool HasWindow(int pid, TimeSpan budget)
    {
        SetTimeout(budget);
        using var app = new CFRef(AX.AXUIElementCreateApplication(pid));
        var code = AX.AXUIElementCopyAttributeValue(app.DangerousGetHandle(), AX.Windows, out var windows);
        if (code is AX.NoValue or AX.InvalidUIElement or AX.AttributeUnsupported or AX.Failure) return false;
        AxErrors.Check(code, "AXWindows");
        using var w = new CFRef(windows);
        return CF.Items(windows).Any(AX.IsElement);
    }

    public RawTree ReadTree(int pid, ReadSpec spec, TimeSpan budget)
    {
        if (!IsRunning(pid)) throw new PlatformException(PlatformFailure.AppNotFound, $"pid {pid} is not running");
        SetTimeout(budget);
        using var app = new CFRef(AX.AXUIElementCreateApplication(pid));
        var code = AX.AXUIElementCopyAttributeValue(app.DangerousGetHandle(), AX.Windows, out var windowsRef);
        if (code is AX.NoValue) return new RawTree(ProcessName(pid), []);
        AxErrors.Check(code, "AXWindows");
        using var windows = new CFRef(windowsRef);
        var nodes = _reader.ReadWindows(pid, CF.Items(windowsRef).Where(AX.IsElement).ToList(), spec, budget, out var truncated);
        return new RawTree(ProcessName(pid), nodes) { Truncated = truncated };
    }

    public RawNode ReadNode(NodeId node, ReadSpec spec, TimeSpan budget)
    {
        SetTimeout(budget);
        return _reader.ReadOne(Ax(node), spec);
    }

    private static AxNodeId Ax(NodeId node) =>
        node as AxNodeId ?? throw new ArgumentException("not a macOS node", nameof(node));

    private static string ProcessName(int pid)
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

    // --- actions ---------------------------------------------------------------------------------

    /// AXPress, then AXPick, then (windows only) AXRaise; rows and tabs without a press are selected
    /// through AXSelected. The cursor never moves and no app is activated.
    public Delivered Click(NodeId node, TimeSpan budget)
    {
        SetTimeout(budget);
        var id = Ax(node);
        var e = id.Element.DangerousGetHandle();
        var actions = ActionNames(e);
        var state = _reader.ReadOne(id, new ReadSpec(ReadField.Checked | ReadField.Selected));

        if (actions.Contains("AXPress"))
        {
            // A checkbox press flips AXValue: that is the proof.
            Proof? proof = state.Checked is { } before ? new Proof(node, ProofField.Checked, before ? "false" : "true") : null;
            Perform(e, AX.Press, "AXPress");
            return new Delivered(Route.Press, proof);
        }
        if (actions.Contains("AXPick"))
        {
            Perform(e, AX.Pick, "AXPick");
            return new Delivered(Route.Select, null);
        }
        if (IsSettable(e, AX.Selected))
        {
            AxErrors.Check(AX.AXUIElementSetAttributeValue(e, AX.Selected, CF.True), "set AXSelected");
            return new Delivered(Route.Select, new Proof(node, ProofField.Selected, "true"));
        }
        if (id.AxRole == "AXWindow" && actions.Contains("AXRaise"))
        {
            Perform(e, AX.Raise, "AXRaise");
            return new Delivered(Route.Press, null);
        }
        throw new PlatformException(PlatformFailure.NoRoute,
            $"{id.AxRole} offers none of AXPress, AXPick, a settable AXSelected or AXRaise (it has: {string.Join(", ", actions)})",
            "this element can only be clicked with pointer input, which the spike does not do");
    }

    public Delivered Fill(NodeId node, string value, TimeSpan budget)
    {
        SetTimeout(budget);
        var id = Ax(node);
        var e = id.Element.DangerousGetHandle();
        var code = AX.AXUIElementIsAttributeSettable(e, AX.Value, out var settable);
        if (code is AX.AttributeUnsupported or AX.NoValue)
            throw new PlatformException(PlatformFailure.NoRoute, $"{id.AxRole} has no AXValue");
        AxErrors.Check(code, "AXUIElementIsAttributeSettable");
        if (!settable) throw new PlatformException(PlatformFailure.NotActionable, $"the AXValue of this {id.AxRole} is not settable");
        using var text = CF.String(value);
        AxErrors.Check(AX.AXUIElementSetAttributeValue(e, AX.Value, text.DangerousGetHandle()), "set AXValue");
        return new Delivered(Route.Value, new Proof(node, ProofField.Value, value));
    }

    private static void Perform(IntPtr element, IntPtr action, string name)
    {
        var code = AX.AXUIElementPerformAction(element, action);
        // A press that opens a modal alert or a menu runs the app's modal loop before the call
        // returns, so it times out although the press happened: delivered, effect unknown.
        if (code == AX.CannotComplete) return;
        AxErrors.Check(code, name);
    }

    private static HashSet<string> ActionNames(IntPtr element)
    {
        var code = AX.AXUIElementCopyActionNames(element, out var names);
        if (code is AX.NoValue or AX.AttributeUnsupported) return [];
        AxErrors.Check(code, "AXUIElementCopyActionNames");
        using var n = new CFRef(names);
        return CF.Items(names).Select(CF.ToStringOrNull).OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    private static bool IsSettable(IntPtr element, IntPtr attribute) =>
        AX.AXUIElementIsAttributeSettable(element, attribute, out var settable) == AX.Success && settable;

    // --- screenshot, foreground, stats --------------------------------------------------------------

    public Png Screenshot(int pid, TimeSpan budget)
    {
        SetTimeout(budget);
        using var app = new CFRef(AX.AXUIElementCreateApplication(pid));
        AxErrors.Check(AX.AXUIElementCopyAttributeValue(app.DangerousGetHandle(), AX.Windows, out var windowsRef), "AXWindows");
        using var windows = new CFRef(windowsRef);
        // AXWindows lists the app's windows front to back.
        var front = CF.Items(windowsRef).FirstOrDefault(AX.IsElement);
        if (front == IntPtr.Zero) throw new PlatformException(PlatformFailure.Other, "the app has no window");
        AxErrors.Check(AX._AXUIElementGetWindow(front, out var windowId), "_AXUIElementGetWindow");
        return WindowCapture.Capture(windowId, budget);
    }

    public ForegroundInfo Foreground()
    {
        var pid = 0;
        var title = "";
        SetTimeout(TimeSpan.FromSeconds(1));
        using var systemWide = new CFRef(AX.AXUIElementCreateSystemWide());
        if (AX.AXUIElementCopyAttributeValue(systemWide.DangerousGetHandle(), AX.FocusedApplication, out var appRef) == AX.Success)
        {
            using var app = new CFRef(appRef);
            if (AX.AXUIElementGetPid(appRef, out var focusedPid) == AX.Success) pid = focusedPid;
            if (AX.AXUIElementCopyAttributeValue(appRef, AX.FocusedWindow, out var winRef) == AX.Success)
            {
                using var win = new CFRef(winRef);
                if (AX.AXUIElementCopyAttributeValue(winRef, AX.Title, out var titleRef) == AX.Success)
                {
                    using var t = new CFRef(titleRef);
                    title = CF.ToStringOrNull(titleRef) ?? "";
                }
            }
        }
        using var evt = new CFRef(CG.CGEventCreate(IntPtr.Zero));
        var at = evt.IsInvalid ? default : CG.CGEventGetLocation(evt.DangerousGetHandle());
        return new ForegroundInfo(pid, title, (int)Math.Round(at.X), (int)Math.Round(at.Y));
    }

    public SelfStats Stats() => new(Environment.WorkingSet, null);
}

/// Captures one window by its CGWindowID without bringing it forward.
internal static class WindowCapture
{
    private const string ScreenRecordingHint =
        "allow the app that runs pantomima-spike in System Settings > Privacy & Security > Screen & System Audio Recording";

    public static Png Capture(uint windowId, TimeSpan budget)
    {
        // CGWindowListCreateImage: deprecated since macOS 14 but present; when it gives nothing
        // (newer macOS, no permission), fall back to the screencapture tool, which uses the same
        // window id and ScreenCaptureKit underneath.
        using var image = new CFRef(CG.CGWindowListCreateImage(CG.CGRect.Null, CG.WindowListOptionIncludingWindow, windowId, CG.WindowImageBoundsIgnoreFraming));
        if (!image.IsInvalid) return EncodePng(image);
        return ScreencaptureTool(windowId, budget);
    }

    private static Png EncodePng(CFRef image)
    {
        using var data = new CFRef(CF.CFDataCreateMutable(IntPtr.Zero, 0));
        using var dest = new CFRef(CG.CGImageDestinationCreateWithData(data.DangerousGetHandle(), CG.PngType, 1, IntPtr.Zero));
        if (dest.IsInvalid) throw new PlatformException(PlatformFailure.Other, "ImageIO cannot create a PNG destination");
        CG.CGImageDestinationAddImage(dest.DangerousGetHandle(), image.DangerousGetHandle(), IntPtr.Zero);
        if (!CG.CGImageDestinationFinalize(dest.DangerousGetHandle())) throw new PlatformException(PlatformFailure.Other, "ImageIO could not encode the PNG");
        var length = (int)CF.CFDataGetLength(data.DangerousGetHandle());
        var bytes = new byte[length];
        Marshal.Copy(CF.CFDataGetBytePtr(data.DangerousGetHandle()), bytes, 0, length);
        return new Png(bytes, (int)CG.CGImageGetWidth(image.DangerousGetHandle()), (int)CG.CGImageGetHeight(image.DangerousGetHandle()));
    }

    private static Png ScreencaptureTool(uint windowId, TimeSpan budget)
    {
        var file = Path.Combine(Path.GetTempPath(), $"pantomima-{Environment.ProcessId}-{windowId}.png");
        try
        {
            var psi = new ProcessStartInfo("/usr/sbin/screencapture")
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (var a in new[] { "-x", "-o", "-t", "png", "-l" + windowId.ToString(CultureInfo.InvariantCulture), file }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi) ?? throw new PlatformException(PlatformFailure.Other, "cannot run screencapture");
            p.OutputDataReceived += static (_, _) => { };
            p.ErrorDataReceived += static (_, _) => { };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            // The capture itself, not an effect: bounded by the caller's budget.
            if (!p.WaitForExit(budget)) p.Kill();
            if (!File.Exists(file) || new FileInfo(file).Length < 24)
                throw new PlatformException(PlatformFailure.Unsupported,
                    "the window could not be captured" + (CG.CGPreflightScreenCaptureAccess() ? "" : ": no Screen Recording permission"), ScreenRecordingHint);
            var bytes = File.ReadAllBytes(file);
            // IHDR: width and height, big-endian, at bytes 16 and 20.
            return new Png(bytes, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20)));
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { /* best effort */ }
        }
    }
}
