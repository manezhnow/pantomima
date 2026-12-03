//! Selector language shared by every client.
//!
//! ```text
//! role=button[name="Save"]            exact name
//! role=button[name~="save"]           name contains, case-insensitive
//! role=window[name~="Notepad"] >> role=textbox
//! text="Welcome"   text~="welcome"    match on name
//! testid=saveButton                   AutomationId / AXIdentifier / accessible-id
//! window="Untitled - Notepad"       a top-level window or dialog by title (fast:
//! window~="notepad"                  only top-level elements are checked)
//! app=4242 >> role=button             top-level windows and dialogs of one process
//! role=window[pid=4242]              elements owned by one process
//! role=listitem >> nth=2              pick one match (negative counts from the end)
//! ref=s3e12                           a ref from the latest snapshot
//! ```

use pantomima_protocol::{ElementInfo, Role};

#[derive(Debug, Clone, PartialEq)]
pub enum TextMatch {
    Exact(String),
    Contains(String),
}

impl TextMatch {
    pub fn matches(&self, s: &str) -> bool {
        match self {
            TextMatch::Exact(want) => s == want,
            TextMatch::Contains(want) => s.to_lowercase().contains(&want.to_lowercase()),
        }
    }
}

#[derive(Debug, Clone, PartialEq)]
pub enum Attr {
    Name(TextMatch),
    Value(TextMatch),
    TestId(String),
    Pid(u32),
}

#[derive(Debug, Clone, PartialEq)]
pub enum Part {
    Role {
        role: Role,
        attrs: Vec<Attr>,
    },
    Text(TextMatch),
    TestId(String),
    Nth(i64),
    Ref(String),
    /// Top-level elements owned by this process id.
    App(u32),
    /// Top-level elements by name, whatever their role.
    Window(TextMatch),
}

impl Part {
    /// The exact name of an item this part asks for, if any: `role=row[name="X"]`, or a
    /// `listitem` or `treeitem` by exact name. Only such a part asks a virtualizing container
    /// for items scrolled out of view; `text=` and other roles see only the tree.
    pub fn item_name(&self) -> Option<&str> {
        match self {
            Part::Role { role: Role::Row | Role::Listitem | Role::Treeitem, attrs } => {
                attrs.iter().find_map(|a| match a {
                    Attr::Name(TextMatch::Exact(n)) => Some(n.as_str()),
                    _ => None,
                })
            }
            _ => None,
        }
    }

    pub fn matches(&self, info: &ElementInfo) -> bool {
        match self {
            Part::Role { role, attrs } => {
                info.role == *role
                    && attrs.iter().all(|a| match a {
                        Attr::Name(m) => m.matches(&info.name),
                        Attr::Value(m) => m.matches(info.value.as_deref().unwrap_or("")),
                        Attr::TestId(id) => info.test_id.as_deref() == Some(id.as_str()),
                        Attr::Pid(pid) => info.pid == Some(*pid),
                    })
            }
            Part::Text(m) => m.matches(&info.name),
            Part::TestId(id) => info.test_id.as_deref() == Some(id.as_str()),
            Part::Nth(_) | Part::Ref(_) | Part::App(_) | Part::Window(_) => false,
        }
    }
}

#[derive(Debug, Clone, PartialEq)]
pub struct Selector {
    pub parts: Vec<Part>,
}

#[derive(Debug, Clone, PartialEq)]
pub struct SelectorError(pub String);

impl std::fmt::Display for SelectorError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(&self.0)
    }
}

impl Selector {
    pub fn parse(input: &str) -> Result<Selector, SelectorError> {
        let parts = split_top_level(input)?.into_iter().map(|p| parse_part(p.trim())).collect::<Result<Vec<_>, _>>()?;
        if parts.is_empty() {
            return Err(SelectorError("empty selector".into()));
        }
        for (i, p) in parts.iter().enumerate() {
            if matches!(p, Part::Ref(_)) && i != 0 {
                return Err(SelectorError("ref= must be the first part of a selector".into()));
            }
            if matches!(p, Part::App(_) | Part::Window(_)) && i != 0 {
                return Err(SelectorError("app= and window= must be the first part of a selector".into()));
            }
        }
        Ok(Selector { parts })
    }
}

/// Split on `>>` outside quotes.
fn split_top_level(input: &str) -> Result<Vec<&str>, SelectorError> {
    let bytes = input.as_bytes();
    let mut out = Vec::new();
    let mut start = 0;
    let mut in_quote = false;
    let mut i = 0;
    while i < bytes.len() {
        match bytes[i] {
            b'\\' if in_quote => i += 1,
            b'"' => in_quote = !in_quote,
            b'>' if !in_quote && bytes.get(i + 1) == Some(&b'>') => {
                out.push(&input[start..i]);
                start = i + 2;
                i += 1;
            }
            _ => {}
        }
        i += 1;
    }
    if in_quote {
        return Err(SelectorError("unterminated quote".into()));
    }
    out.push(&input[start..]);
    Ok(out)
}

fn parse_part(p: &str) -> Result<Part, SelectorError> {
    let (key, rest) = p
        .split_once(['=', '~'])
        .map(|(k, _)| (k, &p[k.len()..]))
        .ok_or_else(|| SelectorError(format!("expected engine=value, got `{p}`")))?;
    match key.trim() {
        "role" => {
            let rest = rest.strip_prefix('=').ok_or_else(|| SelectorError("expected role=".into()))?;
            let end = rest.find('[').unwrap_or(rest.len());
            let role_name = rest[..end].trim();
            let role = Role::parse(role_name).ok_or_else(|| SelectorError(format!("unknown role `{role_name}`")))?;
            let attrs = parse_attrs(&rest[end..])?;
            Ok(Part::Role { role, attrs })
        }
        "text" => Ok(Part::Text(parse_text_match(rest)?)),
        "testid" => Ok(Part::TestId(unquote(eq_value(rest)?)?)),
        "ref" => Ok(Part::Ref(eq_value(rest)?.trim().to_string())),
        "window" => Ok(Part::Window(parse_text_match(rest)?)),
        "app" => unquote(eq_value(rest)?)?
            .parse::<u32>()
            .map(Part::App)
            .map_err(|_| SelectorError("app= expects a process id".into())),
        "nth" => eq_value(rest)?
            .trim()
            .parse::<i64>()
            .map(Part::Nth)
            .map_err(|_| SelectorError("nth= expects an integer".into())),
        other => Err(SelectorError(format!("unknown selector engine `{other}`"))),
    }
}

fn eq_value(rest: &str) -> Result<&str, SelectorError> {
    rest.strip_prefix('=').ok_or_else(|| SelectorError("expected =".into()))
}

/// `="x"` is exact, `~="x"` and `=x` (unquoted) are contains, case-insensitive.
fn parse_text_match(rest: &str) -> Result<TextMatch, SelectorError> {
    if let Some(v) = rest.strip_prefix("~=") {
        return Ok(TextMatch::Contains(unquote(v)?));
    }
    let v = eq_value(rest)?.trim();
    if v.starts_with('"') {
        Ok(TextMatch::Exact(unquote(v)?))
    } else {
        Ok(TextMatch::Contains(v.to_string()))
    }
}

fn parse_attrs(mut s: &str) -> Result<Vec<Attr>, SelectorError> {
    let mut attrs = Vec::new();
    while let Some(after) = s.trim_start().strip_prefix('[') {
        let close = find_closing_bracket(after).ok_or_else(|| SelectorError("unterminated [".into()))?;
        let body = &after[..close];
        s = &after[close + 1..];
        let (key, op_and_value) = body
            .split_once(['=', '~'])
            .map(|(k, _)| (k.trim(), &body[k.len()..]))
            .ok_or_else(|| SelectorError(format!("expected [key=\"value\"], got [{body}]")))?;
        let m = parse_text_match(op_and_value.trim_start())?;
        attrs.push(match key {
            "name" => Attr::Name(m),
            "value" => Attr::Value(m),
            "testid" => Attr::TestId(match m {
                TextMatch::Exact(v) | TextMatch::Contains(v) => v,
            }),
            "pid" => match m {
                TextMatch::Exact(v) | TextMatch::Contains(v) => Attr::Pid(
                    v.trim()
                        .parse()
                        .map_err(|_| SelectorError(format!("[pid=...] expects a process id, got `{v}`")))?,
                ),
            },
            other => return Err(SelectorError(format!("unknown attribute `{other}`"))),
        });
    }
    if !s.trim().is_empty() {
        return Err(SelectorError(format!("unexpected `{}`", s.trim())));
    }
    Ok(attrs)
}

fn find_closing_bracket(s: &str) -> Option<usize> {
    let mut in_quote = false;
    let mut escaped = false;
    for (i, c) in s.char_indices() {
        if escaped {
            escaped = false;
            continue;
        }
        match c {
            '\\' if in_quote => escaped = true,
            '"' => in_quote = !in_quote,
            ']' if !in_quote => return Some(i),
            _ => {}
        }
    }
    None
}

fn unquote(v: &str) -> Result<String, SelectorError> {
    let v = v.trim();
    let Some(inner) = v.strip_prefix('"').and_then(|x| x.strip_suffix('"')) else {
        return Ok(v.to_string());
    };
    let mut out = String::with_capacity(inner.len());
    let mut chars = inner.chars();
    while let Some(c) = chars.next() {
        if c == '\\' {
            out.push(chars.next().ok_or_else(|| SelectorError("dangling escape".into()))?);
        } else {
            out.push(c);
        }
    }
    Ok(out)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_role_with_exact_and_contains_names() {
        let s = Selector::parse(r#"role=button[name="Save"]"#).unwrap();
        assert_eq!(
            s.parts,
            vec![Part::Role { role: Role::Button, attrs: vec![Attr::Name(TextMatch::Exact("Save".into()))] }]
        );
        let s = Selector::parse(r#"role=button[name~="save"]"#).unwrap();
        assert_eq!(
            s.parts,
            vec![Part::Role { role: Role::Button, attrs: vec![Attr::Name(TextMatch::Contains("save".into()))] }]
        );
    }

    #[test]
    fn parses_chains_and_nth() {
        let s = Selector::parse(r#"role=window[name~="Note >> pad"] >> role=listitem >> nth=-1"#).unwrap();
        assert_eq!(s.parts.len(), 3);
        assert_eq!(s.parts[2], Part::Nth(-1));
        match &s.parts[0] {
            Part::Role { attrs, .. } => assert_eq!(attrs[0], Attr::Name(TextMatch::Contains("Note >> pad".into()))),
            other => panic!("unexpected {other:?}"),
        }
    }

    #[test]
    fn parses_pid_attribute() {
        let s = Selector::parse("role=window[pid=4242]").unwrap();
        assert_eq!(s.parts, vec![Part::Role { role: Role::Window, attrs: vec![Attr::Pid(4242)] }]);
        assert!(Selector::parse("role=window[pid=abc]").is_err());
        let s = Selector::parse("app=4242 >> role=button").unwrap();
        assert_eq!(s.parts[0], Part::App(4242));
        assert!(Selector::parse("role=window >> app=4242").is_err());
        let s = Selector::parse(r#"window~="notepad" >> role=button"#).unwrap();
        assert_eq!(s.parts[0], Part::Window(TextMatch::Contains("notepad".into())));
        assert!(Selector::parse(r#"role=group >> window="x""#).is_err());
    }

    #[test]
    fn parses_text_testid_and_ref() {
        assert_eq!(Selector::parse(r#"text="Hi""#).unwrap().parts, vec![Part::Text(TextMatch::Exact("Hi".into()))]);
        assert_eq!(Selector::parse("text=hi").unwrap().parts, vec![Part::Text(TextMatch::Contains("hi".into()))]);
        assert_eq!(Selector::parse("testid=save").unwrap().parts, vec![Part::TestId("save".into())]);
        assert_eq!(Selector::parse("ref=s1e4").unwrap().parts, vec![Part::Ref("s1e4".into())]);
    }

    #[test]
    fn handles_escaped_quotes() {
        let s = Selector::parse(r#"role=button[name="Say \"hi\""]"#).unwrap();
        assert_eq!(
            s.parts,
            vec![Part::Role { role: Role::Button, attrs: vec![Attr::Name(TextMatch::Exact("Say \"hi\"".into()))] }]
        );
    }

    #[test]
    fn rejects_bad_input() {
        assert!(Selector::parse("role=blorp").is_err());
        assert!(Selector::parse("color=red").is_err());
        assert!(Selector::parse(r#"role=button[name="x"#).is_err());
        assert!(Selector::parse("role=button >> ref=s1e1").is_err());
        assert!(Selector::parse("nth=abc").is_err());
    }
}
