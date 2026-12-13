using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Pantomima.Platform.MacOS.Native;

/// An owned CoreFoundation reference (+1, from a Create or Copy call), released with CFRelease when
/// disposed or finalized. Every CF object the adapter keeps beyond one call lives in one of these, so
/// an AXUIElementRef the engine drops is released by <see cref="MacPlatform.Release"/> or by the GC.
internal sealed class CFRef : SafeHandleZeroOrMinusOneIsInvalid
{
    public CFRef() : base(ownsHandle: true) { }

    public CFRef(IntPtr owned) : base(ownsHandle: true) => SetHandle(owned);

    /// Takes a borrowed (+0) reference, from a Get call or an array element, and retains it.
    public static CFRef Retain(IntPtr borrowed) => new(borrowed == IntPtr.Zero ? IntPtr.Zero : CF.CFRetain(borrowed));

    /// The raw reference for one native call. Disposed: the element is gone for the engine.
    public IntPtr Handle => IsClosed ? throw new ObjectDisposedException(nameof(CFRef), "released with an older read") : handle;

    protected override bool ReleaseHandle()
    {
        CF.CFRelease(handle);
        return true;
    }
}

/// CoreFoundation: types, strings, numbers, arrays, and the run loop of the platform thread.
internal static unsafe partial class CF
{
    private const string Lib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [LibraryImport(Lib)] internal static partial IntPtr CFRetain(IntPtr cf);
    [LibraryImport(Lib)] internal static partial void CFRelease(IntPtr cf);
    [LibraryImport(Lib)] internal static partial nuint CFGetTypeID(IntPtr cf);
    [LibraryImport(Lib)][return: MarshalAs(UnmanagedType.U1)] internal static partial bool CFEqual(IntPtr a, IntPtr b);
    [LibraryImport(Lib)] internal static partial nuint CFStringGetTypeID();
    [LibraryImport(Lib)] internal static partial nuint CFNumberGetTypeID();
    [LibraryImport(Lib)] internal static partial nuint CFBooleanGetTypeID();
    [LibraryImport(Lib)] internal static partial nuint CFArrayGetTypeID();
    [LibraryImport(Lib)] internal static partial nuint CFDictionaryGetTypeID();
    [LibraryImport(Lib)] internal static partial nint CFArrayGetCount(IntPtr array);
    [LibraryImport(Lib)] internal static partial IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
    [LibraryImport(Lib)] internal static partial IntPtr CFArrayCreate(IntPtr allocator, IntPtr* values, nint count, IntPtr callbacks);
    [LibraryImport(Lib)] internal static partial IntPtr CFDictionaryGetValue(IntPtr dictionary, IntPtr key);
    [LibraryImport(Lib)] internal static partial nint CFStringGetLength(IntPtr str);
    [LibraryImport(Lib)] internal static partial void CFStringGetCharacters(IntPtr str, CFRange range, char* buffer);
    [LibraryImport(Lib)] internal static partial IntPtr CFStringCreateWithCharacters(IntPtr allocator, char* chars, nint length);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool CFNumberGetValue(IntPtr number, nint type, out double value);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool CFBooleanGetValue(IntPtr boolean);

    [LibraryImport(Lib)] internal static partial IntPtr CFNumberCreate(IntPtr allocator, nint type, double* value);
    [LibraryImport(Lib)] internal static partial IntPtr CFDataCreateMutable(IntPtr allocator, nint capacity);
    [LibraryImport(Lib)] internal static partial nint CFDataGetLength(IntPtr data);
    [LibraryImport(Lib)] internal static partial IntPtr CFDataGetBytePtr(IntPtr data);

    // The run loop of the platform thread (MacThread).
    [LibraryImport(Lib)] internal static partial IntPtr CFRunLoopGetCurrent();
    [LibraryImport(Lib)] internal static partial void CFRunLoopRun();
    [LibraryImport(Lib)] internal static partial void CFRunLoopStop(IntPtr runLoop);
    [LibraryImport(Lib)] internal static partial void CFRunLoopWakeUp(IntPtr runLoop);
    [LibraryImport(Lib)] internal static partial IntPtr CFRunLoopSourceCreate(IntPtr allocator, nint order, RunLoopSourceContext* context);
    [LibraryImport(Lib)] internal static partial void CFRunLoopSourceSignal(IntPtr source);
    [LibraryImport(Lib)] internal static partial void CFRunLoopAddSource(IntPtr runLoop, IntPtr source, IntPtr mode);
    [LibraryImport(Lib)] internal static partial void CFRunLoopRemoveSource(IntPtr runLoop, IntPtr source, IntPtr mode);

    internal const nint NumberDoubleType = 13; // kCFNumberDoubleType
    internal const nint NumberSInt64Type = 4; // kCFNumberSInt64Type

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct CFRange(nint Location, nint Length);

    /// CFRunLoopSourceContext (version 0): only `info` and `perform` are used.
    [StructLayout(LayoutKind.Sequential)]
    internal struct RunLoopSourceContext
    {
        public nint Version;
        public IntPtr Info;
        public IntPtr Retain;
        public IntPtr Release;
        public IntPtr CopyDescription;
        public IntPtr Equal;
        public IntPtr Hash;
        public IntPtr Schedule;
        public IntPtr Cancel;
        public delegate* unmanaged<IntPtr, void> Perform;
    }

    private static readonly IntPtr Library = NativeLibrary.Load(Lib);

    /// `&kCFTypeArrayCallBacks`: arrays that retain their CF elements.
    internal static readonly IntPtr TypeArrayCallBacks = NativeLibrary.GetExport(Library, "kCFTypeArrayCallBacks");

    internal static readonly IntPtr True = Marshal.ReadIntPtr(NativeLibrary.GetExport(Library, "kCFBooleanTrue"));

    internal static readonly IntPtr False = Marshal.ReadIntPtr(NativeLibrary.GetExport(Library, "kCFBooleanFalse"));

    /// kCFRunLoopDefaultMode.
    internal static readonly IntPtr DefaultMode = Marshal.ReadIntPtr(NativeLibrary.GetExport(Library, "kCFRunLoopDefaultMode"));

    private static readonly nuint StringType = CFStringGetTypeID();
    private static readonly nuint NumberType = CFNumberGetTypeID();
    private static readonly nuint BooleanType = CFBooleanGetTypeID();
    private static readonly nuint ArrayType = CFArrayGetTypeID();
    private static readonly nuint DictionaryType = CFDictionaryGetTypeID();

    internal static bool IsString(IntPtr v) => v != IntPtr.Zero && CFGetTypeID(v) == StringType;
    internal static bool IsNumber(IntPtr v) => v != IntPtr.Zero && CFGetTypeID(v) == NumberType;
    internal static bool IsBoolean(IntPtr v) => v != IntPtr.Zero && CFGetTypeID(v) == BooleanType;
    internal static bool IsArray(IntPtr v) => v != IntPtr.Zero && CFGetTypeID(v) == ArrayType;
    internal static bool IsDictionary(IntPtr v) => v != IntPtr.Zero && CFGetTypeID(v) == DictionaryType;

    /// A new CFString (+1).
    internal static CFRef String(string s)
    {
        fixed (char* p = s) return new CFRef(CFStringCreateWithCharacters(IntPtr.Zero, p, s.Length));
    }

    /// A new CFNumber (+1) holding a double.
    internal static CFRef Number(double d) => new(CFNumberCreate(IntPtr.Zero, NumberDoubleType, &d));

    /// A CFString that lives for the whole process: attribute, action and dictionary key names.
    internal static IntPtr Constant(string s)
    {
        fixed (char* p = s) return CFStringCreateWithCharacters(IntPtr.Zero, p, s.Length); // never released
    }

    internal static string? ToStringOrNull(IntPtr v)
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
    internal static CFRef Array(IReadOnlyList<IntPtr> items)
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

    /// A value of a CFDictionary, borrowed (+0).
    internal static IntPtr Get(IntPtr dictionary, IntPtr key) => IsDictionary(dictionary) ? CFDictionaryGetValue(dictionary, key) : IntPtr.Zero;
}
