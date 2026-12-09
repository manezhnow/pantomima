use serde::{Deserialize, Serialize};

use crate::Role;

/// `{ role?, name?, testId?, text? }`, combined with AND. `name` and `testId` are exact; `text` is a
/// case-sensitive substring of `name` or `value`.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Selector {
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub role: Option<Role>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub name: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub test_id: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub text: Option<String>,
}

impl Selector {
    /// At least one field is required.
    pub fn validate(&self) -> Result<(), String> {
        if self.role.is_none() && self.name.is_none() && self.test_id.is_none() && self.text.is_none() {
            return Err("a selector needs at least one of role, name, testId, text".into());
        }
        Ok(())
    }
}

impl std::fmt::Display for Selector {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        let mut parts = Vec::new();
        if let Some(r) = self.role {
            parts.push(format!("role={r}"));
        }
        if let Some(n) = &self.name {
            parts.push(format!("name={n:?}"));
        }
        if let Some(t) = &self.test_id {
            parts.push(format!("testId={t:?}"));
        }
        if let Some(t) = &self.text {
            parts.push(format!("text~{t:?}"));
        }
        write!(f, "{{{}}}", parts.join(" "))
    }
}

/// A `locator.expect` condition.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum Condition {
    Visible,
    Hidden,
    Enabled,
    Text,
    Count,
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn empty_selector_is_rejected() {
        assert!(Selector::default().validate().is_err());
        let s: Selector = serde_json::from_value(serde_json::json!({"testId": "save"})).unwrap();
        assert!(s.validate().is_ok());
    }

    #[test]
    fn unknown_fields_and_roles_are_rejected() {
        assert!(serde_json::from_value::<Selector>(serde_json::json!({"testid": "x"})).is_err());
        assert!(serde_json::from_value::<Selector>(serde_json::json!({"role": "dialog"})).is_err());
    }
}
