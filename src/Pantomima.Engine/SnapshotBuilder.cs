using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Engine;

/// Turns a raw read into the wire tree, giving every node a ref. Pure.
internal static class SnapshotBuilder
{
    public sealed record Built(Node Tree, int NodeCount, bool Truncated, Dictionary<string, NodeId> Refs);

    /// `depth` counts levels under the synthetic application root (1 = windows only, 0 = the root
    /// alone). `nextRef` is the app's ref counter; it only grows, so a ref from an older snapshot
    /// never names a node of a newer one.
    public static Built Build(RawTree raw, Prop props, int? depth, int? maxNodes, Func<string> nextRef)
    {
        var refs = new Dictionary<string, NodeId>(StringComparer.Ordinal);
        var count = 1;
        var truncated = raw.Truncated;
        var rootRef = nextRef();
        var root = new Node { Ref = rootRef, Role = Role.Application, Name = raw.AppName };

        // Iterative pre-order walk: deep trees must not overflow the stack.
        var stack = new Stack<(RawNode Raw, List<Node> Into, int Level)>();
        if (depth is null or > 0)
            for (var i = raw.Windows.Count - 1; i >= 0; i--) stack.Push((raw.Windows[i], root.Children, 1));
        else if (raw.Windows.Count > 0) truncated = true;

        while (stack.Count > 0)
        {
            var (r, into, level) = stack.Pop();
            if (maxNodes is { } max && count >= max)
            {
                truncated = true;
                break;
            }
            var node = ToNode(r, props, nextRef());
            refs[node.Ref] = r.Id;
            into.Add(node);
            count++;
            if (depth is { } d && level >= d)
            {
                if (r.Children.Count > 0) truncated = true;
                continue;
            }
            for (var i = r.Children.Count - 1; i >= 0; i--) stack.Push((r.Children[i], node.Children, level + 1));
        }
        return new Built(root, count, truncated, refs);
    }

    /// Only the asked properties go on the wire, even when the adapter read more.
    private static Node ToNode(RawNode r, Prop props, string reference) => new()
    {
        Ref = reference,
        Role = r.Role,
        Name = props.HasFlag(Prop.Name) ? r.Name : null,
        TestId = props.HasFlag(Prop.TestId) ? r.TestId : null,
        Value = props.HasFlag(Prop.Value) ? r.Value : null,
        Enabled = props.HasFlag(Prop.Enabled) ? r.Enabled : null,
        Checked = props.HasFlag(Prop.Checked) ? r.Checked : null,
        Bounds = props.HasFlag(Prop.Bounds) ? r.Bounds : null,
        Focused = props.HasFlag(Prop.Focused) ? r.Focused : null,
        Offscreen = props.HasFlag(Prop.Offscreen) ? r.Offscreen : null,
        ContentUnread = r.ContentUnread ? true : null,
    };
}
