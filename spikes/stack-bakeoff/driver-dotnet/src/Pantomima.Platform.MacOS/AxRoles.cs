using Pantomima.Model;

namespace Pantomima.Platform.MacOS;

/// AXRole (and AXSubrole where it matters) to the normalized roles. The one mapping table of this
/// adapter; anything not listed is `other`.
internal static class AxRoles
{
    private static readonly Dictionary<string, Role> ByRole = new(StringComparer.Ordinal)
    {
        ["AXApplication"] = Role.Application,
        ["AXWindow"] = Role.Window,
        ["AXSheet"] = Role.Window,
        ["AXDrawer"] = Role.Window,
        ["AXButton"] = Role.Button,
        ["AXMenuButton"] = Role.Button,
        ["AXDisclosureTriangle"] = Role.Button,
        ["AXCheckBox"] = Role.Checkbox,
        ["AXTextField"] = Role.Textbox,
        ["AXTextArea"] = Role.Textbox,
        ["AXSecureTextField"] = Role.Textbox,
        ["AXSearchField"] = Role.Textbox,
        ["AXStaticText"] = Role.Text,
        ["AXHeading"] = Role.Text,
        ["AXList"] = Role.List,
        ["AXTable"] = Role.Table,
        ["AXOutline"] = Role.Table,
        ["AXGrid"] = Role.Table,
        ["AXRow"] = Role.Row,
        ["AXCell"] = Role.Cell,
        ["AXTabGroup"] = Role.Tab,
        ["AXMenu"] = Role.Menu,
        ["AXMenuBar"] = Role.Menubar,
        ["AXMenuItem"] = Role.Menuitem,
        ["AXMenuBarItem"] = Role.Menuitem,
        ["AXComboBox"] = Role.Combobox,
        ["AXPopUpButton"] = Role.Combobox,
        ["AXSlider"] = Role.Slider,
        ["AXGroup"] = Role.Group,
        ["AXRadioGroup"] = Role.Group,
        ["AXSplitGroup"] = Role.Group,
        ["AXScrollArea"] = Role.Group,
        ["AXLayoutArea"] = Role.Group,
        ["AXToolbar"] = Role.Group,
        ["AXImage"] = Role.Image,
        ["AXScrollBar"] = Role.Scrollbar,
    };

    public static Role Map(string? axRole, string? axSubrole)
    {
        // A tab is a radio button with the AXTabButton subrole; other radio buttons have no role of
        // their own in the vocabulary.
        if (axRole == "AXRadioButton") return axSubrole == "AXTabButton" ? Role.Tabitem : Role.Other;
        return axRole is not null && ByRole.TryGetValue(axRole, out var r) ? r : Role.Other;
    }

    /// Roles whose AXValue 0/1 is a checked state.
    public static bool HasCheckedValue(string? axRole, string? axSubrole) =>
        axRole == "AXCheckBox" || (axRole == "AXRadioButton" && axSubrole != "AXTabButton");
}
