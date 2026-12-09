//! The one table from UIA control types to roles. Plain ids, so it is tested on any OS.

use spike_model::Role;

/// UIA control type ids (`UIA_*ControlTypeId`, UIAutomationClient.h) and their roles.
/// Anything not listed is `other`.
const TABLE: &[(i32, Role)] = &[
    (50000, Role::Button),    // Button
    (50002, Role::Checkbox),  // CheckBox
    (50003, Role::Combobox),  // ComboBox
    (50004, Role::Textbox),   // Edit
    (50006, Role::Image),     // Image
    (50007, Role::Listitem),  // ListItem
    (50008, Role::List),      // List
    (50009, Role::Menu),      // Menu
    (50010, Role::Menubar),   // MenuBar
    (50011, Role::Menuitem),  // MenuItem
    (50014, Role::Scrollbar), // ScrollBar
    (50015, Role::Slider),    // Slider
    (50018, Role::Tab),       // Tab
    (50019, Role::Tabitem),   // TabItem
    (50020, Role::Text),      // Text
    (50026, Role::Group),     // Group
    (50028, Role::Table),     // DataGrid
    (50029, Role::Row),       // DataItem: a row of a DataGrid or a details ListView
    (50031, Role::Button),    // SplitButton
    (50032, Role::Window),    // Window
    (50033, Role::Group),     // Pane: a plain container
    (50036, Role::Table),     // Table
];

pub fn role_of(control_type: i32) -> Role {
    TABLE.iter().find(|(id, _)| *id == control_type).map_or(Role::Other, |(_, r)| *r)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn maps_the_fixture_control_types() {
        assert_eq!(role_of(50032), Role::Window);
        assert_eq!(role_of(50004), Role::Textbox);
        assert_eq!(role_of(50000), Role::Button);
        assert_eq!(role_of(50002), Role::Checkbox);
        assert_eq!(role_of(50019), Role::Tabitem);
        assert_eq!(role_of(50018), Role::Tab);
        assert_eq!(role_of(50007), Role::Listitem);
        assert_eq!(role_of(50020), Role::Text);
        assert_eq!(role_of(50025), Role::Other); // Custom (the colour tile)
        assert_eq!(role_of(12), Role::Other);
    }

    #[test]
    fn each_control_type_is_listed_once() {
        let mut ids: Vec<i32> = TABLE.iter().map(|(id, _)| *id).collect();
        ids.sort();
        ids.dedup();
        assert_eq!(ids.len(), TABLE.len());
    }
}
