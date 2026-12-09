using Pantomima.Model;

namespace Pantomima.Ports;

/// What a read asks the OS for. Fields not in `Fields` are not read at all (ADR 0001-E: the ReadSpec
/// rule); the role is always read.
public readonly record struct ReadSpec(ReadField Fields, int? MaxDepth = null, int? MaxNodes = null)
{
    public static ReadSpec RolesOnly => new(ReadField.None);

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
}
