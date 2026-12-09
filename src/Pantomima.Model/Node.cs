using System.Text.Json.Serialization;

namespace Pantomima.Model;

public sealed record Bounds(
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("w")] double W,
    [property: JsonPropertyName("h")] double H)
{
    public bool IsEmpty => W <= 0 || H <= 0;
}

/// One node of a snapshot, as it goes on the wire. Properties that were not read stay null and are
/// left out of the JSON.
public sealed class Node
{
    public required string Ref { get; init; }
    public required Role Role { get; init; }
    public string? Name { get; init; }
    public string? TestId { get; init; }
    public string? Value { get; init; }
    public bool? Enabled { get; init; }
    public bool? Checked { get; init; }
    public Bounds? Bounds { get; init; }
    public bool? Focused { get; init; }
    public bool? Offscreen { get; init; }

    /// True for an off-screen row whose children were not read (its cells are not in `children`).
    public bool? ContentUnread { get; init; }

    public List<Node> Children { get; init; } = [];
}

/// Properties a snapshot may ask for (`props`). `role` and `ref` are always present.
[Flags]
public enum Prop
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
    All = Name | TestId | Value | Enabled | Checked | Bounds | Focused | Offscreen,
}

public static class Props
{
    private static readonly Dictionary<string, Prop> ByWireName = new(StringComparer.Ordinal)
    {
        ["name"] = Prop.Name,
        ["testId"] = Prop.TestId,
        ["value"] = Prop.Value,
        ["enabled"] = Prop.Enabled,
        ["checked"] = Prop.Checked,
        ["bounds"] = Prop.Bounds,
        ["focused"] = Prop.Focused,
        ["offscreen"] = Prop.Offscreen,
    };

    public static bool TryParse(string? wireName, out Prop prop) =>
        ByWireName.TryGetValue(wireName ?? "", out prop);

    public static IEnumerable<string> WireNames => ByWireName.Keys;
}
