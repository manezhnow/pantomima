using System.Runtime.InteropServices;

namespace Pantomima.Platform.MacOS.Native;

/// AXError (AXError.h). Every AX function that can fail returns one; the adapter never reads it
/// itself but passes the call to <see cref="Ax.Call"/> or <see cref="Ax.Code"/>, which turn every
/// failure into a <see cref="Ports.PlatformException"/> (ArchTests, rule 4).
internal enum AXError
{
    Success = 0,
    Failure = -25200,
    IllegalArgument = -25201,
    InvalidUIElement = -25202,
    InvalidUIElementObserver = -25203,
    CannotComplete = -25204,
    AttributeUnsupported = -25205,
    ActionUnsupported = -25206,
    NotificationUnsupported = -25207,
    NotImplemented = -25208,
    NotificationAlreadyRegistered = -25209,
    NotificationNotRegistered = -25210,
    APIDisabled = -25211,
    NoValue = -25212,
    ParameterizedAttributeUnsupported = -25213,
    NotEnoughPrecision = -25214,
}

/// AXValueType.
internal enum AXValueType
{
    Illegal = 0,
    CGPoint = 1,
    CGSize = 2,
    CGRect = 3,
    CFRange = 4,
    AXError = 5,
}

/// ApplicationServices (HIServices): the accessibility API.
internal static partial class AX
{
    private const string Lib = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool AXIsProcessTrusted();

    [LibraryImport(Lib)] internal static partial IntPtr AXUIElementCreateApplication(int pid);
    [LibraryImport(Lib)] internal static partial IntPtr AXUIElementCreateSystemWide();
    [LibraryImport(Lib)] internal static partial nuint AXUIElementGetTypeID();
    [LibraryImport(Lib)] internal static partial AXError AXUIElementCopyAttributeValue(IntPtr element, IntPtr attribute, out IntPtr value);
    [LibraryImport(Lib)] internal static partial AXError AXUIElementCopyMultipleAttributeValues(IntPtr element, IntPtr attributes, int options, out IntPtr values);
    [LibraryImport(Lib)] internal static partial AXError AXUIElementGetAttributeValueCount(IntPtr element, IntPtr attribute, out nint count);
    [LibraryImport(Lib)] internal static partial AXError AXUIElementCopyAttributeValues(IntPtr element, IntPtr attribute, nint index, nint maxValues, out IntPtr values);
    [LibraryImport(Lib)] internal static partial AXError AXUIElementSetAttributeValue(IntPtr element, IntPtr attribute, IntPtr value);
    [LibraryImport(Lib)] internal static partial AXError AXUIElementIsAttributeSettable(IntPtr element, IntPtr attribute, [MarshalAs(UnmanagedType.U1)] out bool settable);
    [LibraryImport(Lib)] internal static partial AXError AXUIElementCopyActionNames(IntPtr element, out IntPtr names);
    [LibraryImport(Lib)] internal static partial AXError AXUIElementPerformAction(IntPtr element, IntPtr action);
    [LibraryImport(Lib)] internal static partial AXError AXUIElementSetMessagingTimeout(IntPtr element, float timeoutInSeconds);
    [LibraryImport(Lib)] internal static partial AXError AXUIElementGetPid(IntPtr element, out int pid);
    [LibraryImport(Lib)] internal static partial nuint AXValueGetTypeID();
    [LibraryImport(Lib)] internal static partial AXValueType AXValueGetType(IntPtr value);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool AXValueGetValue(IntPtr value, AXValueType type, out CGPair result);

    /// Private but long-stable (every macOS automation tool uses it): the CGWindowID of an AX window.
    [LibraryImport(Lib)] internal static partial AXError _AXUIElementGetWindow(IntPtr element, out uint windowId);

    /// CGPoint or CGSize: two doubles.
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct CGPair(double A, double B);

    private static readonly nuint ElementType = AXUIElementGetTypeID();
    private static readonly nuint ValueType = AXValueGetTypeID();

    internal static bool IsElement(IntPtr v) => v != IntPtr.Zero && CF.CFGetTypeID(v) == ElementType;

    /// An attribute value that is an AXError placeholder (CopyMultiple with options 0): the element
    /// does not have that attribute (fact mac.ax.batch-attributes).
    internal static bool IsError(IntPtr v) => v != IntPtr.Zero && CF.CFGetTypeID(v) == ValueType && AXValueGetType(v) == AXValueType.AXError;

    internal static (double A, double B)? Pair(IntPtr v, AXValueType type) =>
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
    internal static readonly IntPtr SelectedChildren = CF.Constant("AXSelectedChildren");
    internal static readonly IntPtr Expanded = CF.Constant("AXExpanded");
    internal static readonly IntPtr Minimized = CF.Constant("AXMinimized");
    internal static readonly IntPtr Main = CF.Constant("AXMain");
    internal static readonly IntPtr Windows = CF.Constant("AXWindows");
    internal static readonly IntPtr Window = CF.Constant("AXWindow");
    internal static readonly IntPtr MenuBar = CF.Constant("AXMenuBar");
    internal static readonly IntPtr SelectedRows = CF.Constant("AXSelectedRows");
    internal static readonly IntPtr Rows = CF.Constant("AXRows");
    internal static readonly IntPtr VisibleRows = CF.Constant("AXVisibleRows");
    internal static readonly IntPtr Header = CF.Constant("AXHeader");
    internal static readonly IntPtr Columns = CF.Constant("AXColumns");
    internal static readonly IntPtr Parent = CF.Constant("AXParent");
    internal static readonly IntPtr Index = CF.Constant("AXIndex");
    internal static readonly IntPtr VerticalScrollBar = CF.Constant("AXVerticalScrollBar");
    internal static readonly IntPtr ScrollToVisible = CF.Constant("AXScrollToVisible");
    internal static readonly IntPtr FocusedApplication = CF.Constant("AXFocusedApplication");
    internal static readonly IntPtr FocusedWindow = CF.Constant("AXFocusedWindow");
    internal static readonly IntPtr Frontmost = CF.Constant("AXFrontmost");
    internal static readonly IntPtr Press = CF.Constant("AXPress");
    internal static readonly IntPtr Pick = CF.Constant("AXPick");
    internal static readonly IntPtr Raise = CF.Constant("AXRaise");
}
