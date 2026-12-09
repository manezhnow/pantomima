using System.Diagnostics;
using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS;

/// Reads AX subtrees with one AXUIElementCopyMultipleAttributeValues call per element: every asked
/// attribute plus AXChildren in a single IPC round trip (SPEC: snapshot on macOS).
internal sealed class AxTreeReader
{
    /// The attributes one read asks for, and where each sits in the reply.
    private sealed class Layout
    {
        public readonly List<IntPtr> Names = [];
        public int Role, Subrole, Children = -1, Title = -1, Description = -1, Identifier = -1, Value = -1,
            Enabled = -1, Focused = -1, Position = -1, Size = -1, Selected = -1, Expanded = -1;

        private int Add(IntPtr name)
        {
            var i = Names.IndexOf(name);
            if (i >= 0) return i;
            Names.Add(name);
            return Names.Count - 1;
        }

        public Layout(ReadField f, bool children)
        {
            Role = Add(AX.Role);
            Subrole = Add(AX.Subrole);
            if (children) Children = Add(AX.Children);
            if ((f & ReadField.Name) != 0)
            {
                Title = Add(AX.Title);
                Description = Add(AX.Description);
                Value = Add(AX.Value); // static texts and rows take their name from it
            }
            if ((f & ReadField.TestId) != 0) Identifier = Add(AX.Identifier);
            if ((f & (ReadField.Value | ReadField.Checked | ReadField.Selected)) != 0) Value = Add(AX.Value);
            if ((f & ReadField.Enabled) != 0) Enabled = Add(AX.Enabled);
            if ((f & ReadField.Focused) != 0) Focused = Add(AX.Focused);
            if ((f & (ReadField.Bounds | ReadField.Offscreen)) != 0)
            {
                Position = Add(AX.Position);
                Size = Add(AX.Size);
            }
            if ((f & ReadField.Selected) != 0) Selected = Add(AX.Selected);
            if ((f & ReadField.Expanded) != 0) Expanded = Add(AX.Expanded);
        }
    }

    private readonly Dictionary<(ReadField, bool), (Layout Layout, CFRef Array)> _layouts = [];

    private (Layout Layout, CFRef Array) LayoutFor(ReadField fields, bool children)
    {
        if (_layouts.TryGetValue((fields, children), out var l)) return l;
        var layout = new Layout(fields, children);
        l = (layout, CF.Array(layout.Names));
        _layouts[(fields, children)] = l;
        return l;
    }

    /// Reads `windows` and their subtrees. Stops with Busy when the read outlives its budget.
    public List<RawNode> ReadWindows(int pid, IReadOnlyList<IntPtr> windows, ReadSpec spec, TimeSpan budget, out bool truncated)
    {
        var walk = new Walk(this, pid, spec, Stopwatch.StartNew(), budget);
        var result = new List<RawNode>();
        foreach (var w in windows)
        {
            if (walk.Read(w, 0) is { } node) result.Add(node);
            if (walk.Truncated) break;
        }
        truncated = walk.Truncated;
        return result;
    }

    /// Reads one element, without children.
    public RawNode ReadOne(AxNodeId id, ReadSpec spec)
    {
        var walk = new Walk(this, id.Pid, spec with { MaxDepth = 0 }, Stopwatch.StartNew(), TimeSpan.MaxValue);
        return walk.Read(id.Element.DangerousGetHandle(), 0, keep: id)
            ?? throw new PlatformException(PlatformFailure.Gone, "the element is gone");
    }

    private sealed class Walk(AxTreeReader owner, int pid, ReadSpec spec, Stopwatch clock, TimeSpan budget)
    {
        private int _count;
        public bool Truncated { get; private set; }

        /// One element and its subtree; null when the element vanished mid-read.
        public RawNode? Read(IntPtr element, int depth, AxNodeId? keep = null)
        {
            if (clock.Elapsed > budget)
                throw new PlatformException(PlatformFailure.Busy, $"reading the AX tree took longer than {budget.TotalMilliseconds:0} ms");
            var wantChildren = spec.MaxDepth is not { } max || depth < max;
            var (layout, names) = owner.LayoutFor(spec.Fields, wantChildren);
            var code = AX.AXUIElementCopyMultipleAttributeValues(element, names.DangerousGetHandle(), 0, out var valuesRef);
            if (code is AX.InvalidUIElement or AX.IllegalArgument) return null;
            AxErrors.Check(code, "AXUIElementCopyMultipleAttributeValues");
            using var values = new CFRef(valuesRef);
            var v = CF.Items(valuesRef);
            IntPtr At(int i) => i >= 0 && i < v.Length && !AX.IsError(v[i]) ? v[i] : IntPtr.Zero;

            var axRole = CF.ToStringOrNull(At(layout.Role));
            var axSubrole = CF.ToStringOrNull(At(layout.Subrole));
            var role = AxRoles.Map(axRole, axSubrole);
            var node = new RawNode { Id = keep ?? new AxNodeId(pid, CFRef.Retain(element), axRole ?? "?"), Role = role };
            _count++;

            var valueText = CF.ToText(At(layout.Value));
            if (spec.Has(ReadField.Name))
            {
                node.Name = NonEmpty(CF.ToStringOrNull(At(layout.Title)))
                    ?? NonEmpty(CF.ToStringOrNull(At(layout.Description)))
                    ?? (role == Role.Text ? valueText : null);
            }
            if (spec.Has(ReadField.TestId)) node.TestId = NonEmpty(CF.ToStringOrNull(At(layout.Identifier)));
            if (spec.Has(ReadField.Value)) node.Value = valueText;
            if (spec.Has(ReadField.Enabled)) node.Enabled = CF.ToBool(At(layout.Enabled));
            if (spec.Has(ReadField.Focused)) node.Focused = CF.ToBool(At(layout.Focused));
            if (spec.Has(ReadField.Checked) && AxRoles.HasCheckedValue(axRole, axSubrole))
                node.Checked = CF.ToDouble(At(layout.Value)) is { } c ? c == 1 : null;
            if (spec.Has(ReadField.Selected))
                node.Selected = axSubrole == "AXTabButton" ? CF.ToDouble(At(layout.Value)) == 1 : CF.ToBool(At(layout.Selected));
            if (spec.Has(ReadField.Expanded)) node.Expanded = CF.ToBool(At(layout.Expanded));

            CG.CGRect? frame = null;
            if (AX.Pair(At(layout.Position), AX.ValueCGPoint) is { } pos && AX.Pair(At(layout.Size), AX.ValueCGSize) is { } size)
                frame = new CG.CGRect(pos.A, pos.B, size.A, size.B);
            if (spec.Has(ReadField.Bounds) && frame is { } b) node.Bounds = new Bounds(b.X, b.Y, b.Width, b.Height);
            // Offscreen means "not rendered": no frame or an empty one. A row scrolled out of its
            // table is not offscreen, as in WPF, whose default IsOffscreen is !IsVisible.
            if (spec.Has(ReadField.Offscreen)) node.Offscreen = frame is not { Width: > 0, Height: > 0 };

            if (wantChildren)
            {
                foreach (var child in CF.Items(At(layout.Children)))
                {
                    if (!AX.IsElement(child)) continue;
                    if (spec.MaxNodes is { } maxNodes && _count >= maxNodes)
                    {
                        Truncated = true;
                        break;
                    }
                    if (Read(child, depth + 1) is { } c) node.Children.Add(c);
                }
            }

            // A table row has no title of its own: it is named by its first text.
            if (role == Role.Row && spec.Has(ReadField.Name) && node.Name is null) node.Name = FirstText(node);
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
