using System.Collections.Concurrent;
using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;
using static Pantomima.Platform.MacOS.Native.CGEvents;

namespace Pantomima.Platform.MacOS;

/// The system's keyboard layouts through Text Input Sources (fact mac.input.layout). The input
/// source is system-wide on macOS and may change between two characters, so it is read on every
/// call; what each key of a layout types is read once per layout and kept.
/// Fact mac.input.tis-any-thread: TIS and UCKeyTranslate answer off the main thread (macOS 15 and 26).
internal static unsafe class MacKeyLayouts
{
    private static readonly ConcurrentDictionary<string, TableLayout> Tables = new(StringComparer.Ordinal);

    /// The layout typing goes through now.
    public static IKeyLayout Current() => Read(TISCopyCurrentKeyboardLayoutInputSource());

    /// The layout shortcuts are matched on: the current one when it types Latin letters (AZERTY,
    /// QWERTZ), else the ASCII-capable one the system keeps for it (US or ABC under Russian).
    /// Fact mac.input.ascii-capable-layout.
    public static IKeyLayout Shortcuts() => Read(TISCopyCurrentASCIICapableKeyboardLayoutInputSource());

    private static TableLayout Read(IntPtr source)
    {
        if (source == 0) throw new PlatformException(PlatformFailure.Other, "Text Input Sources returned no keyboard layout");
        try
        {
            var id = CF.ToStringOrNull(TISGetInputSourceProperty(source, InputSourceId.Value)) ?? "unknown";
            return Tables.GetOrAdd(id, _ => Build(id, source));
        }
        finally
        {
            CF.CFRelease(source);
        }
    }

    private static TableLayout Build(string id, IntPtr source)
    {
        var data = TISGetInputSourceProperty(source, UnicodeKeyLayoutData.Value);
        if (data == 0)
            throw new PlatformException(PlatformFailure.Unsupported, $"keyboard layout {id} has no Unicode key layout (an input method, not a layout)");
        var layout = CF.CFDataGetBytePtr(data);
        var kind = LMGetKbdType();
        var plain = new string?[128];
        var shifted = new string?[128];
        var buffer = stackalloc char[8];
        for (ushort code = 0; code < 128; code++)
        {
            plain[code] = Translate(layout, code, 0, kind, buffer);
            shifted[code] = Translate(layout, code, ShiftState, kind, buffer);
        }
        return new TableLayout(id, plain, shifted);
    }

    private static string? Translate(IntPtr layout, ushort code, uint modifiers, byte kind, char* buffer)
    {
        uint dead = 0;
        var status = UCKeyTranslate(layout, code, KeyActionDisplay, modifiers, kind, NoDeadKeys, ref dead, 8, out var length, buffer);
        if (status != 0 || length == 0) return null;
        var text = new string(buffer, 0, (int)length);
        return text.Any(char.IsControl) ? null : text;
    }
}

/// A layout as a table of what each key types, plain and with Shift. Tests build these by hand.
internal sealed class TableLayout(string id, string?[] plain, string?[] shifted) : IKeyLayout
{
    public string Id { get; } = id;

    public string? Typed(ushort code, bool shift)
    {
        var table = shift ? shifted : plain;
        return code < table.Length ? table[code] : null;
    }
}
