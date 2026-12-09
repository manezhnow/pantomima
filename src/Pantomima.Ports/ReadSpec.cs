using Pantomima.Model;

namespace Pantomima.Ports;

/// What a read asks the OS for. Fields not in `Fields` are not read at all (ADR 0001-E: the ReadSpec
/// rule); the role is always read.
public readonly record struct ReadSpec(ReadField Fields, int? MaxDepth = null, int? MaxNodes = null)
{
    public static ReadSpec RolesOnly => new(ReadField.None);

    /// A filter the OS applies in the app's process (fact win.uia.tree-filter): the read may return
    /// only its root and the descendants that match the filter's role, name and testId, each under its
    /// nearest returned ancestor. `text` is never part of it: no OS filters substrings. A filter only
    /// narrows the read; the engine still decides every match itself, so an adapter that cannot filter
    /// may return the whole subtree.
    public Selector? Filter { get; init; }

    /// Rows (`row`, `listitem`) that are not on screen come back without their children, marked
    /// <see cref="RawNode.ContentUnread"/>: their own fields are read, their cells are not (facts
    /// win.uia.offscreen-win32-rows, mac.ax.offscreen-rows). Reading the cells of every row of a long
    /// list is what made `count` take 75-84 s in D.
    public bool ContentUnread { get; init; }

    /// The roles whose children <see cref="ContentUnread"/> leaves out when they are off screen.
    public static bool IsRow(Role role) => role is Role.Row or Role.Listitem;

    public bool Has(ReadField f) => (Fields & f) == f;

    public ReadSpec With(ReadField more) => this with { Fields = Fields | more };

    /// The fields that back the wire properties of a snapshot.
    public static ReadField FromProps(Prop props)
    {
        var f = ReadField.None;
        if (props.HasFlag(Prop.Name)) f |= ReadField.Name;
        if (props.HasFlag(Prop.TestId)) f |= ReadField.TestId;
        if (props.HasFlag(Prop.Value)) f |= ReadField.Value;
        if (props.HasFlag(Prop.Enabled)) f |= ReadField.Enabled;
        if (props.HasFlag(Prop.Checked)) f |= ReadField.Checked;
        if (props.HasFlag(Prop.Bounds)) f |= ReadField.Bounds;
        if (props.HasFlag(Prop.Focused)) f |= ReadField.Focused;
        if (props.HasFlag(Prop.Offscreen)) f |= ReadField.Offscreen;
        return f;
    }
}

/// Element properties an adapter can read. `Selected` and `Expanded` are not wire properties:
/// they exist so the engine can check the proofs of select and expand routes.
[Flags]
public enum ReadField
{
    None = 0,
    Name = 1 << 0,
    TestId = 1 << 1,
    Value = 1 << 2,
    Enabled = 1 << 3,
    Checked = 1 << 4,
    Bounds = 1 << 5,
    Focused = 1 << 6,
    Offscreen = 1 << 7,
    Selected = 1 << 8,
    Expanded = 1 << 9,

    /// Whether the node is a virtualizing container that <see cref="IItemLookup"/> can search.
    ItemContainer = 1 << 10,
}
