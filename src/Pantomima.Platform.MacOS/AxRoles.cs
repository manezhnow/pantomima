using Pantomima.Model;

namespace Pantomima.Platform.MacOS;

/// AXRole (and AXSubrole where it matters) to the normalized roles (ADR 0008). The one mapping table
/// of this adapter, the same as the scene's parity checker (fixtures/scene/parity/check.py, ax_role)
/// narrowed to the roles of the model; anything not listed is `other`.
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
        ["AXIncrementor"] = Role.Slider,
        ["AXLevelIndicator"] = Role.Slider,
        ["AXGroup"] = Role.Group,
        ["AXRadioGroup"] = Role.Group,
        ["AXSplitGroup"] = Role.Group,
        ["AXScrollArea"] = Role.Group,
        ["AXLayoutArea"] = Role.Group,
        ["AXBox"] = Role.Group,
        ["AXToolbar"] = Role.Group,
        ["AXWebArea"] = Role.Group,
        ["AXImage"] = Role.Image,
        ["AXScrollBar"] = Role.Scrollbar,
    };

    /// The buttons of a window's title bar: reads leave them out, as the Windows adapter leaves out the
    /// title bar (fact win.uia.titlebar-chrome), so `getByRole('button')` finds the app's buttons only.
    private static readonly HashSet<string> WindowChrome = new(StringComparer.Ordinal)
    {
        "AXCloseButton", "AXMinimizeButton", "AXZoomButton", "AXFullScreenButton", "AXToolbarButton",
    };

    /// Fact mac.role.listitem: the role of an element can depend on its parent (ADR 0008 lets the adapter
    /// decide, as a fact with a test). A direct child of an AXList is a list item; a row of an AXTable with
    /// one column and no header is a list item too (a plain list drawn by NSTableView); a row of any other
    /// table stays a row, and so does an outline row (E has no tree item role).
    /// A list inside a list is not an item (fact mac.ax.collection-sections): NSCollectionView puts its items in
    /// an AXSectionList with a zero frame, so as an item it would read as an off-screen row and hide its items.
    public static Role Map(string? axRole, string? axSubrole, ItemContext context) => context switch
    {
        ItemContext.List when axRole == "AXList" => Role.List,
        ItemContext.List => Role.Listitem,
        ItemContext.ListTable when axRole == "AXRow" && axSubrole != "AXOutlineRow" => Role.Listitem,
        _ => Map(axRole, axSubrole),
    };

    public static Role Map(string? axRole, string? axSubrole)
    {
        // A tab is a radio button with the AXTabButton subrole; other radio buttons have no role of
        // their own in the vocabulary.
        if (axRole == "AXRadioButton") return axSubrole == "AXTabButton" ? Role.Tabitem : Role.Other;
        return axRole is not null && ByRole.TryGetValue(axRole, out var r) ? r : Role.Other;
    }

    public static bool IsWindowChrome(string? axRole, string? axSubrole) =>
        axRole == "AXButton" && axSubrole is not null && WindowChrome.Contains(axSubrole);

    /// Roles whose AXValue 0/1 is a checked state (2 is mixed: no state).
    public static bool HasCheckedValue(string? axRole, string? axSubrole) =>
        axRole == "AXCheckBox" || (axRole == "AXRadioButton" && axSubrole != "AXTabButton");

    /// Roles whose AXValue is not a value on the wire: a checked state or a tab's selection.
    public static bool HasWireValue(string? axRole) => axRole is not ("AXCheckBox" or "AXRadioButton");

    /// Tables whose rows are items (AXRows, AXVisibleRows): reads take the rows on screen only and
    /// IItemLookup answers for the rest.
    public static bool IsItemTable(string? axRole) => axRole is "AXTable" or "AXOutline" or "AXGrid";

    /// Areas that clip what they contain: a descendant outside them is not on screen.
    public static bool Clips(string? axRole) => axRole is "AXScrollArea" or "AXWindow" or "AXSheet";

    /// What a parent says about its children's role (fact mac.role.listitem).
    public static ItemContext ContextOf(string? axRole, bool listTable) => axRole switch
    {
        "AXList" => ItemContext.List,
        "AXTable" when listTable => ItemContext.ListTable,
        _ => ItemContext.None,
    };
}

/// The parent of an element, as far as its role is concerned (fact mac.role.listitem).
internal enum ItemContext
{
    None,

    /// A direct child of an AXList.
    List,

    /// A child of a table with one column and no header.
    ListTable,
}
