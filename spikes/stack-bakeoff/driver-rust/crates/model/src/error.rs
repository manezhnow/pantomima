use serde::{Deserialize, Serialize};

use crate::Role;

/// `data.kind` of a domain error (JSON-RPC code -32000).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum ErrorKind {
    Strict,
    Timeout,
    NotFound,
    NotActionable,
    NoSemanticRoute,
    AppNotFound,
    NotOwned,
    StaleRef,
    Unsupported,
    Platform,
}

impl ErrorKind {
    pub fn as_str(self) -> &'static str {
        match self {
            ErrorKind::Strict => "strict",
            ErrorKind::Timeout => "timeout",
            ErrorKind::NotFound => "not_found",
            ErrorKind::NotActionable => "not_actionable",
            ErrorKind::NoSemanticRoute => "no_semantic_route",
            ErrorKind::AppNotFound => "app_not_found",
            ErrorKind::NotOwned => "not_owned",
            ErrorKind::StaleRef => "stale_ref",
            ErrorKind::Unsupported => "unsupported",
            ErrorKind::Platform => "platform",
        }
    }
}

/// One match of an ambiguous selector, for `strict` errors.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Candidate {
    pub role: Role,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub name: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub test_id: Option<String>,
}

/// What a wait loop saw on its last read, carried by `timeout` errors.
#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Observation {
    /// How many elements matched the selector.
    pub matches: usize,
    /// The single match, when there was exactly one.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub element: Option<ObservedNode>,
    /// Why the loop was still waiting, in words.
    pub waiting_for: String,
    /// How many reads the loop made.
    pub reads: u32,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ObservedNode {
    pub role: Role,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub name: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub test_id: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub value: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub enabled: Option<bool>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub offscreen: Option<bool>,
}

/// `data` of a JSON-RPC -32000 error.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DomainError {
    pub kind: ErrorKind,
    pub message: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub hint: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub candidates: Option<Vec<Candidate>>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub last: Option<Box<Observation>>,
}

impl DomainError {
    pub fn new(kind: ErrorKind, message: impl Into<String>) -> Self {
        DomainError { kind, message: message.into(), hint: None, candidates: None, last: None }
    }

    pub fn with_hint(mut self, hint: impl Into<String>) -> Self {
        self.hint = Some(hint.into());
        self
    }
}

impl std::fmt::Display for DomainError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "{}: {}", self.kind.as_str(), self.message)
    }
}

/// Why a call failed: its params were wrong (JSON-RPC -32602) or the domain said no (-32000).
#[derive(Debug, Clone, PartialEq)]
pub enum Failure {
    InvalidParams(String),
    Domain(DomainError),
}

impl From<DomainError> for Failure {
    fn from(e: DomainError) -> Self {
        Failure::Domain(e)
    }
}

impl std::fmt::Display for Failure {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Failure::InvalidParams(m) => write!(f, "invalid params: {m}"),
            Failure::Domain(e) => e.fmt(f),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn kinds_serialize_as_spec_names() {
        for k in [ErrorKind::NoSemanticRoute, ErrorKind::AppNotFound, ErrorKind::StaleRef, ErrorKind::NotOwned] {
            assert_eq!(serde_json::to_value(k).unwrap(), serde_json::json!(k.as_str()));
        }
    }
}
