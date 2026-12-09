namespace Pantomima.Ports;

/// Why a port call failed. The only exception an adapter lets out (ADR 0006); it wraps the rest in Other.

public enum PlatformFailure
{
    /// The app did not answer in time (UIA_E_TIMEOUT, kAXErrorCannotComplete): retry until the deadline.
    Busy,

    /// The element no longer exists.
    Gone,

    /// The element has no semantic route for the action; the engine may fall back to the pointer.
    NoSemanticRoute,

    /// The element has the route but refuses it now (read-only value, disabled pattern).
    NotActionable,

    /// No such process.
    AppNotFound,

    /// The platform cannot do this at all (unsupported OS feature).
    Unsupported,

    /// The OS refused: Accessibility or Screen Recording on macOS, UIPI on Windows.
    PermissionDenied,

    /// The target is outside every visible area and cannot be acted on now.
    OffScreen,

    /// The asked option does not exist (a combobox item, a menu entry).
    NoSuchOption,

    /// A launch reached an app that was running before it (a single-instance app the user opened):
    /// the driver does not own it and never takes it (rule 18).
    AlreadyRunning,

    /// Keyboard input refused: the window it was meant for does not have the keyboard focus.
    NotFocused,

    /// Anything else the OS reported.
    Other,
}

public sealed class PlatformException : Exception
{
    public PlatformException(PlatformFailure failure, string message, string? hint = null, Exception? inner = null)
        : base(message, inner)
    {
        Failure = failure;
        Hint = hint;
    }

    public PlatformException() : this(PlatformFailure.Other, "platform error") { }

    public PlatformException(string message) : this(PlatformFailure.Other, message) { }

    public PlatformException(string message, Exception inner) : this(PlatformFailure.Other, message, null, inner) { }

    public PlatformFailure Failure { get; }
    public string? Hint { get; }
}
