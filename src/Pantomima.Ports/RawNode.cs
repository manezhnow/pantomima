using Pantomima.Model;

namespace Pantomima.Ports;

/// One element as an adapter read it. Only the fields the ReadSpec asked for are set.
public sealed class RawNode
{
    public required NodeId Id { get; init; }
    public required Role Role { get; init; }
    public string? Name { get; set; }
    public string? TestId { get; set; }
    public string? Value { get; set; }
    public bool? Enabled { get; set; }
    public bool? Checked { get; set; }
    public Bounds? Bounds { get; set; }
    public bool? Focused { get; set; }
    public bool? Offscreen { get; set; }
    public bool? Selected { get; set; }
    public bool? Expanded { get; set; }
    public bool? ItemContainer { get; set; }

    /// An off-screen row read without its children (<see cref="ReadSpec.ContentUnread"/>).
    public bool ContentUnread { get; set; }

    public List<RawNode> Children { get; init; } = [];
}

/// Every top-level window of one app, read in one go.
public sealed record RawTree(string AppName, IReadOnlyList<RawNode> Windows)
{
    /// The adapter stopped at ReadSpec.MaxNodes.
    public bool Truncated { get; init; }
}
