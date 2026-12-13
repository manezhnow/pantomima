using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Platform.Windows.Native;

namespace Pantomima.Platform.Windows;

/// Keyboard input through SendInput (rules 16 and 17 of ADR 0006). Every batch goes only to the window
/// the engine confirmed: right before it the foreground window is compared with it, and a mismatch is
/// NotFocused with nothing more sent. Keys are virtual keys with the scan code of that window's layout
/// (fact win.input.layout); text goes character by character through the same layout, with
/// KEYEVENTF_UNICODE for characters the layout lacks.
internal sealed unsafe class WindowsKeyboard : IKeyboard
{
    public void Press(NodeId window, Chord chord, Budget b)
    {
        ArgumentNullException.ThrowIfNull(chord);
        var hwnd = Hwnd(window);
        var hkl = Layout(hwnd);
        var mods = Modifiers(chord.Modifiers);
        var inputs = new List<User32.INPUT>(2 * mods.Count + 2);
        foreach (var m in mods) inputs.Add(Key(m, hkl, up: false));
        inputs.Add(Key(Vk(chord.Key), hkl, up: false));
        inputs.Add(Key(Vk(chord.Key), hkl, up: true));
        for (var i = mods.Count - 1; i >= 0; i--) inputs.Add(Key(mods[i], hkl, up: true));
        RequireFocus(hwnd);
        Send(inputs);
    }

    public void Type(NodeId window, string text, Budget b)
    {
        ArgumentNullException.ThrowIfNull(text);
        var hwnd = Hwnd(window);
        var until = Environment.TickCount64 + (long)b.Remaining.TotalMilliseconds;
        for (var i = 0; i < text.Length; i++)
        {
            if (i > 0) Settle(hwnd, until, i, text.Length);
            RequireFocus(hwnd);
            var hkl = Layout(hwnd); // the user (or the app) may switch layouts between characters
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length)
            {
                Send([Unicode(text[i], up: false), Unicode(text[i + 1], up: false), Unicode(text[i], up: true), Unicode(text[i + 1], up: true)]);
                i++;
                continue;
            }
            Send(Character(text[i], hkl));
        }
    }

    /// Waits until the window's thread has taken the keys sent so far, so that the next character
    /// is not queued behind them. Fact win.input.packet-order: a VK_PACKET key-down that the app has not
    /// yet translated may come out as a later packet's character when that one is already queued
    /// ("abc" typed as "cbc" while the app was busy), and WPF reorders characters sent in one go (fact
    /// win.input.typing-pacing). WM_NULL is answered only when the thread next reads its queue, so a
    /// busy app holds the typing back instead of being overrun.
    private static void Settle(IntPtr hwnd, long until, int sent, int total)
    {
        // pacing: win.input.typing-pacing (SendInput returns before the keys reach the window's queue)
        Thread.Sleep(5);
        var left = until - Environment.TickCount64;
        if (left <= 0 || User32.SendMessageTimeoutW(hwnd, User32.WM_NULL, 0, 0, User32.SMTO_ABORTIFHUNG, (uint)Math.Min(left, uint.MaxValue), out _) == 0)
            throw new PlatformException(PlatformFailure.Busy,
                $"the app did not take the keys in time: {sent} of {total} characters were sent",
                "the app's UI thread is busy or hung; the characters already sent stay typed");
    }

    /// A character as the keys that type it on layout `hkl`, or as Unicode input when no plain or
    /// Shift key of the layout types it (AltGr characters go as Unicode too: Ctrl+Alt is a shortcut in
    /// some apps).
    private static List<User32.INPUT> Character(char c, IntPtr hkl)
    {
        ushort vk;
        var shift = false;
        switch (c)
        {
            case '\n' or '\r':
                vk = 0x0D;
                break;
            case '\t':
                vk = 0x09;
                break;
            default:
                var scan = User32.VkKeyScanExW(c, hkl);
                var state = (scan >> 8) & 0xFF;
                if (scan == -1 || (state & ~1) != 0) return [Unicode(c, up: false), Unicode(c, up: true)];
                vk = (ushort)(scan & 0xFF);
                shift = (state & 1) != 0;
                break;
        }
        var inputs = new List<User32.INPUT>(4);
        if (shift) inputs.Add(Key(VkShift, hkl, up: false));
        inputs.Add(Key(vk, hkl, up: false));
        inputs.Add(Key(vk, hkl, up: true));
        if (shift) inputs.Add(Key(VkShift, hkl, up: true));
        return inputs;
    }

    private const ushort VkShift = 0x10;
    private const ushort VkControl = 0x11;
    private const ushort VkMenu = 0x12;
    private const ushort VkLWin = 0x5B;

    private static List<ushort> Modifiers(KeyModifiers m)
    {
        if (m.HasFlag(KeyModifiers.Mod)) throw new ArgumentException("the engine resolves Mod before the adapter", nameof(m));
        var list = new List<ushort>(4);
        if (m.HasFlag(KeyModifiers.Control)) list.Add(VkControl);
        if (m.HasFlag(KeyModifiers.Alt)) list.Add(VkMenu);
        if (m.HasFlag(KeyModifiers.Shift)) list.Add(VkShift);
        if (m.HasFlag(KeyModifiers.Meta)) list.Add(VkLWin);
        return list;
    }

    /// Virtual keys name keys by their shortcut label on every layout: VK_A is the key labelled A on
    /// AZERTY and the key that types ф on the Russian layout, which is what Control+A means there.
    private static ushort Vk(Model.Key k) => k switch
    {
        >= Model.Key.A and <= Model.Key.Z => (ushort)(0x41 + (k - Model.Key.A)),
        >= Model.Key.D0 and <= Model.Key.D9 => (ushort)(0x30 + (k - Model.Key.D0)),
        >= Model.Key.F1 and <= Model.Key.F24 => (ushort)(0x70 + (k - Model.Key.F1)),
        Model.Key.Enter => 0x0D,
        Model.Key.Tab => 0x09,
        Model.Key.Escape => 0x1B,
        Model.Key.Backspace => 0x08,
        Model.Key.Space => 0x20,
        Model.Key.PageUp => 0x21,
        Model.Key.PageDown => 0x22,
        Model.Key.End => 0x23,
        Model.Key.Home => 0x24,
        Model.Key.ArrowLeft => 0x25,
        Model.Key.ArrowUp => 0x26,
        Model.Key.ArrowRight => 0x27,
        Model.Key.ArrowDown => 0x28,
        Model.Key.Insert => 0x2D,
        Model.Key.Delete => 0x2E,
        _ => throw new PlatformException(PlatformFailure.Unsupported, $"key {k} has no virtual key in this adapter"),
    };

    /// Fact win.input.extended-keys: without the flag, Num Lock turns Shift+arrows into keypad keys.
    private static bool Extended(ushort vk) => vk is >= 0x21 and <= 0x28 or 0x2D or 0x2E or VkLWin;

    private static User32.INPUT Key(ushort vk, IntPtr hkl, bool up) => new()
    {
        type = User32.INPUT_KEYBOARD,
        ki = new User32.KEYBDINPUT
        {
            wVk = vk,
            wScan = (ushort)User32.MapVirtualKeyExW(vk, User32.MAPVK_VK_TO_VSC, hkl),
            dwFlags = (Extended(vk) ? User32.KEYEVENTF_EXTENDEDKEY : 0) | (up ? User32.KEYEVENTF_KEYUP : 0),
        },
    };

    private static User32.INPUT Unicode(char c, bool up) => new()
    {
        type = User32.INPUT_KEYBOARD,
        ki = new User32.KEYBDINPUT { wScan = c, dwFlags = User32.KEYEVENTF_UNICODE | (up ? User32.KEYEVENTF_KEYUP : 0) },
    };

    private static void Send(List<User32.INPUT> inputs)
    {
        var array = inputs.ToArray();
        uint sent;
        fixed (User32.INPUT* p = array) sent = User32.SendInput((uint)array.Length, p, sizeof(User32.INPUT));
        if (sent != array.Length)
            throw new PlatformException(PlatformFailure.PermissionDenied,
                $"SendInput sent {sent} of {array.Length} events",
                "input is blocked: no interactive desktop (fact win.session.interactive) or a target with a higher integrity level (UIPI)");
    }

    /// The window's keyboard layout: that of the thread that owns it.
    private static IntPtr Layout(IntPtr hwnd) => User32.GetKeyboardLayout(User32.GetWindowThreadProcessId(hwnd, out _));

    private static void RequireFocus(IntPtr hwnd)
    {
        var front = User32.GetForegroundWindow();
        if (front != hwnd)
            throw new PlatformException(PlatformFailure.NotFocused,
                $"window 0x{hwnd:x} lost the keyboard focus to window 0x{front:x}; the rest of the keys were not sent");
    }

    private static IntPtr Hwnd(NodeId window) =>
        window is WindowNodeId w ? w.Handle : throw new ArgumentException("not a window of this adapter", nameof(window));
}
