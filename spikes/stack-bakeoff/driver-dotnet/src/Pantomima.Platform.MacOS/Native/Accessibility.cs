using System.Runtime.InteropServices;

namespace Pantomima.Platform.MacOS.Native;

/// ApplicationServices (HIServices) accessibility API.
internal static partial class AX
{
    private const string Lib = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";

    // AXError codes (AXError.h).
    internal const int Success = 0;
    internal const int Failure = -25200;
    internal const int IllegalArgument = -25201;
    internal const int InvalidUIElement = -25202;
    internal const int CannotComplete = -25204;
    internal const int AttributeUnsupported = -25205;
    internal const int ActionUnsupported = -25206;
    internal const int NotImplemented = -25208;
    internal const int APIDisabled = -25211;
    internal const int NoValue = -25212;

    // AXValueType.
    internal const int ValueCGPoint = 1;
    internal const int ValueCGSize = 2;
    internal const int ValueAXError = 5;

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool AXIsProcessTrusted();

    [LibraryImport(Lib)] internal static partial IntPtr AXUIElementCreateApplication(int pid);
    [LibraryImport(Lib)] internal static partial IntPtr AXUIElementCreateSystemWide();
    [LibraryImport(Lib)] internal static partial nuint AXUIElementGetTypeID();
    [LibraryImport(Lib)] internal static partial int AXUIElementCopyAttributeValue(IntPtr element, IntPtr attribute, out IntPtr value);
    [LibraryImport(Lib)] internal static partial int AXUIElementCopyMultipleAttributeValues(IntPtr element, IntPtr attributes, int options, out IntPtr values);
    [LibraryImport(Lib)] internal static partial int AXUIElementSetAttributeValue(IntPtr element, IntPtr attribute, IntPtr value);
    [LibraryImport(Lib)] internal static partial int AXUIElementIsAttributeSettable(IntPtr element, IntPtr attribute, [MarshalAs(UnmanagedType.U1)] out bool settable);
    [LibraryImport(Lib)] internal static partial int AXUIElementCopyActionNames(IntPtr element, out IntPtr names);
    [LibraryImport(Lib)] internal static partial int AXUIElementPerformAction(IntPtr element, IntPtr action);
    [LibraryImport(Lib)] internal static partial int AXUIElementSetMessagingTimeout(IntPtr element, float timeoutInSeconds);
    [LibraryImport(Lib)] internal static partial int AXUIElementGetPid(IntPtr element, out int pid);
    [LibraryImport(Lib)] internal static partial nuint AXValueGetTypeID();
    [LibraryImport(Lib)] internal static partial int AXValueGetType(IntPtr value);
    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool AXValueGetValue(IntPtr value, int type, out CGPair result);

    /// Private but long-stable (used by every macOS automation tool): the CGWindowID of an AX window.
    [LibraryImport(Lib)] internal static partial int _AXUIElementGetWindow(IntPtr element, out uint windowId);

    /// CGPoint or CGSize: two doubles.
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct CGPair(double A, double B);

    private static readonly nuint ElementType = AXUIElementGetTypeID();
    private static readonly nuint ValueType = AXValueGetTypeID();

    internal static bool IsElement(IntPtr v) => v != IntPtr.Zero && CF.CFGetTypeID(v) == ElementType;

    /// An attribute value that is an AXError placeholder (CopyMultiple with options 0).
    internal static bool IsError(IntPtr v) => v != IntPtr.Zero && CF.CFGetTypeID(v) == ValueType && AXValueGetType(v) == ValueAXError;

    internal static (double A, double B)? Pair(IntPtr v, int type) =>
        v != IntPtr.Zero && CF.CFGetTypeID(v) == ValueType && AXValueGetType(v) == type && AXValueGetValue(v, type, out var p)
            ? (p.A, p.B)
            : null;

    // Attribute and action names, created once.
    internal static readonly IntPtr Role = CF.Constant("AXRole");
    internal static readonly IntPtr Subrole = CF.Constant("AXSubrole");
    internal static readonly IntPtr Children = CF.Constant("AXChildren");
    internal static readonly IntPtr Title = CF.Constant("AXTitle");
    internal static readonly IntPtr Description = CF.Constant("AXDescription");
    internal static readonly IntPtr Identifier = CF.Constant("AXIdentifier");
    internal static readonly IntPtr Value = CF.Constant("AXValue");
    internal static readonly IntPtr Enabled = CF.Constant("AXEnabled");
    internal static readonly IntPtr Focused = CF.Constant("AXFocused");
    internal static readonly IntPtr Position = CF.Constant("AXPosition");
    internal static readonly IntPtr Size = CF.Constant("AXSize");
    internal static readonly IntPtr Selected = CF.Constant("AXSelected");
    internal static readonly IntPtr Expanded = CF.Constant("AXExpanded");
    internal static readonly IntPtr Windows = CF.Constant("AXWindows");
    internal static readonly IntPtr FocusedApplication = CF.Constant("AXFocusedApplication");
    internal static readonly IntPtr FocusedWindow = CF.Constant("AXFocusedWindow");
    internal static readonly IntPtr Press = CF.Constant("AXPress");
    internal static readonly IntPtr Pick = CF.Constant("AXPick");
    internal static readonly IntPtr Raise = CF.Constant("AXRaise");
}
