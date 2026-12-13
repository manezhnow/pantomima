using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Platform.MacOS;

/// What one key of a keyboard layout types, as Text Input Sources and UCKeyTranslate tell it. The
/// real one reads the system's layout (<see cref="MacKeyLayouts"/>); tests give a table.
internal interface IKeyLayout
{
    /// The input source id, e.g. com.apple.keylayout.Russian.
    string Id { get; }

    /// The text the key with virtual key code `code` types, alone or with Shift; null when it types
    /// nothing (a dead key, a control character).
    string? Typed(ushort code, bool shift);
}

/// One key event pair to post: a virtual key code, the modifier flags of both events (fact
/// mac.input.event-flags: always set, never inherited) and, for text, the characters themselves.
internal readonly record struct KeyStroke(ushort Code, ulong Flags, string? Text);

/// Chords and text to key codes (rule 17 of ADR 0006, fact mac.input.layout). macOS key codes are
/// physical; what a key types depends on the layout. Pure: the layouts come in as arguments.
internal static class MacKeys
{
    internal const ulong Shift = 0x0002_0000; // kCGEventFlagMaskShift
    internal const ulong Control = 0x0004_0000; // kCGEventFlagMaskControl
    internal const ulong Option = 0x0008_0000; // kCGEventFlagMaskAlternate
    internal const ulong Command = 0x0010_0000; // kCGEventFlagMaskCommand

    internal const ushort Return = 36;
    internal const ushort Tab = 48;

    /// The keys that type characters on every Apple layout (kVK_ANSI_A = 0 to kVK_ANSI_Grave = 50,
    /// kVK_ISO_Section = 10 included), the main block before the keypad: searched in code order so a
    /// digit is found on the top row, never on the keypad.
    private static readonly ushort[] TypingKeys = [.. Enumerable.Range(0, 51).Where(c => c is not (Return or Tab or 49)).Select(c => (ushort)c), 49];

    /// The chord's key and flags. Letters and digits name the key by its label on the layout that
    /// shortcuts use: the ASCII-capable layout, which is the current one on AZERTY (`A` is the key that
    /// types "a" there, code 12) and US or ABC under a Cyrillic one (fact mac.input.ascii-capable-layout).
    public static KeyStroke Chord(Chord chord, IKeyLayout shortcuts)
    {
        ArgumentNullException.ThrowIfNull(chord);
        return new KeyStroke(Code(chord.Key, shortcuts), Flags(chord.Modifiers), null);
    }

    public static ulong Flags(KeyModifiers m)
    {
        if (m.HasFlag(KeyModifiers.Mod)) throw new ArgumentException("the engine resolves Mod before the adapter", nameof(m));
        ulong flags = 0;
        if (m.HasFlag(KeyModifiers.Shift)) flags |= Shift;
        if (m.HasFlag(KeyModifiers.Control)) flags |= Control;
        if (m.HasFlag(KeyModifiers.Alt)) flags |= Option;
        if (m.HasFlag(KeyModifiers.Meta)) flags |= Command;
        return flags;
    }

    public static ushort Code(Key key, IKeyLayout shortcuts)
    {
        ArgumentNullException.ThrowIfNull(shortcuts);
        if (Named(key) is { } named) return named;
        var label = key switch
        {
            >= Key.A and <= Key.Z => (char)('a' + (key - Key.A)),
            >= Key.D0 and <= Key.D9 => (char)('0' + (key - Key.D0)),
            _ => throw new PlatformException(PlatformFailure.Unsupported, $"key {key} has no key code on macOS"),
        };
        var text = label.ToString();
        // Unshifted first: on AZERTY the key labelled 1 types "&", and "1" only with Shift.
        foreach (var shift in new[] { false, true })
        {
            foreach (var code in TypingKeys)
            {
                if (string.Equals(shortcuts.Typed(code, shift), text, StringComparison.OrdinalIgnoreCase)) return code;
            }
        }
        return Ansi(label); // a layout without Latin letters at all: the US position
    }

    /// One character of text on the current layout: its key, with Shift when the layout needs it, and
    /// the character itself in the event so it arrives whatever the key would type (C, fact
    /// mac.input.layout). A character the layout has no plain or Shift key for goes with key code 0
    /// and its text only. Line breaks and tabs go as the Return and Tab keys, without text.
    public static KeyStroke Character(string ch, IKeyLayout current)
    {
        ArgumentException.ThrowIfNullOrEmpty(ch);
        ArgumentNullException.ThrowIfNull(current);
        switch (ch)
        {
            case "\n" or "\r":
                return new KeyStroke(Return, 0, null);
            case "\t":
                return new KeyStroke(Tab, 0, null);
        }
        foreach (var shift in new[] { false, true })
        {
            foreach (var code in TypingKeys)
            {
                if (string.Equals(current.Typed(code, shift), ch, StringComparison.Ordinal)) return new KeyStroke(code, shift ? Shift : 0, ch);
            }
        }
        return new KeyStroke(0, 0, ch);
    }

    /// Text split into what one key event carries: a character, or a surrogate pair, or "\r\n" as one
    /// line break.
    public static IEnumerable<string> Characters(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                yield return text.Substring(i++, 2);
            }
            else if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
                yield return "\n";
            }
            else
            {
                yield return text[i].ToString();
            }
        }
    }

    /// Keys that type no character: the same physical key on every layout (Events.h, kVK_*).
    private static ushort? Named(Key key) => key switch
    {
        Key.Enter => Return,
        Key.Tab => Tab,
        Key.Space => 49,
        Key.Backspace => 51,
        Key.Escape => 53,
        Key.Delete => 117, // kVK_ForwardDelete
        Key.Home => 115,
        Key.End => 119,
        Key.PageUp => 116,
        Key.PageDown => 121,
        Key.ArrowLeft => 123,
        Key.ArrowRight => 124,
        Key.ArrowDown => 125,
        Key.ArrowUp => 126,
        >= Key.F1 and <= Key.F20 => FunctionKeys[key - Key.F1],
        Key.Insert or (>= Key.F21 and <= Key.F24) => throw new PlatformException(PlatformFailure.Unsupported, $"a Mac keyboard has no {key} key"),
        _ => null,
    };

    private static readonly ushort[] FunctionKeys = [122, 120, 99, 118, 96, 97, 98, 100, 101, 109, 103, 111, 105, 107, 113, 106, 64, 79, 80, 90];

    /// kVK_ANSI_* codes of the US layout.
    private static ushort Ansi(char c) => c switch
    {
        'a' => 0,
        's' => 1,
        'd' => 2,
        'f' => 3,
        'h' => 4,
        'g' => 5,
        'z' => 6,
        'x' => 7,
        'c' => 8,
        'v' => 9,
        'b' => 11,
        'q' => 12,
        'w' => 13,
        'e' => 14,
        'r' => 15,
        'y' => 16,
        't' => 17,
        '1' => 18,
        '2' => 19,
        '3' => 20,
        '4' => 21,
        '6' => 22,
        '5' => 23,
        '9' => 25,
        '7' => 26,
        '8' => 28,
        '0' => 29,
        'o' => 31,
        'u' => 32,
        'i' => 34,
        'p' => 35,
        'l' => 37,
        'j' => 38,
        'k' => 40,
        'n' => 45,
        'm' => 46,
        _ => throw new ArgumentOutOfRangeException(nameof(c), c, "not a letter or digit"),
    };
}
