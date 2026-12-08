using System.Runtime.InteropServices;

namespace Pantomima.Platform.MacOS.Native;

/// CoreGraphics, ImageIO and libc calls.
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

    internal const uint WindowListOptionIncludingWindow = 1 << 3;
    internal const uint WindowImageBoundsIgnoreFraming = 1 << 0;

    [LibraryImport(Lib)] internal static partial IntPtr CGEventCreate(IntPtr source);
    [LibraryImport(Lib)] internal static partial CGPoint CGEventGetLocation(IntPtr evt);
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
}

internal static partial class LibC
{
    internal const int SIGTERM = 15;

    [LibraryImport("libc", SetLastError = true)]
    internal static partial int kill(int pid, int signal);
}
