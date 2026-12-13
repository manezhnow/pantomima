using System.Globalization;
using System.Text;
using Pantomima.Model;

namespace Pantomima.Mcp;

/// The snapshot tool's text: one node per line, indented two spaces per level:
/// `- role "name" [testId=..] [value=..] [disabled] [checked] [offscreen] [ref=eN]`.
internal static class SnapshotText
{
    public static string Format(SnapshotResult snapshot, int maxNodes)
    {
        var root = snapshot.Tree;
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
            if (n.Focused == true) sb.Append(" [focused]");
            if (n.Offscreen == true) sb.Append(" [offscreen]");
            if (n.ContentUnread == true) sb.Append(" [content not read]");
            sb.Append(" [ref=").Append(n.Ref).Append("]\n");
            for (var i = n.Children.Count - 1; i >= 0; i--) stack.Push((n.Children[i], depth + 1));
        }
        if (snapshot.Truncated)
            sb.Append(CultureInfo.InvariantCulture, $"(truncated at {maxNodes} nodes or the time limit: snapshot a smaller depth, or act by selector)\n");
        if (root.Children.Count > 0 && root.Children.All(w => w.Children.Count == 0))
            sb.Append("(the app has windows but their accessibility tree is empty: the app may still be starting, or it does not expose its UI to accessibility; try again, or use window_screenshot)\n");
        return sb.ToString();
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal)
        .Replace("\r", "\\r", StringComparison.Ordinal);
}
