//! The one table from AX roles (and subroles) to roles. Plain strings, so it is tested on any OS.

use spike_model::Role;

/// `(AXRole, required AXSubrole or None for any, role)`, first match wins. Anything not listed is
/// `other`.
const TABLE: &[(&str, Option<&str>, Role)] = &[
    ("AXApplication", None, Role::Application),
    ("AXWindow", None, Role::Window),
    ("AXSheet", None, Role::Window),
    ("AXDrawer", None, Role::Window),
    ("AXButton", None, Role::Button),
    ("AXMenuButton", None, Role::Button),
    ("AXDisclosureTriangle", None, Role::Button),
    ("AXCheckBox", None, Role::Checkbox),
    // A tab of an NSTabView is a radio button with the AXTabButton subrole.
    ("AXRadioButton", Some("AXTabButton"), Role::Tabitem),
    ("AXTextField", None, Role::Textbox),
    ("AXTextArea", None, Role::Textbox),
    ("AXSecureTextField", None, Role::Textbox),
    ("AXComboBox", None, Role::Combobox),
    ("AXPopUpButton", None, Role::Combobox),
    ("AXStaticText", None, Role::Text),
    ("AXHeading", None, Role::Text),
    ("AXList", None, Role::List),
    ("AXTable", None, Role::Table),
    ("AXRow", None, Role::Row),
    ("AXCell", None, Role::Cell),
    ("AXTabGroup", None, Role::Tab),
    ("AXMenu", None, Role::Menu),
    ("AXMenuBar", None, Role::Menubar),
    ("AXMenuItem", None, Role::Menuitem),
    ("AXMenuBarItem", None, Role::Menuitem),
    ("AXSlider", None, Role::Slider),
    ("AXGroup", None, Role::Group),
    ("AXRadioGroup", None, Role::Group),
    ("AXSplitGroup", None, Role::Group),
    ("AXScrollArea", None, Role::Group),
    ("AXLayoutArea", None, Role::Group),
    ("AXImage", None, Role::Image),
    ("AXScrollBar", None, Role::Scrollbar),
];

pub fn role_of(ax_role: &str, subrole: Option<&str>) -> Role {
    TABLE
        .iter()
        .find(|(r, sub, _)| *r == ax_role && sub.is_none_or(|s| Some(s) == subrole))
        .map_or(Role::Other, |(_, _, role)| *role)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn maps_the_fixture_roles() {
        assert_eq!(role_of("AXWindow", Some("AXStandardWindow")), Role::Window);
        assert_eq!(role_of("AXTextField", None), Role::Textbox);
        assert_eq!(role_of("AXButton", None), Role::Button);
        assert_eq!(role_of("AXCheckBox", None), Role::Checkbox);
        assert_eq!(role_of("AXStaticText", None), Role::Text);
        assert_eq!(role_of("AXTable", None), Role::Table);
        assert_eq!(role_of("AXRow", Some("AXTableRow")), Role::Row);
        assert_eq!(role_of("AXRadioButton", Some("AXTabButton")), Role::Tabitem);
        assert_eq!(role_of("AXRadioButton", None), Role::Other);
        assert_eq!(role_of("AXColumn", None), Role::Other);
        assert_eq!(role_of("AXUnknown", None), Role::Other);
    }
}
