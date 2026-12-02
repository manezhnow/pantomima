use pantomima_protocol::Role;

/// Map an AX role and subrole (`AXRole`, `AXSubrole`) to a Pantomima role.
pub fn map_role(role: &str, subrole: Option<&str>) -> Role {
    match (role, subrole) {
        ("AXWindow", Some("AXDialog" | "AXSystemDialog" | "AXFloatingWindow")) | ("AXSheet", _) => Role::Dialog,
        ("AXWindow", _) | ("AXDrawer", _) => Role::Window,
        ("AXApplication", _) => Role::Application,
        ("AXRadioButton", Some("AXTabButton")) => Role::Tab,
        // A pop-up button picks one of several options, like an HTML <select>.
        ("AXPopUpButton", _) => Role::Combobox,
        ("AXButton" | "AXMenuButton" | "AXDisclosureTriangle", _) => Role::Button,
        ("AXCheckBox", _) => Role::Checkbox,
        ("AXRadioButton", _) => Role::Radio,
        ("AXTextField" | "AXTextArea" | "AXSecureTextField", _) => Role::Textbox,
        ("AXComboBox", _) => Role::Combobox,
        ("AXList", _) => Role::List,
        ("AXOutline", _) => Role::Tree,
        ("AXTable" | "AXGrid", _) => Role::Table,
        ("AXRow", Some("AXOutlineRow")) => Role::Treeitem,
        ("AXRow", _) => Role::Row,
        ("AXCell", _) => Role::Cell,
        ("AXMenu", _) => Role::Menu,
        ("AXMenuBar", _) => Role::Menubar,
        ("AXMenuItem" | "AXMenuBarItem", _) => Role::Menuitem,
        ("AXTabGroup", _) => Role::Tablist,
        ("AXSlider" | "AXIncrementor" | "AXLevelIndicator", _) => Role::Slider,
        ("AXProgressIndicator" | "AXBusyIndicator", _) => Role::Progressbar,
        ("AXScrollBar", _) => Role::Scrollbar,
        ("AXToolbar", _) => Role::Toolbar,
        ("AXStaticText" | "AXHeading", _) => Role::Text,
        ("AXImage", _) => Role::Image,
        ("AXLink", _) => Role::Link,
        ("AXGroup" | "AXRadioGroup" | "AXLayoutArea" | "AXBox", _) => Role::Group,
        ("AXScrollArea" | "AXSplitGroup" | "AXWebArea" | "AXBrowser", _) => Role::Pane,
        _ => Role::Unknown,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn maps_common_appkit_roles() {
        assert_eq!(map_role("AXButton", None), Role::Button);
        assert_eq!(map_role("AXWindow", Some("AXStandardWindow")), Role::Window);
        assert_eq!(map_role("AXWindow", Some("AXDialog")), Role::Dialog);
        assert_eq!(map_role("AXRadioButton", Some("AXTabButton")), Role::Tab);
        assert_eq!(map_role("AXTextField", Some("AXSearchField")), Role::Textbox);
        assert_eq!(map_role("AXPopUpButton", None), Role::Combobox);
        assert_eq!(map_role("AXTabGroup", None), Role::Tablist);
        assert_eq!(map_role("AXSlider", None), Role::Slider);
        assert_eq!(map_role("AXTable", None), Role::Table);
        assert_eq!(map_role("AXRow", Some("AXTableRow")), Role::Row);
        assert_eq!(map_role("AXMenuItem", None), Role::Menuitem);
        assert_eq!(map_role("AXUnknownThing", None), Role::Unknown);
    }
}
