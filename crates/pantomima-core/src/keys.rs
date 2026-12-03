//! Key chords such as `Mod+Shift+S`, parsed once for every backend (ADR 0005).
//!
//! A backend maps a [`Chord`] to its platform's key codes; it never parses the string.

/// Which real modifier `Mod` stands for on a platform.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ModKey {
    /// Windows and Linux.
    Control,
    /// macOS: Command.
    Meta,
}

/// Modifiers held while the key is pressed.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Modifiers {
    pub control: bool,
    pub shift: bool,
    /// Alt, or Option on macOS.
    pub alt: bool,
    /// Command on macOS, the Windows key or Super elsewhere.
    pub meta: bool,
}

impl Modifiers {
    pub fn any(&self) -> bool {
        self.control || self.shift || self.alt || self.meta
    }
}

/// Keys with a name, as chords spell them (`Enter`, `ArrowLeft`, `F5`).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum NamedKey {
    Enter,
    Tab,
    Escape,
    Backspace,
    Delete,
    Insert,
    Space,
    Home,
    End,
    PageUp,
    PageDown,
    ArrowLeft,
    ArrowUp,
    ArrowRight,
    ArrowDown,
    ContextMenu,
    /// `F1` to `F24`.
    F(u8),
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Key {
    Named(NamedKey),
    /// One character. With a modifier, an ASCII letter is lower case: in `Mod+S`, `S` means
    /// the S key, not Shift+S. On its own, `A` types a capital A.
    Char(char),
}

/// A key and the modifiers held with it.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Chord {
    pub modifiers: Modifiers,
    pub key: Key,
}

impl Chord {
    /// `"Mod+Shift+S"`: modifiers and one key joined by `+`, case-insensitive names.
    /// `Mod++` presses the plus key. Errors name the part that is wrong.
    pub fn parse(chord: &str, mod_key: ModKey) -> Result<Chord, String> {
        let parts: Vec<&str> = chord.split('+').map(str::trim).collect();
        let (key, names) = match parts.as_slice() {
            // "Mod++" or a lone "+": the key itself is a plus sign.
            [names @ .., "", ""] => ("+", names),
            [names @ .., k] if !k.is_empty() => (*k, names),
            _ => return Err(format!("empty key in `{chord}`")),
        };
        let mut modifiers = Modifiers::default();
        for name in names {
            let m = match name.to_ascii_lowercase().as_str() {
                "mod" => match mod_key {
                    ModKey::Control => &mut modifiers.control,
                    ModKey::Meta => &mut modifiers.meta,
                },
                "control" | "ctrl" => &mut modifiers.control,
                "shift" => &mut modifiers.shift,
                "alt" | "option" => &mut modifiers.alt,
                "meta" | "super" | "win" | "cmd" | "command" => &mut modifiers.meta,
                other => return Err(format!("unknown modifier `{other}` in `{chord}`")),
            };
            *m = true;
        }
        let key = match named(key) {
            Some(n) => Key::Named(n),
            None => {
                let mut chars = key.chars();
                let (Some(c), None) = (chars.next(), chars.next()) else {
                    return Err(format!("unknown key `{key}` in `{chord}`"));
                };
                Key::Char(if modifiers.any() { c.to_ascii_lowercase() } else { c })
            }
        };
        Ok(Chord { modifiers, key })
    }
}

fn named(key: &str) -> Option<NamedKey> {
    use NamedKey::*;
    Some(match key.to_ascii_lowercase().as_str() {
        "enter" | "return" => Enter,
        "tab" => Tab,
        "escape" | "esc" => Escape,
        "backspace" => Backspace,
        "delete" | "del" => Delete,
        "insert" => Insert,
        "space" => Space,
        "home" => Home,
        "end" => End,
        "pageup" => PageUp,
        "pagedown" => PageDown,
        "arrowleft" | "left" => ArrowLeft,
        "arrowup" | "up" => ArrowUp,
        "arrowright" | "right" => ArrowRight,
        "arrowdown" | "down" => ArrowDown,
        "contextmenu" | "menu" => ContextMenu,
        f if f.len() > 1 && f.starts_with('f') => {
            let n: u8 = f[1..].parse().ok()?;
            return (1..=24).contains(&n).then_some(F(n));
        }
        _ => return None,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn mods(control: bool, shift: bool, alt: bool, meta: bool) -> Modifiers {
        Modifiers { control, shift, alt, meta }
    }

    fn parse(s: &str) -> Result<Chord, String> {
        Chord::parse(s, ModKey::Control)
    }

    #[test]
    fn parses_keys_and_modifiers() {
        let none = Modifiers::default();
        assert_eq!(parse("Enter"), Ok(Chord { modifiers: none, key: Key::Named(NamedKey::Enter) }));
        assert_eq!(parse("A"), Ok(Chord { modifiers: none, key: Key::Char('A') }));
        assert_eq!(parse("f"), Ok(Chord { modifiers: none, key: Key::Char('f') }));
        assert_eq!(
            parse("ctrl+shift+Tab"),
            Ok(Chord { modifiers: mods(true, true, false, false), key: Key::Named(NamedKey::Tab) })
        );
        assert_eq!(
            parse("Alt+F4"),
            Ok(Chord { modifiers: mods(false, false, true, false), key: Key::Named(NamedKey::F(4)) })
        );
        assert_eq!(parse("ж"), Ok(Chord { modifiers: none, key: Key::Char('ж') }));
        assert_eq!(parse("Win+Left").unwrap().modifiers, mods(false, false, false, true));
    }

    #[test]
    fn mod_is_the_platform_modifier() {
        assert_eq!(parse("Mod+S"), Ok(Chord { modifiers: mods(true, false, false, false), key: Key::Char('s') }));
        assert_eq!(
            Chord::parse("Mod+S", ModKey::Meta),
            Ok(Chord { modifiers: mods(false, false, false, true), key: Key::Char('s') })
        );
    }

    #[test]
    fn plus_is_a_key() {
        assert_eq!(parse("Mod++"), Ok(Chord { modifiers: mods(true, false, false, false), key: Key::Char('+') }));
        assert_eq!(parse("+").unwrap().key, Key::Char('+'));
    }

    #[test]
    fn refuses_what_it_does_not_know() {
        assert!(parse("Hyper+x").unwrap_err().contains("unknown modifier `hyper`"));
        assert!(parse("Nope").unwrap_err().contains("unknown key `Nope`"));
        assert!(parse("F25").is_err());
        assert!(parse("").is_err());
        assert!(parse("Mod+").is_err());
    }
}
