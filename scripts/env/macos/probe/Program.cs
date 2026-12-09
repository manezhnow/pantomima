// Prints one JSON line: which build this is and what TCC lets this process do.
// Run it as its own launchd job, so TCC judges this binary and not a terminal or agent above it.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

static class Native
{
    const string AppServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [DllImport(AppServices)] public static extern byte AXIsProcessTrusted();
    [DllImport(AppServices)] public static extern byte CGPreflightScreenCaptureAccess();
    [DllImport(AppServices)] public static extern byte CGPreflightPostEventAccess();
    [DllImport(AppServices)] public static extern IntPtr AXUIElementCreateApplication(int pid);
    [DllImport(AppServices)] public static extern int AXUIElementCopyAttributeValue(IntPtr element, IntPtr attribute, out IntPtr value);
    [DllImport(CoreFoundation)] public static extern IntPtr CFStringCreateWithCString(IntPtr alloc, string s, uint encoding);
    [DllImport(CoreFoundation)] public static extern void CFRelease(IntPtr cf);
}

static class Program
{
    const string Marker = "build-A";

    static int Main()
    {
        // A real AX read: Finder's role. kAXErrorAPIDisabled (-25211) means "not trusted".
        int axRead = int.MinValue;
        var finder = Process.GetProcessesByName("Finder");
        if (finder.Length > 0)
        {
            IntPtr app = Native.AXUIElementCreateApplication(finder[0].Id);
            IntPtr attr = Native.CFStringCreateWithCString(IntPtr.Zero, "AXRole", 0x08000100);
            axRead = Native.AXUIElementCopyAttributeValue(app, attr, out IntPtr value);
            if (value != IntPtr.Zero) Native.CFRelease(value);
            Native.CFRelease(attr);
            Native.CFRelease(app);
        }
        Console.WriteLine(
            $"{{\"marker\":\"{Marker}\",\"axTrusted\":{B(Native.AXIsProcessTrusted())}," +
            $"\"axReadFinder\":{axRead},\"postEvent\":{B(Native.CGPreflightPostEventAccess())}," +
            $"\"screenCapture\":{B(Native.CGPreflightScreenCaptureAccess())},\"pid\":{Environment.ProcessId}}}");
        return 0;
    }

    static string B(byte b) => b != 0 ? "true" : "false";
}
