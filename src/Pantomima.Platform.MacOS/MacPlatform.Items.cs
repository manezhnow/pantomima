using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS;

/// Rows of AppKit tables that a read leaves out because they are off screen (facts mac.ax.offscreen-rows,
/// mac.ax.no-row-virtualization, mac.ax.offscreen-text-needs-view). A container is a table read with
/// ReadField.ItemContainer. AXRows counts every row at once, but a row's text exists only once AppKit made
/// its view: asking an off-screen row for it costs about 10 ms. So Find looks at the rows on screen and
/// says OffScreen for the rest, and Reveal (the path of actions) pages through the table with its scroll
/// bar, reading only the rows each page shows.
public sealed partial class MacPlatform
{
    private readonly CFRef _rowNames = CF.Array([AX.Identifier, AX.Title, AX.Description, AX.Children]);
    private readonly CFRef _textNames = CF.Array([AX.Role, AX.Title, AX.Description, AX.Value, AX.Children]);
    private readonly CFRef _shapeNames = CF.Array([AX.Header, AX.Columns]);
    private readonly CFRef _visibleNames = CF.Array([AX.VisibleRows]);

    /// Fact mac.ax.offscreen-text-needs-view: no name or test id of a row off screen without a scroll.
    public bool FindsOffScreen => false;

    /// AXUIElementGetAttributeValueCount of AXRows: the count without the rows.
    public int? Count(NodeId container, Budget b) => _thread.Run(() =>
    {
        SetTimeout(b);
        return RowCount(Node(container).Element.Handle);
    });

    /// The row on screen whose AXIdentifier is the selector's testId, or whose name (its title, else its
    /// first text) is the selector's name. Null when every row is on screen and none matches; OffScreen
    /// when rows off screen could hold it.
    public NodeId? Find(NodeId container, Selector item, Budget b) => _thread.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(item);
        RequireKey(item);
        SetTimeout(b);
        var id = Node(container);
        var table = id.Element.Handle;
        var deadline = AxTreeReader.Deadline.After(b);
        using var visible = VisibleRows(table);
        var row = Match(visible.Items, item, deadline, id);
        if (row != IntPtr.Zero) return Row(id, table, row);
        if (RowCount(table) is { } count && count > visible.Items.Length)
            throw new PlatformException(PlatformFailure.OffScreen,
                $"{item} is not among the {visible.Items.Length} rows of {id.Describe()} on screen, and the other {count - visible.Items.Length} have no text until they are scrolled into view",
                "macOS AX gives a row's text only once it is on screen (fact mac.ax.offscreen-text-needs-view): an action scrolls to it, count and expect see the rows on screen");
        return (NodeId?)null;
    });

    /// Pages through the table from the top until a page shows the row (an AppKit row has no
    /// AXScrollToVisible: the table's scroll bar moves instead, as a user would drag it). Each page is
    /// checked to show its last row before it is read; Busy when the budget ends first.
    public NodeId? Reveal(NodeId container, Selector item, Budget b) => _thread.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(item);
        RequireKey(item);
        SetTimeout(b);
        var id = Node(container);
        var table = id.Element.Handle;
        var deadline = AxTreeReader.Deadline.After(b);
        IntPtr found;
        using (var visible = VisibleRows(table))
        {
            found = Match(visible.Items, item, deadline, id);
            if (found != IntPtr.Zero) return Row(id, table, found);
        }
        if (RowCount(table) is not { } count) return (NodeId?)null;
        var page = 1;
        using (var visible = VisibleRows(table)) page = Math.Max(1, visible.Items.Length - 1);
        for (var last = Math.Min(page, count - 1); ; last = Math.Min(last + page, count - 1))
        {
            using var target = RowAt(table, last);
            if (target is null) return null;
            ScrollTo(table, last, count);
            using var shown = PageShowing(table, target.Handle, deadline, id, last);
            found = Match(shown.Items, item, deadline, id);
            if (found != IntPtr.Zero) return Row(id, table, found);
            if (last >= count - 1) return null;
        }
    });

    /// The row into view: AXScrollToVisible where the element has it, else the table's scroll bar moved
    /// to the row's AXIndex.
    public void Realize(NodeId item, Budget b) => _thread.Run(() =>
    {
        SetTimeout(b);
        var e = Node(item).Element.Handle;
        var code = Ax.Code("AXScrollToVisible", () => AX.AXUIElementPerformAction(e, AX.ScrollToVisible));
        if (code is AXError.Success or AXError.CannotComplete) return;
        if (code is not (AXError.ActionUnsupported or AXError.AttributeUnsupported)) throw Ax.Translate("AXScrollToVisible", code);
        using var table = Copy(e, AX.Parent, "AXParent");
        using var index = Copy(e, AX.Index, "AXIndex");
        if (table is null || index is null || CF.ToDouble(index.Handle) is not { } i || RowCount(table.Handle) is not { } count)
            throw new PlatformException(PlatformFailure.NoSemanticRoute, $"{Node(item).Describe()} has neither AXScrollToVisible nor an AXIndex in a table");
        ScrollTo(table.Handle, (int)i, count);
    });

    /// Moves the vertical scroll bar of the table's scroll area so that row `index` is about in the middle
    /// of the page.
    private void ScrollTo(IntPtr table, int index, int count)
    {
        using var area = Copy(table, AX.Parent, "AXParent");
        using var bar = area is null ? null : Copy(area.Handle, AX.VerticalScrollBar, "AXVerticalScrollBar");
        if (bar is null || !AX.IsElement(bar.Handle))
            throw new PlatformException(PlatformFailure.NoSemanticRoute, "the table has no vertical scroll bar to bring a row into view");
        int shown;
        using (var visible = VisibleRows(table)) shown = Math.Max(1, visible.Items.Length);
        var span = Math.Max(1, count - shown);
        var fraction = Math.Clamp((index - (shown / 2.0)) / span, 0, 1);
        using var value = CF.Number(fraction);
        var b = bar.Handle;
        var v = value.Handle;
        Ax.Call("set AXValue of the scroll bar", () => AX.AXUIElementSetAttributeValue(b, AX.Value, v));
    }

    private static void RequireKey(Selector item)
    {
        if (item.Name is null && item.TestId is null) throw new PlatformException(PlatformFailure.Other, "an item is found by name or testId");
    }

    private AxNodeId Row(AxNodeId table, IntPtr tableElement, IntPtr row) =>
        new(table.Pid, CFRef.Retain(row), "AXRow", null, default, IsListTable(tableElement) ? ItemContext.ListTable : ItemContext.None);

    /// AXVisibleRows once the scroll to row `index` reached the app: the page holds the row.
    private Rows PageShowing(IntPtr table, IntPtr target, AxTreeReader.Deadline deadline, AxNodeId id, int index)
    {
        while (true)
        {
            var visible = VisibleRows(table);
            if (visible.Items.Any(r => CF.CFEqual(r, target))) return visible;
            visible.Dispose();
            if (deadline.Passed)
                throw new PlatformException(PlatformFailure.Busy, $"row {index} of {id.Describe()} did not come into view before the call's budget ended");
            // pacing: AppKit lays the table out after the scroll bar moved; the next look is a moment later.
            System.Threading.Thread.Sleep(10);
        }
    }

    private static int? RowCount(IntPtr table)
    {
        nint count = 0;
        var code = Ax.Code("AXUIElementGetAttributeValueCount AXRows", () => AX.AXUIElementGetAttributeValueCount(table, AX.Rows, out count));
        if (code is AXError.NoValue or AXError.AttributeUnsupported) return null;
        if (code != AXError.Success) throw Ax.Translate("AXUIElementGetAttributeValueCount AXRows", code);
        return (int)count;
    }

    /// Row `index` of AXRows, retained with the reply that holds it.
    private static CFRef? RowAt(IntPtr table, int index)
    {
        var rowsRef = IntPtr.Zero;
        var code = Ax.Code("AXUIElementCopyAttributeValues AXRows", () => AX.AXUIElementCopyAttributeValues(table, AX.Rows, index, 1, out rowsRef));
        if (code is AXError.NoValue or AXError.AttributeUnsupported or AXError.IllegalArgument) return null;
        if (code != AXError.Success) throw Ax.Translate("AXUIElementCopyAttributeValues AXRows", code);
        using var rows = new CFRef(rowsRef);
        var items = CF.Items(rowsRef);
        return items.Length == 0 || !AX.IsElement(items[0]) ? null : CFRef.Retain(items[0]);
    }

    /// AXVisibleRows, borrowed from the reply this holds.
    private Rows VisibleRows(IntPtr table)
    {
        var (values, v) = Multiple(table, _visibleNames);
        return new Rows(values, v is null ? [] : CF.Items(v[0]).Where(AX.IsElement).ToArray());
    }

    private sealed class Rows(CFRef? reply, IntPtr[] items) : IDisposable
    {
        public IntPtr[] Items { get; } = items;

        public void Dispose() => reply?.Dispose();
    }

    private IntPtr Match(IntPtr[] rows, Selector item, AxTreeReader.Deadline deadline, AxNodeId id)
    {
        foreach (var row in rows)
        {
            if (deadline.Passed)
                throw new PlatformException(PlatformFailure.Busy, $"looking for {item} among the rows of {id.Describe()} outlived the call's budget");
            if (Matches(row, item)) return row;
        }
        return IntPtr.Zero;
    }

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
            if (item.TestId is { } testId) return CF.ToStringOrNull(v[0]) == testId && (item.Name is null || NameOf(v) == item.Name);
            return NameOf(v) == item.Name;
        }
    }

    private string? NameOf(IntPtr[] v) =>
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
}
