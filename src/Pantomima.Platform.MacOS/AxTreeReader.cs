using System.Diagnostics;
using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS;

/// Reads AX subtrees with one AXUIElementCopyMultipleAttributeValues call per element: every asked
/// attribute plus AXChildren in a single message to the app (fact mac.ax.batch-attributes). Runs on
/// the platform thread only.
internal sealed class AxTreeReader
{
    /// The attributes one read asks for, and where each sits in the reply.
    internal sealed class Layout
    {
        public readonly List<IntPtr> Names = [];
        public readonly int Role, Subrole;
        public readonly int Children = -1, Title = -1, Description = -1, Identifier = -1, Value = -1,
            Enabled = -1, Focused = -1, Position = -1, Size = -1, Selected = -1, Expanded = -1;

        private int Add(IntPtr name)
        {
            var i = Names.IndexOf(name);
            if (i >= 0) return i;
            Names.Add(name);
            return Names.Count - 1;
        }

        public Layout(ReadSpec spec, bool children)
        {
            var f = spec.Fields;
            Role = Add(AX.Role);
            Subrole = Add(AX.Subrole);
            if (children) Children = Add(AX.Children);
            if ((f & ReadField.Name) != 0)
            {
                // Fact mac.ax.name-chain: AXTitle, then AXDescription, then the AXValue of a static text.
                Title = Add(AX.Title);
                Description = Add(AX.Description);
                Value = Add(AX.Value);
            }
            if ((f & ReadField.TestId) != 0) Identifier = Add(AX.Identifier);
            if ((f & (ReadField.Value | ReadField.Checked | ReadField.Selected)) != 0) Value = Add(AX.Value);
            if ((f & ReadField.Enabled) != 0) Enabled = Add(AX.Enabled);
            if ((f & ReadField.Focused) != 0) Focused = Add(AX.Focused);
            // Visibility and contentUnread come from frames, clipped by the window and scroll areas.
            if ((f & (ReadField.Bounds | ReadField.Offscreen)) != 0 || spec.ContentUnread)
            {
                Position = Add(AX.Position);
                Size = Add(AX.Size);
            }
            if ((f & ReadField.Selected) != 0) Selected = Add(AX.Selected);
            if ((f & ReadField.Expanded) != 0) Expanded = Add(AX.Expanded);
        }
    }

    private readonly Dictionary<(ReadField, bool, bool), (Layout Layout, CFRef Array)> _layouts = [];

    internal (Layout Layout, CFRef Array) LayoutFor(ReadSpec spec, bool children)
    {
        var key = (spec.Fields, spec.ContentUnread, children);
        if (_layouts.TryGetValue(key, out var l)) return l;
        var layout = new Layout(spec, children);
        l = (layout, CF.Array(layout.Names));
        _layouts[key] = l;
        return l;
    }

    private readonly CFRef _tableNames = CF.Array([AX.Header, AX.VisibleRows, AX.Columns]);

    /// A table's header and its rows on screen, in one message, and whether it is a plain list (one column,
    /// no header: fact mac.role.listitem); null when the element has no AXVisibleRows (then its AXChildren
    /// are its children).
    /// Fact mac.menu.bar-on-app: a menu of the menu bar is in the tree, with every item, even when closed;
    /// reading those items costs 30-90 ms a snapshot. Only the open one (its bar item is AXSelected) is read.
    internal static bool MenuShown(IntPtr barItem)
    {
        var value = IntPtr.Zero;
        var code = Ax.Code("AXSelected of AXMenuBarItem", () => AX.AXUIElementCopyAttributeValue(barItem, AX.Selected, out value));
        if (code != AXError.Success) return false;
        using var v = new CFRef(value);
        return CF.ToBool(value) == true;
    }

    internal TableChildren? VisibleRowsAndHeader(IntPtr table)
    {
        var valuesRef = IntPtr.Zero;
        var names = _tableNames.Handle;
        var code = Ax.Code("AXUIElementCopyMultipleAttributeValues AXVisibleRows", () => AX.AXUIElementCopyMultipleAttributeValues(table, names, 0, out valuesRef));
        if (code != AXError.Success) throw Ax.Translate("AXUIElementCopyMultipleAttributeValues AXVisibleRows", code);
        var values = new CFRef(valuesRef);
        var v = CF.Items(valuesRef);
        if (v.Length < 2 || !CF.IsArray(v[1]))
        {
            values.Dispose();
            return null;
        }
        var items = new List<IntPtr>();
        var header = AX.IsElement(v[0]);
        if (header) items.Add(v[0]);
        items.AddRange(CF.Items(v[1]));
        var columns = v.Length > 2 ? CF.Items(v[2]).Count(AX.IsElement) : 0;
        return new TableChildren(values, items, ListTable: !header && columns == 1);
    }

    /// Borrowed elements, valid while the reply lives.
    internal sealed class TableChildren(CFRef reply, IReadOnlyList<IntPtr> items, bool ListTable) : IDisposable
    {
        public IReadOnlyList<IntPtr> Items { get; } = items;

        /// One column and no header: its rows are list items.
        public bool IsList { get; } = ListTable;

        public void Dispose() => reply.Dispose();
    }

    /// Reads `at` and its subtree. `keep` names the element the result's root is (the caller's own id),
    /// so a re-read of a node keeps its identity. New elements are retained and handed to `track`.
    public ReadResult Read(AxNodeId at, ReadSpec spec, Epoch epoch, Budget budget, Action<CFRef> track)
    {
        var walk = new Walk(this, at.Pid, spec, epoch, Deadline.After(budget), track);
        var root = walk.Read(at.Element.Handle, 0, Clip.None, keep: at)
            ?? throw new PlatformException(PlatformFailure.Gone, $"{at.Describe()} is gone, or is window chrome that reads leave out");
        return new ReadResult(root) { Truncated = walk.Truncated };
    }

    /// The end of a read's budget. A deadline, not a wait: the adapter never sleeps here.
    internal readonly record struct Deadline(long At)
    {
        public static Deadline After(Budget b) =>
            new(Stopwatch.GetTimestamp() + (long)(Math.Max(0, Math.Min(b.Remaining.TotalSeconds, 3600)) * Stopwatch.Frequency));

        public bool Passed => Stopwatch.GetTimestamp() > At;
    }

    /// The visible area a node is clipped by: its window and the scroll areas it sits in.
    internal readonly record struct Clip(Bounds? Area)
    {
        public static Clip None => new(null);

        public Clip Narrow(Bounds frame) => Area is not { } a ? new(frame) : new(Intersect(a, frame));

        /// True: not on screen. Null: the frame was not read.
        public bool? Hides(Bounds? frame)
        {
            if (frame is not { } f) return null;
            if (f.IsEmpty) return true;
            if (Area is not { } a) return false;
            return Intersect(a, f).IsEmpty;
        }

        private static Bounds Intersect(Bounds a, Bounds b)
        {
            var x = Math.Max(a.X, b.X);
            var y = Math.Max(a.Y, b.Y);
            return new Bounds(x, y, Math.Min(a.X + a.W, b.X + b.W) - x, Math.Min(a.Y + a.H, b.Y + b.H) - y);
        }
    }

    private sealed class Walk(AxTreeReader owner, int pid, ReadSpec spec, Epoch epoch, Deadline deadline, Action<CFRef> track)
    {
        private int _count;
        public bool Truncated { get; private set; }

        /// One element and its subtree. Null when the element vanished mid-read (fact
        /// mac.ax.nodes-vanish) or is window chrome; a vanished root is Gone.
        public RawNode? Read(IntPtr element, int depth, Clip clip, AxNodeId? keep = null, ItemContext context = ItemContext.None)
        {
            if (deadline.Passed)
                throw new PlatformException(PlatformFailure.Busy, "the read of the AX tree outlived the call's budget");
            var wantChildren = spec.MaxDepth is not { } max || depth < max;
            var (layout, names) = owner.LayoutFor(spec, wantChildren);
            var valuesRef = IntPtr.Zero;
            var namesRef = names.Handle;
            var code = Ax.Code("AXUIElementCopyMultipleAttributeValues", () => AX.AXUIElementCopyMultipleAttributeValues(element, namesRef, 0, out valuesRef));
            if (code is AXError.InvalidUIElement or AXError.IllegalArgument && depth > 0) return null;
            if (code != AXError.Success) throw Ax.Translate("AXUIElementCopyMultipleAttributeValues", code);
            using var values = new CFRef(valuesRef);
            var v = CF.Items(valuesRef);
            IntPtr At(int i) => i >= 0 && i < v.Length && !AX.IsError(v[i]) ? v[i] : IntPtr.Zero;

            var axRole = CF.ToStringOrNull(At(layout.Role));
            var axSubrole = CF.ToStringOrNull(At(layout.Subrole));
            if (AxRoles.IsWindowChrome(axRole, axSubrole)) return null;
            if (keep is not null) context = keep.Context;
            var role = AxRoles.Map(axRole, axSubrole, context);
            AxNodeId id;
            if (keep is not null) id = keep;
            else
            {
                var handle = CFRef.Retain(element);
                track(handle);
                id = new AxNodeId(pid, handle, axRole ?? "?", axSubrole, epoch, context);
            }
            var node = new RawNode { Id = id, Role = role };
            _count++;

            var rawValue = At(layout.Value);
            var valueText = CF.ToText(rawValue);
            if (spec.Has(ReadField.Name))
            {
                node.Name = NonEmpty(CF.ToStringOrNull(At(layout.Title)))
                    ?? NonEmpty(CF.ToStringOrNull(At(layout.Description)))
                    ?? (role == Role.Text ? NonEmpty(valueText) : null);
            }
            if (spec.Has(ReadField.TestId)) node.TestId = NonEmpty(CF.ToStringOrNull(At(layout.Identifier)));
            if (spec.Has(ReadField.Value) && AxRoles.HasWireValue(axRole)) node.Value = valueText;
            if (spec.Has(ReadField.Enabled)) node.Enabled = CF.ToBool(At(layout.Enabled));
            if (spec.Has(ReadField.Focused)) node.Focused = CF.ToBool(At(layout.Focused)) ?? false;
            if (spec.Has(ReadField.Checked) && AxRoles.HasCheckedValue(axRole, axSubrole))
                node.Checked = CF.ToDouble(rawValue) switch { 0 => false, 1 => true, _ => null };
            if (spec.Has(ReadField.Selected))
                node.Selected = axSubrole == "AXTabButton" ? CF.ToDouble(rawValue) == 1 : CF.ToBool(At(layout.Selected));
            if (spec.Has(ReadField.Expanded)) node.Expanded = CF.ToBool(At(layout.Expanded));

            Bounds? frame = null;
            if (AX.Pair(At(layout.Position), AXValueType.CGPoint) is { } pos && AX.Pair(At(layout.Size), AXValueType.CGSize) is { } size)
                frame = new Bounds(pos.A, pos.B, size.A, size.B);
            if (spec.Has(ReadField.Bounds)) node.Bounds = frame;
            var offscreen = clip.Hides(frame);
            if (spec.Has(ReadField.Offscreen)) node.Offscreen = offscreen;
            if (frame is { } fr && AxRoles.Clips(axRole)) clip = clip.Narrow(fr);

            if (wantChildren)
            {
                if (spec.ContentUnread && ReadSpec.IsRow(role) && offscreen == true)
                {
                    // An off-screen row: its own fields only (fact mac.ax.offscreen-rows).
                    node.ContentUnread = true;
                    return node;
                }
                // Fact mac.ax.offscreen-rows: a table's own AXChildren holds every row, and reading each costs
                // a message (about 10 ms for an AppKit row off screen). Its children here are its header and
                // the rows on screen (AXVisibleRows); IItemLookup counts and finds the others.
                if (axRole == "AXMenuBarItem" && !MenuShown(element)) return node;
                using var tableChildren = AxRoles.IsItemTable(axRole) ? owner.VisibleRowsAndHeader(element) : null;
                if (tableChildren is not null && spec.Has(ReadField.ItemContainer)) node.ItemContainer = true;
                var childContext = AxRoles.ContextOf(axRole, tableChildren?.IsList == true);
                foreach (var child in tableChildren?.Items ?? CF.Items(At(layout.Children)))
                {
                    if (!AX.IsElement(child)) continue;
                    if (spec.MaxNodes is { } maxNodes && _count >= maxNodes)
                    {
                        Truncated = true;
                        break;
                    }
                    if (Read(child, depth + 1, clip, context: childContext) is { } c) node.Children.Add(c);
                    if (Truncated) break;
                }
                // A table row (or a list item drawn as one) has no title of its own: it is named by its first text (fact mac.ax.name-chain).
                if (role is Role.Row or Role.Listitem && spec.Has(ReadField.Name) && node.Name is null) node.Name = FirstText(node);
            }
            return node;
        }

        private static string? NonEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

        private static string? FirstText(RawNode row)
        {
            var stack = new Stack<RawNode>(row.Children.AsEnumerable().Reverse());
            while (stack.Count > 0)
            {
                var n = stack.Pop();
                if (!string.IsNullOrEmpty(n.Name)) return n.Name;
                for (var i = n.Children.Count - 1; i >= 0; i--) stack.Push(n.Children[i]);
            }
            return null;
        }
    }
}
