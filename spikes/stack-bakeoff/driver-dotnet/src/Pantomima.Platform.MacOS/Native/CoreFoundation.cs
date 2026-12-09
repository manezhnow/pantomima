using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Pantomima.Platform.MacOS.Native;

/// An owned CoreFoundation reference (a +1 retain from a Create/Copy call), released by CFRelease
/// when disposed or finalized.
internal sealed class CFRef : SafeHandleZeroOrMinusOneIsInvalid
{
    public CFRef() : base(ownsHandle: true) { }

    public CFRef(IntPtr owned) : base(ownsHandle: true) => SetHandle(owned);

    /// Takes a +0 reference (from a Get call or an array element) and retains it.
    public static CFRef Retain(IntPtr borrowed) => new(borrowed == IntPtr.Zero ? IntPtr.Zero : CF.CFRetain(borrowed));

    protected override bool ReleaseHandle()
    {
        CF.CFRelease(handle);
        return true;
    }
}

internal static partial class CF
{
    private const string Lib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [LibraryImport(Lib)] internal static partial IntPtr CFRetain(IntPtr cf);
    [LibraryImport(Lib)] internal static partial void CFRelease(IntPtr cf);
    [LibraryImport(Lib)] internal static partial nuint CFGetTypeID(IntPtr cf);
    [LibraryImport(Lib)] internal static partial nuint CFStringGetTypeID();
    [LibraryImport(Lib)] internal static partial nuint CFNumberGetTypeID();
    [LibraryImport(Lib)] internal static partial nuint CFBooleanGetTypeID();
    [LibraryImport(Lib)] internal static partial nuint CFArrayGetTypeID();
    [LibraryImport(Lib)] internal static partial nint CFArrayGetCount(IntPtr array);
    [LibraryImport(Lib)] internal static partial IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
    [LibraryImport(Lib)] internal static unsafe partial IntPtr CFArrayCreate(IntPtr allocator, IntPtr* values, nint count, IntPtr callbacks);
    [LibraryImport(Lib)] internal static partial nint CFStringGetLength(IntPtr str);
    [LibraryImport(Lib)] internal static unsafe partial void CFStringGetCharacters(IntPtr str, CFRange range, char* buffer);
    [LibraryImport(Lib)] internal static unsafe partial IntPtr CFStringCreateWithCharacters(IntPtr allocator, char* chars, nint length);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool CFNumberGetValue(IntPtr number, nint type, out double value);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool CFBooleanGetValue(IntPtr boolean);

    [LibraryImport(Lib)] internal static partial IntPtr CFDataCreateMutable(IntPtr allocator, nint capacity);
    [LibraryImport(Lib)] internal static partial nint CFDataGetLength(IntPtr data);
    [LibraryImport(Lib)] internal static partial IntPtr CFDataGetBytePtr(IntPtr data);
    [LibraryImport(Lib)] internal static partial IntPtr CFURLCreateWithFileSystemPath(IntPtr allocator, IntPtr path, nint style, [MarshalAs(UnmanagedType.U1)] bool isDirectory);
    [LibraryImport(Lib)] internal static partial IntPtr CFURLCopyFileSystemPath(IntPtr url, nint style);
    [LibraryImport(Lib)] internal static partial IntPtr CFBundleCreate(IntPtr allocator, IntPtr url);
    [LibraryImport(Lib)] internal static partial IntPtr CFBundleCopyExecutableURL(IntPtr bundle);

    internal const nint NumberDoubleType = 13; // kCFNumberDoubleType
    internal const nint PosixPathStyle = 0; // kCFURLPOSIXPathStyle

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct CFRange(nint Location, nint Length);

    private static readonly IntPtr Library = NativeLibrary.Load(Lib);

    /// `&kCFTypeArrayCallBacks`: arrays that retain their CF elements.
    internal static readonly IntPtr TypeArrayCallBacks = NativeLibrary.GetExport(Library, "kCFTypeArrayCallBacks");

    internal static readonly IntPtr True = Marshal.ReadIntPtr(NativeLibrary.GetExport(Library, "kCFBooleanTrue"));

    private static readonly nuint StringType = CFStringGetTypeID();
    private static readonly nuint NumberType = CFNumberGetTypeID();
    private static readonly nuint BooleanType = CFBooleanGetTypeID();
    private static readonly nuint ArrayType = CFArrayGetTypeID();

    internal static bool IsString(IntPtr v) => v != IntPtr.Zero && CFGetTypeID(v) == StringType;
    internal static bool IsNumber(IntPtr v) => v != IntPtr.Zero && CFGetTypeID(v) == NumberType;
    internal static bool IsBoolean(IntPtr v) => v != IntPtr.Zero && CFGetTypeID(v) == BooleanType;
    internal static bool IsArray(IntPtr v) => v != IntPtr.Zero && CFGetTypeID(v) == ArrayType;

    /// A new CFString (+1).
    internal static unsafe CFRef String(string s)
    {
        fixed (char* p = s) return new CFRef(CFStringCreateWithCharacters(IntPtr.Zero, p, s.Length));
    }

    /// A CFString that lives for the whole process: attribute and action names.
    internal static unsafe IntPtr Constant(string s)
    {
        fixed (char* p = s) return CFStringCreateWithCharacters(IntPtr.Zero, p, s.Length); // never released
    }

    internal static unsafe string? ToStringOrNull(IntPtr v)
    {
        if (!IsString(v)) return null;
        var len = CFStringGetLength(v);
        if (len == 0) return "";
        var s = new string('\0', (int)len);
        fixed (char* p = s) CFStringGetCharacters(v, new CFRange(0, len), p);
        return s;
    }

    internal static double? ToDouble(IntPtr v) => IsNumber(v) && CFNumberGetValue(v, NumberDoubleType, out var d) ? d : null;

    internal static bool? ToBool(IntPtr v) => IsBoolean(v) ? CFBooleanGetValue(v) : IsNumber(v) ? ToDouble(v) != 0 : null;

    /// Strings, numbers and booleans as text; anything else null.
    internal static string? ToText(IntPtr v)
    {
        if (ToStringOrNull(v) is { } s) return s;
        if (IsBoolean(v)) return CFBooleanGetValue(v) ? "1" : "0";
        if (ToDouble(v) is { } d) return d == Math.Floor(d) && Math.Abs(d) < 1e15 ? ((long)d).ToString(CultureInfo.InvariantCulture) : d.ToString("G", CultureInfo.InvariantCulture);
        return null;
    }

    /// A CFArray (+1) of the given CF objects (retained by the array).
    internal static unsafe CFRef Array(IReadOnlyList<IntPtr> items)
    {
        var buffer = items.ToArray();
        fixed (IntPtr* p = buffer) return new CFRef(CFArrayCreate(IntPtr.Zero, p, buffer.Length, TypeArrayCallBacks));
    }

    /// The items of a CFArray, borrowed (+0): valid while the array lives.
    internal static IntPtr[] Items(IntPtr array)
    {
        if (!IsArray(array)) return [];
        var n = CFArrayGetCount(array);
        var items = new IntPtr[n];
        for (nint i = 0; i < n; i++) items[i] = CFArrayGetValueAtIndex(array, i);
        return items;
    }
}
