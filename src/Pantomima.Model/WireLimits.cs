using System.Text.Json;

namespace Pantomima.Model;

/// Limits of the wire that both ends share. A snapshot nests two JSON levels per tree level (the node and its
/// children array), and a real accessibility tree is deeper than System.Text.Json's default of 64 allows: cTrader
/// started with allowautomation=true reaches about 40 levels, its web content more.
public static class WireLimits
{
    /// Enough for a tree about 250 levels deep.
    public const int MaxDepth = 512;

    public static readonly JsonDocumentOptions Document = new() { MaxDepth = MaxDepth };
}
