using System.Runtime.InteropServices;

namespace Pantomima.Platform.MacOS.Native;

/// CoreGraphics (window list, window images, the cursor position, the Screen Recording check) and
/// ImageIO. Posting input events lives with the keyboard and pointer, not here.
internal static partial class CG
{
    private const string Lib = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string ImageIO = "/System/Library/Frameworks/ImageIO.framework/ImageIO";

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct CGPoint(double X, double Y);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct CGRect(double X, double Y, double Width, double Height)
    {
        /// CGRectNull: with kCGWindowListOptionIncludingWindow, "the bounds of the window".
        public static CGRect Null => new(double.PositiveInfinity, double.PositiveInfinity, 0, 0);
    }

    internal const uint WindowListOptionOnScreenOnly = 1 << 0;
    internal const uint WindowListExcludeDesktopElements = 1 << 4;
    internal const uint WindowListOptionIncludingWindow = 1 << 3;
    internal const uint WindowImageBoundsIgnoreFraming = 1 << 0;

    [LibraryImport(Lib)] internal static partial IntPtr CGEventCreate(IntPtr source);
    [LibraryImport(Lib)] internal static partial CGPoint CGEventGetLocation(IntPtr evt);
    [LibraryImport(Lib)] internal static partial IntPtr CGWindowListCopyWindowInfo(uint option, uint relativeToWindow);
    [LibraryImport(Lib)] internal static partial IntPtr CGWindowListCreateImage(CGRect screenBounds, uint listOption, uint windowId, uint imageOption);
    [LibraryImport(Lib)] internal static partial nuint CGImageGetWidth(IntPtr image);
    [LibraryImport(Lib)] internal static partial nuint CGImageGetHeight(IntPtr image);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool CGPreflightScreenCaptureAccess();

    [LibraryImport(ImageIO)] internal static partial IntPtr CGImageDestinationCreateWithData(IntPtr data, IntPtr type, nint count, IntPtr options);
    [LibraryImport(ImageIO)] internal static partial void CGImageDestinationAddImage(IntPtr destination, IntPtr image, IntPtr properties);

    [LibraryImport(ImageIO)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool CGImageDestinationFinalize(IntPtr destination);

    internal static readonly IntPtr PngType = CF.Constant("public.png");

    // Keys of the window list dictionaries (CGWindow.h).
    internal static readonly IntPtr WindowOwnerPid = CF.Constant("kCGWindowOwnerPID");
    internal static readonly IntPtr WindowLayer = CF.Constant("kCGWindowLayer");
    internal static readonly IntPtr WindowNumber = CF.Constant("kCGWindowNumber");
    internal static readonly IntPtr WindowName = CF.Constant("kCGWindowName");
}
