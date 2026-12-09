using Pantomima.Model;

namespace Pantomima.Platform.Windows;

/// UIA ControlType ids (UIA_*ControlTypeId, 50000-50040) to the normalized roles. The one mapping
/// table of this adapter; anything not listed is `other`.
internal static class UiaRoles
{
    private static readonly Dictionary<int, Role> ByControlType = new()
    {
        [50000] = Role.Button,      // Button
        [50031] = Role.Button,      // SplitButton
        [50002] = Role.Checkbox,    // CheckBox
        [50003] = Role.Combobox,    // ComboBox
        [50004] = Role.Textbox,     // Edit
        [50030] = Role.Textbox,     // Document: Notepad's text area (fact win.uia.document-role)
        [50006] = Role.Image,       // Image
        [50007] = Role.Listitem,    // ListItem
        [50008] = Role.List,        // List
        [50009] = Role.Menu,        // Menu
        [50010] = Role.Menubar,     // MenuBar
        [50011] = Role.Menuitem,    // MenuItem
        [50014] = Role.Scrollbar,   // ScrollBar
        [50015] = Role.Slider,      // Slider
        [50018] = Role.Tab,         // Tab (the tab control)
        [50019] = Role.Tabitem,     // TabItem
        [50020] = Role.Text,        // Text
        [50021] = Role.Group,       // ToolBar
        [50026] = Role.Group,       // Group
        [50028] = Role.Table,       // DataGrid
        [50036] = Role.Table,       // Table
        [50029] = Role.Row,         // DataItem: a row of a DataGrid or a details list
        [50032] = Role.Window,      // Window
        [50033] = Role.Group,       // Pane
        [50034] = Role.Group,       // Header
        [50035] = Role.Cell,        // HeaderItem
        [50017] = Role.Group,       // StatusBar
    };

    public const int Text = 50020;

    /// The non-client title bar of a top-level window (System menu, Minimize, Maximize, Close). It is
    /// the OS's chrome, not the app's UI: the adapter leaves it out of every read, so
    /// `role=button` counts the app's buttons only (fact win.uia.titlebar-chrome).
    public const int TitleBar = 50037;

    /// A WPF Slider shows its template's Track parts as children: two nameless RepeatButtons (Button)
    /// and a Thumb. They are the slider's insides, not the app's buttons, and no other platform shows
    /// them: the adapter reads a slider as a leaf (fact win.wpf.slider-parts).
    public const int Slider = 50015;

    /// Rows whose cells a ReadSpec.ContentUnread read leaves out when they are off screen.
    public static readonly int[] Rows = [50029 /* DataItem */, 50007 /* ListItem */];

    /// The control types of a role, for a TreeFilter; empty for `other`, which no condition can name.
    public static IReadOnlyList<int> ControlTypes(Role role) =>
        role == Role.Other ? [] : ByControlType.Where(kv => kv.Value == role).Select(kv => kv.Key).ToList();

    public static Role Map(int controlType) => ByControlType.TryGetValue(controlType, out var r) ? r : Role.Other;
}
