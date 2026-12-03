//! Key chords to X11 modifier masks and keysyms. Core parses the chord (ADR 0005).

use pantomima_core::{Chord, Key, NamedKey};

const SHIFT: u32 = 1 << 0;
const CONTROL: u32 = 1 << 2;
const ALT: u32 = 1 << 3; // Mod1
const SUPER: u32 = 1 << 6; // Mod4

/// The modifier mask and keysym for `chord`.
pub fn x11_key(chord: &Chord) -> (u32, u32) {
    let m = chord.modifiers;
    let mask = [(m.shift, SHIFT), (m.control, CONTROL), (m.alt, ALT), (m.meta, SUPER)]
        .iter()
        .filter(|(on, _)| *on)
        .fold(0, |mask, (_, bit)| mask | bit);
    (mask, keysym(chord.key))
}

fn keysym(key: Key) -> u32 {
    match key {
        // Latin-1 keysyms equal their code points; others use the Unicode range.
        Key::Char(c) if (' '..='~').contains(&c) || ('\u{a0}'..='\u{ff}').contains(&c) => c as u32,
        Key::Char(c) => 0x0100_0000 + c as u32,
        Key::Named(n) => match n {
            NamedKey::Enter => 0xff0d,
            NamedKey::Tab => 0xff09,
            NamedKey::Escape => 0xff1b,
            NamedKey::Backspace => 0xff08,
            NamedKey::Delete => 0xffff,
            NamedKey::Insert => 0xff63,
            NamedKey::Space => 0x20,
            NamedKey::Home => 0xff50,
            NamedKey::End => 0xff57,
            NamedKey::PageUp => 0xff55,
            NamedKey::PageDown => 0xff56,
            NamedKey::ArrowLeft => 0xff51,
            NamedKey::ArrowUp => 0xff52,
            NamedKey::ArrowRight => 0xff53,
            NamedKey::ArrowDown => 0xff54,
            NamedKey::ContextMenu => 0xff67,
            NamedKey::F(n) => 0xffbe + u32::from(n) - 1,
        },
    }
}

#[cfg(test)]
mod tests {
    use pantomima_core::ModKey;

    use super::*;

    fn key(s: &str) -> (u32, u32) {
        x11_key(&Chord::parse(s, ModKey::Control).unwrap())
    }

    #[test]
    fn maps_chords() {
        assert_eq!(key("Enter"), (0, 0xff0d));
        assert_eq!(key("Mod+S"), (CONTROL, 's' as u32));
        assert_eq!(key("A"), (0, 'A' as u32));
        assert_eq!(key("ctrl+shift+Tab"), (CONTROL | SHIFT, 0xff09));
        assert_eq!(key("Alt+F4"), (ALT, 0xffc1));
        assert_eq!(key("Super+F24"), (SUPER, 0xffd5));
        assert_eq!(key("Mod++"), (CONTROL, '+' as u32));
        assert_eq!(key("ж"), (0, 0x0100_0000 + 'ж' as u32));
    }
}
