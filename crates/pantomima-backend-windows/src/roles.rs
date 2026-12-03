use pantomima_protocol::Role;

/// Map a UIA control type id (`UIA_*ControlTypeId`, 50000 to 50040) to a Pantomima role.
pub fn map_control_type(id: i32) -> Role {
    match id {
        50000 | 50031 => Role::Button,        // Button, SplitButton
        50002 => Role::Checkbox,              // CheckBox
        50003 => Role::Combobox,              // ComboBox
        50004 | 50016 => Role::Textbox,       // Edit, Spinner
        50005 => Role::Link,                  // Hyperlink
        50006 => Role::Image,                 // Image
        50007 => Role::Listitem,              // ListItem
        50029 => Role::Row,                   // DataItem: a row of a DataGrid or a details ListView
        50008 => Role::List,                  // List
        50009 => Role::Menu,                  // Menu
        50010 => Role::Menubar,               // MenuBar
        50011 => Role::Menuitem,              // MenuItem
        50012 => Role::Progressbar,           // ProgressBar
        50013 => Role::Radio,                 // RadioButton
        50014 => Role::Scrollbar,             // ScrollBar
        50015 => Role::Slider,                // Slider
        50017 => Role::Statusbar,             // StatusBar
        50018 => Role::Tablist,               // Tab
        50019 => Role::Tab,                   // TabItem
        50020 => Role::Text,                  // Text
        50021 => Role::Toolbar,               // ToolBar
        50023 => Role::Tree,                  // Tree
        50024 => Role::Treeitem,              // TreeItem
        50026 | 50034 | 50035 => Role::Group, // Group, Header, HeaderItem
        50028 | 50036 => Role::Table,         // DataGrid, Table
        50030 | 50033 => Role::Pane,          // Document, Pane
        50032 => Role::Window,                // Window
        50037 => Role::Text,                  // TitleBar
        _ => Role::Unknown,                   // Calendar, Custom, Thumb, ToolTip, Separator, ...
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn maps_common_control_types() {
        assert_eq!(map_control_type(50000), Role::Button);
        assert_eq!(map_control_type(50004), Role::Textbox);
        assert_eq!(map_control_type(50032), Role::Window);
        assert_eq!(map_control_type(50003), Role::Combobox);
        assert_eq!(map_control_type(50008), Role::List);
        assert_eq!(map_control_type(50007), Role::Listitem);
        assert_eq!(map_control_type(50029), Role::Row);
        assert_eq!(map_control_type(50010), Role::Menubar);
        assert_eq!(map_control_type(50011), Role::Menuitem);
        assert_eq!(map_control_type(50018), Role::Tablist);
        assert_eq!(map_control_type(50019), Role::Tab);
        assert_eq!(map_control_type(50015), Role::Slider);
        assert_eq!(map_control_type(50025), Role::Unknown);
    }
}
