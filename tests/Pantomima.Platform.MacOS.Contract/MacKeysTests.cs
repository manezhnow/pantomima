using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Platform.MacOS.Contract;

/// Chords and text to macOS key codes on given layouts (rule 17): pure, runs on any OS. The tables
/// are what TIS and UCKeyTranslate report on macOS 15 and 26 (probe of 10 December 2026, keys 0-50).
[TestFixture]
public sealed class MacKeysTests
{
    // kVK_ANSI codes of the main block on the US layout.
    private const string UsPlain = "asdfhgzxc§vbqweryt123465=97-80]ou[ip\rlj'k;\\,/nm.\t `";
    private const string UsShifted = "ASDFHGZXC±VBQWERYT!@#$^%+(&_*)}OU{IP\rLJ\"K:|<?NM>\t ~";
    private const string FrPlain = "qsdfhgwxc@vbazerty&é\"'§(-çè)!à$ou^ip\rljùkm`;=n,:\t <";
    private const string FrShifted = "QSDFHGWXC#VBAZERTY123465_97°80*OU¨IP\rLJ%KM£.+N?/\t >";
    private const string RuPlain = "фыварпячсм]ийцукне123465=97-80ъщгхшз\rдоэлжёб/тью\t ]";
    private const string RuShifted = "ФЫВАРПЯЧСМ[ИЙЦУКНЕ!\"№%,:+(._;)ЪЩГХШЗ\rДОЭЛЖЁБ?ТЬЮ\t [";

    private static TableLayout Layout(string id, string plain, string shifted) =>
        new(id, Column(plain), Column(shifted));

    private static string?[] Column(string keys)
    {
        var column = new string?[128];
        for (var i = 0; i < keys.Length; i++) column[i] = keys[i] is '\r' or '\t' || (keys[i] == ' ' && i != 49) ? null : keys[i].ToString();
        return column;
    }

    private static readonly TableLayout Us = Layout("com.apple.keylayout.US", UsPlain, UsShifted);
    private static readonly TableLayout French = Layout("com.apple.keylayout.French", FrPlain, FrShifted);
    private static readonly TableLayout Russian = Layout("com.apple.keylayout.Russian", RuPlain, RuShifted);

    [Test]
    public void The_tables_match_the_probe()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Us.Typed(12, false), Is.EqualTo("q"));
            Assert.That(French.Typed(12, false), Is.EqualTo("a"));
            Assert.That(French.Typed(18, false), Is.EqualTo("&"));
            Assert.That(French.Typed(18, true), Is.EqualTo("1"));
            Assert.That(Russian.Typed(0, false), Is.EqualTo("ф"));
            Assert.That(Russian.Typed(41, true), Is.EqualTo("Ж"));
        });
    }

    [Test]
    public void Command_A_is_the_key_labelled_A_on_the_shortcut_layout()
    {
        var chord = new Chord(KeyModifiers.Meta, Key.A);
        Assert.Multiple(() =>
        {
            Assert.That(MacKeys.Chord(chord, Us), Is.EqualTo(new KeyStroke(0, MacKeys.Command, null)));
            Assert.That(MacKeys.Chord(chord, French).Code, Is.EqualTo(12), "AZERTY: A is where Q is on US (D sent Cmd+Q here)");
            Assert.That(MacKeys.Chord(new Chord(KeyModifiers.Meta, Key.Q), French).Code, Is.EqualTo(0));
            Assert.That(MacKeys.Chord(new Chord(KeyModifiers.Meta, Key.D1), French).Code, Is.EqualTo(18), "the key labelled 1 types it with Shift on AZERTY");
            Assert.That(MacKeys.Chord(chord, Russian).Code, Is.EqualTo(0), "no Latin letters at all: the US position");
        });
    }

    [Test]
    public void Modifiers_become_flags_and_Mod_never_reaches_the_adapter()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MacKeys.Flags(KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta),
                Is.EqualTo(MacKeys.Control | MacKeys.Shift | MacKeys.Option | MacKeys.Command));
            Assert.That(MacKeys.Flags(KeyModifiers.None), Is.Zero, "flags are set on every event, zero included (fact mac.input.event-flags)");
            Assert.Throws<ArgumentException>(() => MacKeys.Flags(KeyModifiers.Mod));
        });
    }

    [Test]
    public void Named_keys_are_physical()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MacKeys.Code(Key.Enter, French), Is.EqualTo(36));
            Assert.That(MacKeys.Code(Key.Escape, Russian), Is.EqualTo(53));
            Assert.That(MacKeys.Code(Key.Delete, Us), Is.EqualTo(117));
            Assert.That(MacKeys.Code(Key.F12, Us), Is.EqualTo(111));
            Assert.That(MacKeys.Code(Key.F13, Us), Is.EqualTo(105));
            Assert.That(MacKeys.Code(Key.F20, Us), Is.EqualTo(90));
            Assert.That(MacKeys.Code(Key.ArrowUp, Us), Is.EqualTo(126));
            Assert.That(Assert.Throws<PlatformException>(() => MacKeys.Code(Key.Insert, Us))!.Failure, Is.EqualTo(PlatformFailure.Unsupported));
            Assert.That(Assert.Throws<PlatformException>(() => MacKeys.Code(Key.F21, Us))!.Failure, Is.EqualTo(PlatformFailure.Unsupported));
        });
    }

    [Test]
    public void Text_goes_through_the_current_layout_with_its_characters()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MacKeys.Character("ы", Russian), Is.EqualTo(new KeyStroke(1, 0, "ы")));
            Assert.That(MacKeys.Character("Ф", Russian), Is.EqualTo(new KeyStroke(0, MacKeys.Shift, "Ф")));
            Assert.That(MacKeys.Character("a", Russian), Is.EqualTo(new KeyStroke(0, 0, "a")), "not on the layout: Unicode only");
            Assert.That(MacKeys.Character("a", French), Is.EqualTo(new KeyStroke(12, 0, "a")));
            Assert.That(MacKeys.Character("1", French), Is.EqualTo(new KeyStroke(18, MacKeys.Shift, "1")));
            Assert.That(MacKeys.Character("1", Us), Is.EqualTo(new KeyStroke(18, 0, "1")), "the top row, not the keypad");
            Assert.That(MacKeys.Character(" ", Us), Is.EqualTo(new KeyStroke(49, 0, " ")));
            Assert.That(MacKeys.Character("\n", Us), Is.EqualTo(new KeyStroke(MacKeys.Return, 0, null)));
            Assert.That(MacKeys.Character("\t", Us), Is.EqualTo(new KeyStroke(MacKeys.Tab, 0, null)));
        });
    }

    [Test]
    public void Text_splits_into_characters_surrogate_pairs_and_line_breaks()
    {
        Assert.That(MacKeys.Characters("a😀\r\nb\rж").ToList(), Is.EqualTo(new[] { "a", "😀", "\n", "b", "\r", "ж" }));
        Assert.That(MacKeys.Character("😀", Us), Is.EqualTo(new KeyStroke(0, 0, "😀")));
    }
}
