using Pantomima.Ports;
using Pantomima.Platform.Windows.Native;

namespace Pantomima.Platform.Windows;

/// Probe: what a node's cached fields do not hold. A WPF ComboBox's name is its label and its option
/// lives in Selection; a document's text lives in TextPattern, apart from its name.
public sealed partial class WindowsPlatform
{
    /// The most text a probe reads: a log or a document can be long, and `expect text` needs no more.
    private const int MaxProbeText = 64 * 1024;

    private IUIAutomationCacheRequest? _probeProbe;
    private IUIAutomationCacheRequest? _nameProbe;

    public Observed Probe(NodeId n, ProbeQuery q, Budget b)
    {
        SetTimeouts(b);
        var id = Node(n);
        _probeProbe ??= Probe(Ids.IsSelectionPatternAvailable, Ids.IsTextPatternAvailable);
        var e = Uia.Call("BuildUpdatedCache", () => id.Element.BuildUpdatedCache(_probeProbe));
        switch (q)
        {
            case ProbeQuery.SelectedItems when Cached<bool>(e, Ids.IsSelectionPatternAvailable) == true:
                var selection = Uia.Call("GetCurrentSelection", () => Pattern<IUIAutomationSelectionPattern>(e, Ids.SelectionPattern).GetCurrentSelection());
                if (selection is null) return Observed.None;
                _nameProbe ??= Probe(Ids.Name);
                var names = new List<string>();
                var length = Uia.Local("GetLength", selection.GetLength);
                for (var i = 0; i < length; i++)
                {
                    var index = i;
                    var item = Uia.Local("GetElement", () => selection.GetElement(index));
                    var cached = Uia.Call("BuildUpdatedCache", () => item.BuildUpdatedCache(_nameProbe));
                    names.Add(CachedRef<string>(cached, Ids.Name) ?? "");
                }
                return new Observed(names);
            case ProbeQuery.Text when Cached<bool>(e, Ids.IsTextPatternAvailable) == true:
                var range = Uia.Call("DocumentRange", () => Pattern<IUIAutomationTextPattern>(e, Ids.TextPattern).GetDocumentRange());
                return new Observed([Uia.Call("GetText", () => range.GetText(MaxProbeText))]);
            default:
                return Observed.None;
        }
    }
}
