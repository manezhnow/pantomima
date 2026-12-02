//! Key chords such as `Mod+S` to X11 modifier masks and keysyms.

const SHIFT: u32 = 1 << 0;
const CONTROL: u32 = 1 << 2;
const ALT: u32 = 1 << 3; // Mod1
const SUPER: u32 = 1 << 6; // Mod4

/// `"Mod+Shift+S"` -> (Control | Shift, XK_s). `Mod` is Control on Linux.
pub fn parse_chord(chord: &str) -> Result<(u32, u32), String> {
    let parts: Vec<&str> = chord.split('+').map(str::trim).collect();
    let (key, modifiers) = match parts.split_last() {
        Some((k, m)) if !k.is_empty() => (*k, m),
        // "Mod++" or a lone "+": the key itself is a plus sign.
        _ if chord.ends_with('+') => ("+", &parts[..parts.len().saturating_sub(2)]),
        _ => return Err(format!("empty key in `{chord}`")),
    };
    let mut mask = 0;
    for m in modifiers {
        mask |= match m.to_ascii_lowercase().as_str() {
            "mod" | "control" | "ctrl" => CONTROL,
            "shift" => SHIFT,
            "alt" | "option" => ALT,
            "meta" | "super" | "win" | "cmd" | "command" => SUPER,
            other => return Err(format!("unknown modifier `{other}` in `{chord}`")),
        };
    }
    // In a chord, `S` means the S key: `Mod+S` must not turn into Ctrl+Shift+S.
    let key = if mask != 0 && key.len() == 1 { key.to_ascii_lowercase() } else { key.to_string() };
    Ok((mask, keysym(&key).ok_or_else(|| format!("unknown key `{key}` in `{chord}`"))?))
}

fn keysym(key: &str) -> Option<u32> {
    let mut chars = key.chars();
    if let (Some(c), None) = (chars.next(), chars.next()) {
        // Latin-1 keysyms equal their code points; others use the Unicode range.
        return Some(if (' '..='~').contains(&c) || ('\u{a0}'..='\u{ff}').contains(&c) {
            c as u32
        } else {
            0x0100_0000 + c as u32
        });
    }
    let named = match key.to_ascii_lowercase().as_str() {
        "enter" | "return" => 0xff0d,
        "tab" => 0xff09,
        "escape" | "esc" => 0xff1b,
        "backspace" => 0xff08,
        "delete" | "del" => 0xffff,
        "insert" => 0xff63,
        "space" => 0x20,
        "home" => 0xff50,
        "end" => 0xff57,
        "pageup" => 0xff55,
        "pagedown" => 0xff56,
        "arrowleft" | "left" => 0xff51,
        "arrowup" | "up" => 0xff52,
        "arrowright" | "right" => 0xff53,
        "arrowdown" | "down" => 0xff54,
        "contextmenu" | "menu" => 0xff67,
        f if f.starts_with('f') => {
            let n: u32 = f[1..].parse().ok()?;
            return (1..=24).contains(&n).then(|| 0xffbe + n - 1);
        }
        _ => return None,
    };
    Some(named)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_chords() {
        assert_eq!(parse_chord("Enter"), Ok((0, 0xff0d)));
        assert_eq!(parse_chord("Mod+S"), Ok((CONTROL, 's' as u32)));
        assert_eq!(parse_chord("A"), Ok((0, 'A' as u32)));
        assert_eq!(parse_chord("ctrl+shift+Tab"), Ok((CONTROL | SHIFT, 0xff09)));
        assert_eq!(parse_chord("Alt+F4"), Ok((ALT, 0xffc1)));
        assert_eq!(parse_chord("Mod++"), Ok((CONTROL, '+' as u32)));
        assert_eq!(parse_chord("ж"), Ok((0, 0x0100_0000 + 'ж' as u32)));
        assert!(parse_chord("Hyper+x").is_err());
        assert!(parse_chord("Nope").is_err());
    }
}
