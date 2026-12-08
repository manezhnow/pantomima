use serde::{Deserialize, Serialize};

use crate::Role;

/// Screen rectangle of an element, in the platform's screen coordinates.
#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
pub struct Bounds {
    pub x: f64,
    pub y: f64,
    pub w: f64,
    pub h: f64,
}

/// One element of a snapshot. Optional fields are absent when they were not asked for (ReadSpec)
/// or the element does not have them.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Node {
    #[serde(rename = "ref")]
    pub ref_: String,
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
    pub checked: Option<bool>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub bounds: Option<Bounds>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub focused: Option<bool>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub offscreen: Option<bool>,
    pub children: Vec<Node>,
}

/// A property a snapshot can ask for (`props`). `role` and `ref` are always present.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Prop {
    Name,
    TestId,
    Value,
    Enabled,
    Checked,
    Bounds,
    Focused,
    Offscreen,
}

impl Prop {
    pub const ALL: [Prop; 8] = [
        Prop::Name,
        Prop::TestId,
        Prop::Value,
        Prop::Enabled,
        Prop::Checked,
        Prop::Bounds,
        Prop::Focused,
        Prop::Offscreen,
    ];
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn absent_properties_are_not_serialized() {
        let n = Node {
            ref_: "e1".into(),
            role: Role::Button,
            name: None,
            test_id: Some("save".into()),
            value: None,
            enabled: None,
            checked: None,
            bounds: None,
            focused: None,
            offscreen: None,
            children: vec![],
        };
        assert_eq!(
            serde_json::to_value(&n).unwrap(),
            serde_json::json!({"ref": "e1", "role": "button", "testId": "save", "children": []})
        );
    }

    #[test]
    fn props_use_wire_names() {
        let p: Vec<Prop> = serde_json::from_value(serde_json::json!(["testId", "offscreen"])).unwrap();
        assert_eq!(p, vec![Prop::TestId, Prop::Offscreen]);
        assert!(serde_json::from_value::<Prop>(serde_json::json!("role")).is_err());
    }
}
