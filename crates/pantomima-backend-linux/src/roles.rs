use pantomima_protocol::Role;

/// Map an AT-SPI role name (as returned by `GetRoleName`) to a Pantomima role.
pub fn map_role(atspi: &str) -> Role {
    match atspi {
        "application" => Role::Application,
        "frame" | "window" | "internal frame" => Role::Window,
        "dialog" | "alert" | "file chooser" | "color chooser" | "font chooser" => Role::Dialog,
        "push button" | "toggle button" | "button" => Role::Button,
        "check box" | "switch" => Role::Checkbox,
        "radio button" => Role::Radio,
        "text" | "entry" | "password text" | "editbar" | "spin button" | "terminal" => Role::Textbox,
        "combo box" => Role::Combobox,
        "list" | "list box" => Role::List,
        "list item" => Role::Listitem,
        "menu" | "popup menu" => Role::Menu,
        "menu bar" => Role::Menubar,
        "menu item" | "check menu item" | "radio menu item" | "tearoff menu item" => Role::Menuitem,
        "page tab" => Role::Tab,
        "page tab list" => Role::Tablist,
        "tree" | "tree table" => Role::Tree,
        "tree item" => Role::Treeitem,
        "table" => Role::Table,
        "table row" => Role::Row,
        "table cell" | "table column header" | "table row header" | "column header" | "row header" => Role::Cell,
        "slider" | "dial" => Role::Slider,
        "progress bar" | "level bar" => Role::Progressbar,
        "scroll bar" => Role::Scrollbar,
        "status bar" => Role::Statusbar,
        "tool bar" => Role::Toolbar,
        "label" | "static" | "paragraph" | "heading" | "caption" | "accelerator label" => Role::Text,
        "image" | "icon" | "desktop icon" | "animation" => Role::Image,
        "link" => Role::Link,
        "panel" | "filler" | "section" | "grouping" | "form" | "landmark" | "block quote" | "header" | "footer" => {
            Role::Group
        }
        "scroll pane" | "viewport" | "split pane" | "layered pane" | "root pane" | "glass pane" | "option pane"
        | "document frame" | "document web" | "canvas" | "drawing area" => Role::Pane,
        _ => Role::Unknown,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn maps_common_gtk_roles() {
        assert_eq!(map_role("push button"), Role::Button);
        assert_eq!(map_role("check box"), Role::Checkbox);
        assert_eq!(map_role("text"), Role::Textbox);
        assert_eq!(map_role("frame"), Role::Window);
        assert_eq!(map_role("label"), Role::Text);
        assert_eq!(map_role("filler"), Role::Group);
        assert_eq!(map_role("list box"), Role::List);
        assert_eq!(map_role("list item"), Role::Listitem);
        assert_eq!(map_role("combo box"), Role::Combobox);
        assert_eq!(map_role("menu bar"), Role::Menubar);
        assert_eq!(map_role("menu item"), Role::Menuitem);
        assert_eq!(map_role("page tab list"), Role::Tablist);
        assert_eq!(map_role("page tab"), Role::Tab);
        assert_eq!(map_role("slider"), Role::Slider);
        assert_eq!(map_role("something new"), Role::Unknown);
    }
}
