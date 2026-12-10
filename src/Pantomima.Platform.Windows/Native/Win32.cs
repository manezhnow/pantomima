using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Pantomima.Platform.Windows.Native;

internal static unsafe partial class User32
{
    private const string Lib = "user32.dll";

    internal const uint WM_CLOSE = 0x0010;
    internal const uint GW_OWNER = 4;
    internal const uint PW_RENDERFULLCONTENT = 2;
    internal static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4;
    internal static readonly IntPtr DPI_AWARENESS_CONTEXT_UNAWARE = -1;

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        public int X, Y;
    }

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EnumWindows(delegate* unmanaged<IntPtr, IntPtr, int> callback, IntPtr lParam);

    [LibraryImport(Lib)] internal static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsWindowVisible(IntPtr hwnd);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsIconic(IntPtr hwnd);

    [LibraryImport(Lib)] internal static partial IntPtr GetWindow(IntPtr hwnd, uint cmd);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool PostMessageW(IntPtr hwnd, uint msg, nuint wParam, nint lParam);

    internal const uint WM_NULL = 0x0000;
    internal const uint SMTO_ABORTIFHUNG = 0x0002;

    [LibraryImport(Lib, SetLastError = true)]
    internal static partial nint SendMessageTimeoutW(IntPtr hwnd, uint msg, nuint wParam, nint lParam, uint flags, uint timeoutMs, out nuint result);

    [LibraryImport(Lib)] internal static partial IntPtr GetForegroundWindow();
    [LibraryImport(Lib)] internal static partial int GetClassNameW(IntPtr hwnd, char* name, int max);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial IntPtr FindWindowExW(IntPtr parent, IntPtr childAfter, string? className, string? windowName);
    [LibraryImport(Lib)] internal static partial int GetWindowTextLengthW(IntPtr hwnd);
    [LibraryImport(Lib)] internal static partial int GetWindowTextW(IntPtr hwnd, char* text, int max);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetCursorPos(out POINT point);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [LibraryImport(Lib)] internal static partial IntPtr GetDC(IntPtr hwnd);
    [LibraryImport(Lib)] internal static partial int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetProcessDpiAwarenessContext(IntPtr value);

    [LibraryImport(Lib)] internal static partial IntPtr GetThreadDpiAwarenessContext();

    [LibraryImport(Lib)] internal static partial IntPtr SetThreadDpiAwarenessContext(IntPtr value);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);

    internal const uint GA_ROOT = 2;

    [LibraryImport(Lib)] internal static partial IntPtr WindowFromPoint(POINT point);
    [LibraryImport(Lib)] internal static partial IntPtr GetAncestor(IntPtr hwnd, uint flags);

    internal const uint SWP_NOSIZE = 0x0001;
    internal const uint SWP_NOMOVE = 0x0002;
    internal const uint SWP_NOACTIVATE = 0x0010;
    internal static readonly IntPtr HWND_TOPMOST = -1;
    internal static readonly IntPtr HWND_NOTOPMOST = -2;

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [LibraryImport(Lib, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetCursorPos(int x, int y);

    internal const uint INPUT_MOUSE = 0;
    internal const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    internal const uint MOUSEEVENTF_LEFTUP = 0x0004;
    internal const uint MOUSEEVENTF_MOVE = 0x0001;

    // --- keyboard ----------------------------------------------------------------------------------

    internal const uint INPUT_KEYBOARD = 1;
    internal const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    internal const uint KEYEVENTF_KEYUP = 0x0002;
    internal const uint KEYEVENTF_UNICODE = 0x0004;
    internal const uint MAPVK_VK_TO_VSC = 0;

    [StructLayout(LayoutKind.Sequential)]
    internal struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MOUSEINPUT
    {
        public int Dx, Dy;
        public uint MouseData, Flags, Time;
        public nuint ExtraInfo;
    }

    /// INPUT with the mouse member of its union; the union's largest member, so the size is right.
    [StructLayout(LayoutKind.Sequential)]
    internal struct MOUSE_INPUT
    {
        public uint Type;
        public MOUSEINPUT Mi;
    }

    [LibraryImport(Lib, SetLastError = true)]
    internal static partial uint SendInput(uint count, MOUSE_INPUT* inputs, int size);

    /// INPUT is a union of MOUSEINPUT, KEYBDINPUT and HARDWAREINPUT after the type; MOUSEINPUT is the
    /// largest, so the union starts at the pointer-aligned offset and the struct has its size.
    [StructLayout(LayoutKind.Explicit)]
    internal struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
        [FieldOffset(8)] public MOUSEINPUT mi;
    }

    [LibraryImport(Lib, SetLastError = true)]
    internal static partial uint SendInput(uint count, INPUT* inputs, int size);

    [LibraryImport(Lib)] internal static partial IntPtr GetKeyboardLayout(uint threadId);
    [LibraryImport(Lib)] internal static partial int GetKeyboardLayoutList(int count, IntPtr* list);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool UnloadKeyboardLayout(IntPtr hkl);

    /// The input languages loaded in the session.
    internal static IntPtr[] KeyboardLayouts()
    {
        var n = GetKeyboardLayoutList(0, null);
        var list = new IntPtr[n];
        fixed (IntPtr* p = list) n = GetKeyboardLayoutList(n, p);
        return list[..n];
    }
    [LibraryImport(Lib)] internal static partial short VkKeyScanExW(char ch, IntPtr hkl);
    [LibraryImport(Lib)] internal static partial uint MapVirtualKeyExW(uint code, uint mapType, IntPtr hkl);
}

internal static unsafe partial class Gdi32
{
    private const string Lib = "gdi32.dll";

    internal const uint DIB_RGB_COLORS = 0;
    internal const uint BI_RGB = 0;

    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [LibraryImport(Lib)] internal static partial IntPtr CreateCompatibleDC(IntPtr hdc);
    [LibraryImport(Lib)] internal static partial IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);
    [LibraryImport(Lib)] internal static partial IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DeleteObject(IntPtr obj);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DeleteDC(IntPtr hdc);

    [LibraryImport(Lib)] internal static partial int GetDIBits(IntPtr hdc, IntPtr bitmap, uint start, uint lines, void* bits, BITMAPINFOHEADER* info, uint usage);
}

/// Top-level windows of a process, in z-order (topmost first), through EnumWindows.
internal static unsafe class TopLevel
{
    public static List<IntPtr> VisibleUnownedWindows(int pid)
    {
        var all = new List<IntPtr>();
        var handle = GCHandle.Alloc(all);
        try
        {
            User32.EnumWindows(&Collect, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        // Owned windows (dialogs) are not roots: UI Automation shows them under their owner.
        return all.Where(h => User32.IsWindowVisible(h) && User32.GetWindow(h, User32.GW_OWNER) == IntPtr.Zero
                              && (OwnerPid(h) == (uint)pid || IsStoreFrameOf(h, (uint)pid))).ToList();
    }

    private static uint OwnerPid(IntPtr hwnd) => User32.GetWindowThreadProcessId(hwnd, out var p) != 0 ? p : 0;

    /// Fact win.store.frame-pid: a Store app's window is an ApplicationFrameWindow of the shared
    /// ApplicationFrameHost.exe; the app's own process owns the CoreWindow inside it.
    private static bool IsStoreFrameOf(IntPtr hwnd, uint pid)
    {
        if (ClassName(hwnd) != "ApplicationFrameWindow") return false;
        for (var child = User32.FindWindowExW(hwnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
             child != IntPtr.Zero;
             child = User32.FindWindowExW(hwnd, child, "Windows.UI.Core.CoreWindow", null))
        {
            if (OwnerPid(child) == pid) return true;
        }
        return false;
    }

    private static string ClassName(IntPtr hwnd)
    {
        var buffer = stackalloc char[256];
        var n = User32.GetClassNameW(hwnd, buffer, 256);
        return n > 0 ? new string(buffer, 0, n) : "";
    }

    [UnmanagedCallersOnly]
    private static int Collect(IntPtr hwnd, IntPtr lParam)
    {
        ((List<IntPtr>)GCHandle.FromIntPtr(lParam).Target!).Add(hwnd);
        return 1;
    }

    public static string Title(IntPtr hwnd)
    {
        var len = User32.GetWindowTextLengthW(hwnd);
        if (len <= 0) return "";
        var buffer = new char[len + 1];
        fixed (char* p = buffer)
        {
            var n = User32.GetWindowTextW(hwnd, p, buffer.Length);
            return new string(p, 0, Math.Max(0, n));
        }
    }
}
