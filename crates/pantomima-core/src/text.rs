//! How a text box's read-back is compared with the text filled into it, the same on every
//! platform and in every place that checks a fill (the engine's settle loop and the backends).

/// Whether `value`, read back from a text box, shows `text` was filled in.
pub fn filled(value: &str, text: &str) -> bool {
    same_text(value, text) || masks(value, text)
}

/// Equal up to line breaks: Windows edit controls read back `\r` or `\r\n` where `\n` was typed,
/// and some drop a trailing line break.
pub fn same_text(value: &str, text: &str) -> bool {
    let norm = |s: &str| s.replace("\r\n", "\n").replace('\r', "\n").trim_end_matches('\n').to_string();
    norm(value) == norm(text)
}

/// A password field reads back one mask character per typed character (GTK `●`, Win32 `•`, `*`).
pub fn masks(value: &str, text: &str) -> bool {
    let mut chars = value.chars();
    match chars.next() {
        Some(c @ ('●' | '•' | '*')) => chars.all(|x| x == c) && value.chars().count() == text.chars().count(),
        _ => false,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn line_breaks_do_not_count() {
        assert!(same_text("Hello\rline two\r", "Hello\r\nline two"));
        assert!(same_text("a\r\nb", "a\nb"));
        assert!(!same_text("a b", "a\nb"));
        assert!(!same_text("", "x"));
    }

    #[test]
    fn a_masked_value_of_the_same_length_counts_as_filled() {
        assert!(masks("●●●●", "abcd"));
        assert!(masks("****", "pass"));
        assert!(!masks("●●●", "abcd"));
        assert!(!masks("●*●●", "abcd"));
        assert!(!masks("", ""));
        assert!(!masks("abcd", "abcd"));
        assert!(filled("a\r\nb", "a\nb") && filled("••", "ab"));
    }
}
