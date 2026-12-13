using System.Globalization;
using System.Text;
using Pantomima.Model;

namespace Pantomima.Client.NUnit;

/// An accessibility tree as an indented outline, one element a line, for a person reading a failure:
/// <c>button "Save" testId=save [disabled] @(10,20 80x24)</c>.
public static class TreeOutline
{
    public static string Render(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var sb = new StringBuilder();
        Write(sb, root, 0);
        return sb.ToString();
    }

    private static void Write(StringBuilder sb, Node n, int depth)
    {
        sb.Append(' ', depth * 2).Append(n.Role.WireName());
        if (n.Name is { } name) sb.Append(" \"").Append(name).Append('"');
        if (n.TestId is { } id) sb.Append(" testId=").Append(id);
        if (n.Value is { } value) sb.Append(" value=\"").Append(value).Append('"');
        var flags = new List<string>();
        if (n.Enabled == false) flags.Add("disabled");
        if (n.Checked == true) flags.Add("checked");
        if (n.Focused == true) flags.Add("focused");
        if (n.Offscreen == true) flags.Add("offscreen");
        if (n.ContentUnread == true) flags.Add("content unread");
        if (flags.Count > 0) sb.Append(" [").Append(string.Join(", ", flags)).Append(']');
        if (n.Bounds is { } b)
            sb.Append(CultureInfo.InvariantCulture, $" @({b.X:0},{b.Y:0} {b.W:0}x{b.H:0})");
        sb.Append('\n');
        foreach (var c in n.Children) Write(sb, c, depth + 1);
    }
}
