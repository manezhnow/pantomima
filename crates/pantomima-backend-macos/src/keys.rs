//! Key chords such as `Mod+S` to macOS virtual key codes and event flags.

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

/// `"Mod+Shift+S"` -> Command | Shift with kVK_ANSI_S. `Mod` is Command on macOS.
pub fn parse_chord(chord: &str) -> Result<Key, String> {
    let parts: Vec<&str> = chord.split('+').map(str::trim).collect();
    let (key, modifiers) = match parts.split_last() {
        Some((k, m)) if !k.is_empty() => (*k, m),
        _ if chord.ends_with('+') => ("+", &parts[..parts.len().saturating_sub(2)]),
        _ => return Err(format!("empty key in `{chord}`")),
    };
    let mut flags = 0;
    for m in modifiers {
        flags |= match m.to_ascii_lowercase().as_str() {
            "mod" | "meta" | "cmd" | "command" => COMMAND,
            "control" | "ctrl" => CONTROL,
            "shift" => SHIFT,
            "alt" | "option" => OPTION,
            other => return Err(format!("unknown modifier `{other}` in `{chord}`")),
        };
    }
    if let Some(code) = named(key) {
        return Ok(Key { code, flags, text: None });
    }
    let mut chars = key.chars();
    let (Some(c), None) = (chars.next(), chars.next()) else {
        return Err(format!("unknown key `{key}` in `{chord}`"));
    };
    // In a chord, `S` means the S key; on its own, `A` types a capital A.
    let lower = c.to_ascii_lowercase();
    if c.is_ascii_uppercase() && flags == 0 {
        flags |= SHIFT;
    }
    match ansi(lower) {
        Some(code) => Ok(Key { code, flags, text: None }),
        // Not on a US keyboard: send the character itself with a neutral key code.
        None => Ok(Key { code: 0, flags, text: Some(c.to_string()) }),
    }
}

fn named(key: &str) -> Option<u16> {
    Some(match key.to_ascii_lowercase().as_str() {
        "enter" | "return" => 36,
        "tab" => 48,
        "space" => 49,
        "backspace" => 51,
        "escape" | "esc" => 53,
        "delete" | "del" => 117,
        "home" => 115,
        "end" => 119,
        "pageup" => 116,
        "pagedown" => 121,
        "arrowleft" | "left" => 123,
        "arrowright" | "right" => 124,
        "arrowdown" | "down" => 125,
        "arrowup" | "up" => 126,
        "f1" => 122,
        "f2" => 120,
        "f3" => 99,
        "f4" => 118,
        "f5" => 96,
        "f6" => 97,
        "f7" => 98,
        "f8" => 100,
        "f9" => 101,
        "f10" => 109,
        "f11" => 103,
        "f12" => 111,
        _ => return None,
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
    use super::*;

    #[test]
    fn parses_chords() {
        assert_eq!(parse_chord("Enter"), Ok(Key { code: 36, flags: 0, text: None }));
        assert_eq!(parse_chord("Mod+S"), Ok(Key { code: 1, flags: COMMAND, text: None }));
        assert_eq!(parse_chord("A"), Ok(Key { code: 0, flags: SHIFT, text: None }));
        assert_eq!(parse_chord("ctrl+shift+Tab"), Ok(Key { code: 48, flags: CONTROL | SHIFT, text: None }));
        assert_eq!(parse_chord("ж"), Ok(Key { code: 0, flags: 0, text: Some("ж".into()) }));
        assert!(parse_chord("Hyper+x").is_err());
        assert!(parse_chord("Nope").is_err());
    }
}
