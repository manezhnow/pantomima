using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS;

/// Rows of AppKit tables that a read leaves out because they are off screen (facts mac.ax.offscreen-rows,
/// mac.ax.no-row-virtualization). A container is a table read with ReadField.ItemContainer.
public sealed partial class MacPlatform
{
    /// Rows asked for in one AXUIElementCopyAttributeValues call.
    private const int RowBatch = 256;

    private readonly CFRef _rowNames = CF.Array([AX.Identifier, AX.Title, AX.Description, AX.Children]);
    private readonly CFRef _textNames = CF.Array([AX.Role, AX.Title, AX.Description, AX.Value, AX.Children]);
    private readonly CFRef _shapeNames = CF.Array([AX.Header, AX.Columns]);

    /// AXUIElementGetAttributeValueCount of AXRows: the count without the rows.
    public int? Count(NodeId container, Budget b) => _thread.Run(() =>
    {
        SetTimeout(b);
        var e = Node(container).Element.Handle;
        nint count = 0;
        var code = Ax.Code("AXUIElementGetAttributeValueCount AXRows", () => AX.AXUIElementGetAttributeValueCount(e, AX.Rows, out count));
        if (code is AXError.NoValue or AXError.AttributeUnsupported) return (int?)null;
        if (code != AXError.Success) throw Ax.Translate("AXUIElementGetAttributeValueCount AXRows", code);
        return (int)count;
    });

    /// The first row whose AXIdentifier is the selector's testId, or whose name (its title, else its first
    /// text) is the selector's name. Rows come in ranges of AXRows; each row is one message with its
    /// identifier, names and children, its cells one more each until a text is found. Busy when the
    /// budget ends before the rows do.
    public NodeId? Find(NodeId container, Selector item, Budget b) => _thread.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Name is null && item.TestId is null) throw new PlatformException(PlatformFailure.Other, "an item is found by name or testId");
        SetTimeout(b);
        var id = Node(container);
        var table = id.Element.Handle;
        var deadline = AxTreeReader.Deadline.After(b);
        var context = IsListTable(table) ? ItemContext.ListTable : ItemContext.None;
        for (nint start = 0; ; start += RowBatch)
        {
            var rowsRef = IntPtr.Zero;
            var from = start;
            var code = Ax.Code("AXUIElementCopyAttributeValues AXRows", () => AX.AXUIElementCopyAttributeValues(table, AX.Rows, from, RowBatch, out rowsRef));
            if (code is AXError.NoValue or AXError.AttributeUnsupported) return (NodeId?)null;
            if (code == AXError.IllegalArgument && start > 0) return null; // past the last row
            if (code != AXError.Success) throw Ax.Translate("AXUIElementCopyAttributeValues AXRows", code);
            using var rows = new CFRef(rowsRef);
            var batch = CF.Items(rowsRef);
            foreach (var row in batch)
            {
                if (deadline.Passed)
                    throw new PlatformException(PlatformFailure.Busy, $"looking for {item} among the rows of {id.Describe()} outlived the call's budget (at row {start})");
                if (Matches(row, item)) return new AxNodeId(id.Pid, CFRef.Retain(row), "AXRow", null, default, context);
            }
            if (batch.Length < RowBatch) return null;
        }
    });

    /// One column and no header: the rows are list items (fact mac.role.listitem), as the tree read says.
    private bool IsListTable(IntPtr table)
    {
        var (values, v) = Multiple(table, _shapeNames);
        using (values)
            return v is not null && !AX.IsElement(v[0]) && CF.Items(v[1]).Count(AX.IsElement) == 1;
    }

    private bool Matches(IntPtr row, Selector item)
    {
        var (values, v) = Multiple(row, _rowNames);
        using (values)
        {
            if (v is null) return false;
            if (item.TestId is { } testId) return CF.ToStringOrNull(v[0]) == testId && (item.Name is null || NameOf(v, row) == item.Name);
            return NameOf(v, row) == item.Name;
        }
    }

    private string? NameOf(IntPtr[] v, IntPtr row) =>
        NonEmpty(CF.ToStringOrNull(v[1])) ?? NonEmpty(CF.ToStringOrNull(v[2])) ?? FirstText(v[3], 3);

    /// Fact mac.ax.name-chain: a row is named by its first text, depth first.
    private string? FirstText(IntPtr children, int depth)
    {
        if (depth == 0) return null;
        foreach (var child in CF.Items(children))
        {
            if (!AX.IsElement(child)) continue;
            var (values, v) = Multiple(child, _textNames);
            using (values)
            {
                if (v is null) continue;
                var name = NonEmpty(CF.ToStringOrNull(v[1])) ?? NonEmpty(CF.ToStringOrNull(v[2]))
                    ?? (CF.ToStringOrNull(v[0]) is "AXStaticText" or "AXTextField" ? NonEmpty(CF.ToStringOrNull(v[3])) : null);
                if ((name ?? FirstText(v[4], depth - 1)) is { } found) return found;
            }
        }
        return null;
    }

    /// One CopyMultipleAttributeValues; a vanished element reads as nothing (fact mac.ax.nodes-vanish).
    private static (CFRef? Values, IntPtr[]? Items) Multiple(IntPtr element, CFRef names)
    {
        var valuesRef = IntPtr.Zero;
        var n = names.Handle;
        var code = Ax.Code("AXUIElementCopyMultipleAttributeValues", () => AX.AXUIElementCopyMultipleAttributeValues(element, n, 0, out valuesRef));
        if (code is AXError.InvalidUIElement or AXError.IllegalArgument) return (null, null);
        if (code != AXError.Success) throw Ax.Translate("AXUIElementCopyMultipleAttributeValues", code);
        var items = CF.Items(valuesRef).Select(x => AX.IsError(x) ? IntPtr.Zero : x).ToArray();
        return (new CFRef(valuesRef), items);
    }

    private static string? NonEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    /// AXScrollToVisible: the row into view (fact mac.ax.offscreen-rows). Selects nothing.
    public void Realize(NodeId item, Budget b) => _thread.Run(() =>
    {
        SetTimeout(b);
        var e = Node(item).Element.Handle;
        Press(e, AX.ScrollToVisible, "AXScrollToVisible");
    });
}
