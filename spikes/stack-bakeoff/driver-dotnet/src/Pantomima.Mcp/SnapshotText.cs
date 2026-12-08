using System.Text;
using Pantomima.Model;

namespace Pantomima.Mcp;

/// The snapshot tool's text: one node per line, indented two spaces per level:
/// `- role "name" [testId=..] [value=..] [disabled] [checked] [ref=eN]`.
public static class SnapshotText
{
    public static string Format(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var sb = new StringBuilder();
        var stack = new Stack<(Node Node, int Depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (n, depth) = stack.Pop();
            sb.Append(' ', depth * 2).Append("- ").Append(n.Role.WireName());
            if (!string.IsNullOrEmpty(n.Name)) sb.Append(" \"").Append(Escape(n.Name)).Append('"');
            if (!string.IsNullOrEmpty(n.TestId)) sb.Append(" [testId=").Append(n.TestId).Append(']');
            if (!string.IsNullOrEmpty(n.Value)) sb.Append(" [value=").Append(Escape(n.Value)).Append(']');
            if (n.Enabled == false) sb.Append(" [disabled]");
            if (n.Checked == true) sb.Append(" [checked]");
            sb.Append(" [ref=").Append(n.Ref).Append("]\n");
            for (var i = n.Children.Count - 1; i >= 0; i--) stack.Push((n.Children[i], depth + 1));
        }
        return sb.ToString();
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal)
        .Replace("\r", "\\r", StringComparison.Ordinal);
}
