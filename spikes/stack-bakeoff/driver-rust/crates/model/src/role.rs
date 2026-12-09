use serde::{Deserialize, Serialize};

/// The normalized role vocabulary (SPEC section 3). Platform roles map onto these in one table per
/// adapter; anything without a counterpart is `Other`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum Role {
    Application,
    Window,
    Button,
    Checkbox,
    Textbox,
    Text,
    List,
    Listitem,
    Table,
    Row,
    Cell,
    Tab,
    Tabitem,
    Menu,
    Menubar,
    Menuitem,
    Combobox,
    Slider,
    Group,
    Image,
    Scrollbar,
    Other,
}

impl Role {
    pub const ALL: [Role; 22] = [
        Role::Application,
        Role::Window,
        Role::Button,
        Role::Checkbox,
        Role::Textbox,
        Role::Text,
        Role::List,
        Role::Listitem,
        Role::Table,
        Role::Row,
        Role::Cell,
        Role::Tab,
        Role::Tabitem,
        Role::Menu,
        Role::Menubar,
        Role::Menuitem,
        Role::Combobox,
        Role::Slider,
        Role::Group,
        Role::Image,
        Role::Scrollbar,
        Role::Other,
    ];

    pub fn as_str(self) -> &'static str {
        match self {
            Role::Application => "application",
            Role::Window => "window",
            Role::Button => "button",
            Role::Checkbox => "checkbox",
            Role::Textbox => "textbox",
            Role::Text => "text",
            Role::List => "list",
            Role::Listitem => "listitem",
            Role::Table => "table",
            Role::Row => "row",
            Role::Cell => "cell",
            Role::Tab => "tab",
            Role::Tabitem => "tabitem",
            Role::Menu => "menu",
            Role::Menubar => "menubar",
            Role::Menuitem => "menuitem",
            Role::Combobox => "combobox",
            Role::Slider => "slider",
            Role::Group => "group",
            Role::Image => "image",
            Role::Scrollbar => "scrollbar",
            Role::Other => "other",
        }
    }
}

impl std::fmt::Display for Role {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(self.as_str())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn serde_names_match_as_str() {
        for r in Role::ALL {
            assert_eq!(serde_json::to_value(r).unwrap(), serde_json::json!(r.as_str()));
            let back: Role = serde_json::from_value(serde_json::json!(r.as_str())).unwrap();
            assert_eq!(back, r);
        }
        assert!(serde_json::from_value::<Role>(serde_json::json!("dialog")).is_err());
    }
}
