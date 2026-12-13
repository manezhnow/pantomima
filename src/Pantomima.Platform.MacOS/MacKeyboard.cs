using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;
using static Pantomima.Platform.MacOS.Native.CGEvents;

namespace Pantomima.Platform.MacOS;

/// What the input classes need from the AX side of the adapter: which app a window belongs to, and
/// whether it still has the keyboard focus. MacPlatform answers both from its own tree.
internal interface IWindowFocus
{
    /// The pid of the app that owns this window.
    int Pid(NodeId window);

    /// Whether this window is the focused window of the frontmost app now. Null: the system did not
    /// answer in time (AXFocusedApplication -25204, fact mac.ax.focused-application).
    bool? HasFocus(NodeId window);
}

/// Keyboard input through Quartz events (rules 16 and 17 of ADR 0006). Events are posted to the
/// window's process (CGEventPostToPid), so no key reaches another app even if the focus moves; before
/// each chord and each character the window must still have the focus, or the rest is not sent
/// (NotFocused). Every event sets its flags (fact mac.input.event-flags) and carries a serial number;
/// the next one goes only once the app has reported the last as handled (fact
/// mac.input.event-processed), instead of fixed pauses. Chords name keys by their label on the
/// shortcut layout, text goes through the current layout with its characters in the events (fact
/// mac.input.layout).
internal sealed unsafe class MacKeyboard(IWindowFocus windows, Func<InputConfirmation> confirmations, MacThread thread) : IKeyboard
{
    /// When the last key went (Environment.TickCount64), for fact mac.menu.click-after-key.
    internal long LastKeyAt { get; private set; } = long.MinValue;

    public void Press(NodeId window, Chord chord, Budget b) => thread.Run(() =>
    {
        var pid = windows.Pid(window);
        var stroke = MacKeys.Chord(chord, MacKeyLayouts.Shortcuts());
        RequireFocus(window);
        Post(pid, stroke, b);
    });

    public void Type(NodeId window, string text, Budget b) => thread.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(text);
        var pid = windows.Pid(window);
        foreach (var ch in MacKeys.Characters(text))
        {
            RequireFocus(window);
            Post(pid, MacKeys.Character(ch, MacKeyLayouts.Current()), b); // the layout may change between characters
        }
    });

    /// Key down and key up, then the wait for the key up to be handled.
    private void Post(int pid, KeyStroke stroke, Budget b)
    {
        var confirmation = confirmations();
        confirmation.Watch(pid);
        var last = 0L;
        foreach (var down in new[] { true, false })
        {
            var ev = CGEventCreateKeyboardEvent(IntPtr.Zero, stroke.Code, down);
            if (ev == 0) throw new PlatformException(PlatformFailure.Other, "CGEventCreateKeyboardEvent failed");
            try
            {
                CGEventSetFlags(ev, stroke.Flags);
                if (stroke.Text is { } text)
                {
                    fixed (char* chars = text) CGEventKeyboardSetUnicodeString(ev, (nuint)text.Length, chars);
                }
                last = confirmation.Next();
                CGEventSetIntegerValueField(ev, EventSourceUserData, last);
                CGEventPostToPid(pid, ev);
            }
            finally
            {
                CF.CFRelease(ev);
            }
        }
        LastKeyAt = Environment.TickCount64;
        confirmation.Wait(pid, last, b);
    }

    private void RequireFocus(NodeId window)
    {
        if (windows.HasFocus(window) is false)
            throw new PlatformException(PlatformFailure.NotFocused, "the window lost the keyboard focus; the rest of the keys were not sent");
    }
}
