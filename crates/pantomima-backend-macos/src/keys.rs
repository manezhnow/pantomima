//! Key chords to macOS virtual key codes and event flags. Core parses the chord (ADR 0005).

use pantomima_core::{Chord, Key as ChordKey, NamedKey};

pub const SHIFT: u64 = 0x0002_0000;
pub const CONTROL: u64 = 0x0004_0000;
pub const OPTION: u64 = 0x0008_0000;
pub const COMMAND: u64 = 0x0010_0000;

/// What to send for one key: a virtual key code, plus the text it types when the
/// code alone cannot say it (characters outside the US layout).
#[derive(Debug, PartialEq)]
pub struct Key {
    pub code: u16,
    pub flags: u64,
    pub text: Option<String>,
}

/// The key code, flags and text for `chord`. Errors for keys this backend can't send yet.
pub fn mac_key(chord: &Chord) -> Result<Key, String> {
    let m = chord.modifiers;
    let mut flags = [(m.shift, SHIFT), (m.control, CONTROL), (m.alt, OPTION), (m.meta, COMMAND)]
        .iter()
        .filter(|(on, _)| *on)
        .fold(0, |flags, (_, bit)| flags | bit);
    let c = match chord.key {
        ChordKey::Named(n) => {
            let code = named(n).ok_or_else(|| format!("the macOS backend cannot press {n:?} yet"))?;
            return Ok(Key { code, flags, text: None });
        }
        ChordKey::Char(c) => c,
    };
    // On its own, `A` types a capital A.
    if c.is_ascii_uppercase() {
        flags |= SHIFT;
    }
    match ansi(c.to_ascii_lowercase()) {
        Some(code) => Ok(Key { code, flags, text: None }),
        // Not on a US keyboard: send the character itself with a neutral key code.
        None => Ok(Key { code: 0, flags, text: Some(c.to_string()) }),
    }
}

fn named(key: NamedKey) -> Option<u16> {
    Some(match key {
        NamedKey::Enter => 36,
        NamedKey::Tab => 48,
        NamedKey::Space => 49,
        NamedKey::Backspace => 51,
        NamedKey::Escape => 53,
        NamedKey::Delete => 117,
        NamedKey::Home => 115,
        NamedKey::End => 119,
        NamedKey::PageUp => 116,
        NamedKey::PageDown => 121,
        NamedKey::ArrowLeft => 123,
        NamedKey::ArrowRight => 124,
        NamedKey::ArrowDown => 125,
        NamedKey::ArrowUp => 126,
        NamedKey::F(n) => {
            *[122, 120, 99, 118, 96, 97, 98, 100, 101, 109, 103, 111].get(usize::from(n).checked_sub(1)?)?
        }
        NamedKey::Insert | NamedKey::ContextMenu => return None,
    })
}

/// Virtual key codes of the US ANSI layout (kVK_ANSI_*).
fn ansi(c: char) -> Option<u16> {
    Some(match c {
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
        '=' => 24,
        '9' => 25,
        '7' => 26,
        '-' => 27,
        '8' => 28,
        '0' => 29,
        ']' => 30,
        'o' => 31,
        'u' => 32,
        '[' => 33,
        'i' => 34,
        'p' => 35,
        'l' => 37,
        'j' => 38,
        '\'' => 39,
        'k' => 40,
        ';' => 41,
        '\\' => 42,
        ',' => 43,
        '/' => 44,
        'n' => 45,
        'm' => 46,
        '.' => 47,
        '`' => 50,
        ' ' => 49,
        _ => return None,
    })
}

#[cfg(test)]
mod tests {
    use pantomima_core::ModKey;

    use super::*;

    fn key(s: &str) -> Result<Key, String> {
        mac_key(&Chord::parse(s, ModKey::Meta).unwrap())
    }

    #[test]
    fn maps_chords() {
        assert_eq!(key("Enter"), Ok(Key { code: 36, flags: 0, text: None }));
        assert_eq!(key("Mod+S"), Ok(Key { code: 1, flags: COMMAND, text: None }));
        assert_eq!(key("A"), Ok(Key { code: 0, flags: SHIFT, text: None }));
        assert_eq!(key("ctrl+shift+Tab"), Ok(Key { code: 48, flags: CONTROL | SHIFT, text: None }));
        assert_eq!(key("F12"), Ok(Key { code: 111, flags: 0, text: None }));
        assert_eq!(key("ж"), Ok(Key { code: 0, flags: 0, text: Some("ж".into()) }));
        assert!(key("F13").is_err());
        assert!(key("Insert").is_err());
    }
}
