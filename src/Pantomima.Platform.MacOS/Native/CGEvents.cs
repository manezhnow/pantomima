using System.Runtime.InteropServices;

namespace Pantomima.Platform.MacOS.Native;

// Input: Quartz events (CGEvent), Text Input Sources and UCKeyTranslate for keyboard layouts, and the
// AX observer that reports AXEventProcessed (fact mac.input.event-processed). The rest of CF and AX
// is in CoreFoundation.cs and Accessibility.cs.
internal static unsafe partial class CGEvents
{
    private const string ApplicationServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    private const string CoreServices = "/System/Library/Frameworks/CoreServices.framework/CoreServices";

    // CGEventType
    internal const uint LeftMouseDown = 1;
    internal const uint LeftMouseUp = 2;
    internal const uint MouseMoved = 5;

    // CGEventField
    internal const uint MouseEventClickState = 1;
    internal const uint EventSourceUserData = 42;

    internal const uint HidEventTap = 0; // kCGHIDEventTap
    internal const uint LeftButton = 0; // kCGMouseButtonLeft

    [LibraryImport(ApplicationServices)]
    internal static partial IntPtr CGEventCreateKeyboardEvent(IntPtr source, ushort keyCode, [MarshalAs(UnmanagedType.U1)] bool keyDown);

    [LibraryImport(ApplicationServices)]
    internal static partial IntPtr CGEventCreateMouseEvent(IntPtr source, uint type, CG.CGPoint position, uint button);

    [LibraryImport(ApplicationServices)]
    internal static partial void CGEventSetFlags(IntPtr ev, ulong flags);

    [LibraryImport(ApplicationServices)]
    internal static partial void CGEventSetIntegerValueField(IntPtr ev, uint field, long value);

    [LibraryImport(ApplicationServices)]
    internal static partial void CGEventKeyboardSetUnicodeString(IntPtr ev, nuint length, char* text);

    [LibraryImport(ApplicationServices)]
    internal static partial void CGEventPostToPid(int pid, IntPtr ev);

    [LibraryImport(ApplicationServices)]
    internal static partial void CGEventPost(uint tap, IntPtr ev);

    // --- AX observer for AXEventProcessed ---------------------------------------------------------

    [LibraryImport(ApplicationServices)]
    internal static partial AXError AXObserverCreateWithInfoCallback(int pid, delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void> callback, out IntPtr observer);

    [LibraryImport(ApplicationServices)]
    internal static partial AXError AXObserverAddNotification(IntPtr observer, IntPtr element, IntPtr notification, IntPtr refcon);

    [LibraryImport(ApplicationServices)]
    internal static partial IntPtr AXObserverGetRunLoopSource(IntPtr observer);

    [LibraryImport(ApplicationServices)]
    internal static partial AXError AXUIElementCopyElementAtPosition(IntPtr application, float x, float y, out IntPtr element);

    [LibraryImport(CoreFoundation)]
    internal static partial int CFRunLoopRunInMode(IntPtr mode, double seconds, [MarshalAs(UnmanagedType.U1)] bool returnAfterSourceHandled);

    /// The exact 64-bit value of a CFNumber (CF.ToDouble would round serial numbers).
    [LibraryImport(CoreFoundation, EntryPoint = "CFNumberGetValue")]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool CFNumberGetInt64(IntPtr number, nint type, out long value);

    internal const nint NumberSInt64Type = 4; // kCFNumberSInt64Type

    // --- Text Input Sources (HIToolbox) and UCKeyTranslate -----------------------------------------

    [LibraryImport(Carbon)]
    internal static partial IntPtr TISCopyCurrentKeyboardLayoutInputSource();

    [LibraryImport(Carbon)]
    internal static partial IntPtr TISCopyCurrentASCIICapableKeyboardLayoutInputSource();

    [LibraryImport(Carbon)]
    internal static partial IntPtr TISGetInputSourceProperty(IntPtr source, IntPtr key);

    [LibraryImport(Carbon)]
    internal static partial byte LMGetKbdType();

    [LibraryImport(CoreServices)]
    internal static partial int UCKeyTranslate(IntPtr layout, ushort keyCode, ushort keyAction, uint modifierKeyState, uint keyboardType,
        uint keyTranslateOptions, ref uint deadKeyState, nuint maxStringLength, out nuint actualStringLength, char* unicodeString);

    internal const ushort KeyActionDisplay = 3; // kUCKeyActionDisplay
    internal const uint NoDeadKeys = 1; // kUCKeyTranslateNoDeadKeysMask
    internal const uint ShiftState = 0x02; // shiftKey >> 8

    private static readonly Lazy<IntPtr> CarbonLibrary = new(() => NativeLibrary.Load(Carbon));

    internal static readonly Lazy<IntPtr> InputSourceId = new(() => Export("kTISPropertyInputSourceID"));
    internal static readonly Lazy<IntPtr> UnicodeKeyLayoutData = new(() => Export("kTISPropertyUnicodeKeyLayoutData"));

    /// A CFStringRef constant that HIToolbox exports.
    private static IntPtr Export(string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(CarbonLibrary.Value, name));
}
