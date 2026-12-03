use pantomima_protocol::Role;

/// Map an AT-SPI role name (as returned by `GetRoleName`) to a Pantomima role.
pub fn map_role(atspi: &str) -> Role {
    match atspi {
        "application" => Role::Application,
        "frame" | "window" | "internal frame" => Role::Window,
        "dialog" | "alert" | "alert dialog" | "file chooser" | "color chooser" | "font chooser" => Role::Dialog,
        "push button" | "toggle button" | "button" => Role::Button,
        "check box" | "checkbox" | "switch" => Role::Checkbox,
        "radio button" | "radio" => Role::Radio,
        "text" | "text box" | "search box" | "entry" | "password text" | "editbar" | "spin button" | "terminal" => Role::Textbox,
        "combo box" => Role::Combobox,
        "list" | "list box" | "listbox" => Role::List,
        "list item" | "option" => Role::Listitem,
        "menu" | "popup menu" => Role::Menu,
        "menu bar" => Role::Menubar,
        "menu item" | "menu item checkbox" | "menu item radio" | "check menu item" | "radio menu item"
        | "tearoff menu item" => Role::Menuitem,
        "page tab" | "tab" => Role::Tab,
        "page tab list" | "tab list" => Role::Tablist,
        "tree" | "tree table" | "tree grid" => Role::Tree,
        "tree item" => Role::Treeitem,
        "table" | "grid" => Role::Table,
        "table row" | "row" => Role::Row,
        "table cell" | "cell" | "grid cell" | "table column header" | "table row header" | "column header" | "row header" => Role::Cell,
        "slider" | "dial" => Role::Slider,
        "progress bar" | "level bar" | "meter" => Role::Progressbar,
        "scroll bar" | "scrollbar" => Role::Scrollbar,
        "status bar" | "status" => Role::Statusbar,
        "tool bar" | "toolbar" => Role::Toolbar,
        "label" | "static" | "paragraph" | "heading" | "caption" | "accelerator label" => Role::Text,
        "image" | "img" | "icon" | "desktop icon" | "animation" => Role::Image,
        "link" => Role::Link,
        "panel" | "filler" | "section" | "grouping" | "form" | "landmark" | "block quote" | "header" | "footer"
        // GTK 4 names its roles after ARIA.
        | "generic" | "group" | "radio group" | "row group" | "tab panel" | "region" | "article" | "main"
        | "navigation" | "banner" | "search" | "note" => {
            Role::Group
        }
        "scroll pane" | "viewport" | "split pane" | "layered pane" | "root pane" | "glass pane" | "option pane"
        | "document frame" | "document web" | "document" | "canvas" | "drawing area" => Role::Pane,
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

    #[test]
    fn maps_gtk4_roles() {
        assert_eq!(map_role("generic"), Role::Group);
        assert_eq!(map_role("text box"), Role::Textbox);
        assert_eq!(map_role("tab panel"), Role::Group);
        assert_eq!(map_role("checkbox"), Role::Checkbox);
        assert_eq!(map_role("img"), Role::Image);
        assert_eq!(map_role("tree grid"), Role::Tree);
    }
}
