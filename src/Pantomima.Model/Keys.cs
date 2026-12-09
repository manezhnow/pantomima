namespace Pantomima.Model;

/// A key of a chord, named by its label in shortcuts, never by the character the current layout
/// types (ADR 0006, rule 17). `Control+A` is select-all on the US, AZERTY and Russian layouts
/// alike, although the key types "a", "a" and "ф" there. The adapter finds the physical key: Windows
/// sends the virtual key (VK_A) with the scan code the window's layout gives it.
public enum Key
{
    A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
    F13, F14, F15, F16, F17, F18, F19, F20, F21, F22, F23, F24,
    Enter, Tab, Escape, Backspace, Delete, Insert, Space,
    Home, End, PageUp, PageDown,
    ArrowLeft, ArrowUp, ArrowRight, ArrowDown,
}

/// Modifiers of a chord. `Mod` is the platform's shortcut modifier (Control on Windows, Command on
/// macOS); the engine replaces it before the chord reaches an adapter.
[Flags]
public enum KeyModifiers
{
    None = 0,
    Control = 1 << 0,
    Shift = 1 << 1,
    Alt = 1 << 2,
    Meta = 1 << 3,
    Mod = 1 << 4,
}

/// Modifiers held while one key is pressed: `Control+Shift+ArrowLeft`, `Mod+S`, `Enter`.
public sealed record Chord(KeyModifiers Modifiers, Key Key)
{
    private static readonly Dictionary<string, KeyModifiers> ModifierNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Control"] = KeyModifiers.Control,
        ["Ctrl"] = KeyModifiers.Control,
        ["Shift"] = KeyModifiers.Shift,
        ["Alt"] = KeyModifiers.Alt,
        ["Option"] = KeyModifiers.Alt,
        ["Meta"] = KeyModifiers.Meta,
        ["Cmd"] = KeyModifiers.Meta,
        ["Command"] = KeyModifiers.Meta,
        ["Win"] = KeyModifiers.Meta,
        ["Mod"] = KeyModifiers.Mod,
        ["ControlOrMeta"] = KeyModifiers.Mod,
    };

    private static readonly Dictionary<string, Key> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Enter"] = Key.Enter,
        ["Return"] = Key.Enter,
        ["Tab"] = Key.Tab,
        ["Escape"] = Key.Escape,
        ["Esc"] = Key.Escape,
        ["Backspace"] = Key.Backspace,
        ["Delete"] = Key.Delete,
        ["Insert"] = Key.Insert,
        ["Space"] = Key.Space,
        ["Home"] = Key.Home,
        ["End"] = Key.End,
        ["PageUp"] = Key.PageUp,
        ["PageDown"] = Key.PageDown,
        ["ArrowLeft"] = Key.ArrowLeft,
        ["ArrowUp"] = Key.ArrowUp,
        ["ArrowRight"] = Key.ArrowRight,
        ["ArrowDown"] = Key.ArrowDown,
    };

    /// The key names `Parse` accepts, for error messages and docs.
    public const string Grammar =
        "modifiers (Control, Shift, Alt, Meta, Mod) and one key joined with '+': a Latin letter A-Z, a digit 0-9, " +
        "F1-F24, Enter, Tab, Escape, Backspace, Delete, Insert, Space, Home, End, PageUp, PageDown, ArrowLeft, ArrowUp, ArrowRight, ArrowDown";

    /// Parses a chord. A letter names its key, with or without Shift (`A` is the A key, not Shift+A).
    /// Anything else, a Cyrillic letter or punctuation included, is invalid params: text goes through
    /// `type`, which translates characters through the layout.
    public static Chord Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidParamsException("key is empty; " + Grammar);
        var parts = text.Split('+');
        if (parts.Any(p => p.Length == 0)) throw new InvalidParamsException($"key \"{text}\" has an empty part; " + Grammar);
        var mods = KeyModifiers.None;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (!ModifierNames.TryGetValue(parts[i], out var m))
                throw new InvalidParamsException($"key \"{text}\": \"{parts[i]}\" is not a modifier; " + Grammar);
            mods |= m;
        }
        var last = parts[^1];
        if (ModifierNames.ContainsKey(last))
            throw new InvalidParamsException($"key \"{text}\" ends with a modifier; " + Grammar);
        return new Chord(mods, KeyOf(last) ?? throw new InvalidParamsException(
            $"key \"{text}\": \"{last}\" is not a key name; {Grammar}. Keys are named by their Latin label on every layout; to enter text, use type"));
    }

    private static Key? KeyOf(string name)
    {
        if (name.Length == 1)
        {
            var c = name[0];
            if (c is >= 'a' and <= 'z') return Key.A + (c - 'a');
            if (c is >= 'A' and <= 'Z') return Key.A + (c - 'A');
            if (c is >= '0' and <= '9') return Key.D0 + (c - '0');
            return null;
        }
        if (NamedKeys.TryGetValue(name, out var k)) return k;
        if (name.Length is 2 or 3 && name[0] is 'F' or 'f'
            && int.TryParse(name.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var f)
            && f is >= 1 and <= 24)
            return Key.F1 + (f - 1);
        return null;
    }

    public override string ToString()
    {
        var parts = new List<string>(5);
        foreach (var m in new[] { KeyModifiers.Mod, KeyModifiers.Control, KeyModifiers.Alt, KeyModifiers.Shift, KeyModifiers.Meta })
            if (Modifiers.HasFlag(m)) parts.Add(m.ToString());
        parts.Add(Key switch
        {
            >= Key.D0 and <= Key.D9 => ((char)('0' + (Key - Key.D0))).ToString(),
            _ => Key.ToString(),
        });
        return string.Join("+", parts);
    }
}
