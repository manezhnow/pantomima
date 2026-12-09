using System.Text.Json;
using Pantomima.Engine;
using Pantomima.Model;
using Pantomima.Ports;
using Pantomima.Protocol;

namespace Pantomima.Rpc.Tests;

/// Rule 15: the shared selector corpus (protocol/selectors.corpus.json) through the wire conversion
/// and the engine's decisions: the text of each selector, and what an action decides on its tree.
public sealed class SelectorCorpusTests
{
    private sealed class CorpusId(string what) : NodeId
    {
        public override string Describe() => what;
    }

    internal static string CorpusPath
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Pantomima.E.slnx"))) dir = dir.Parent;
            return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("repository root"), "protocol", "selectors.corpus.json");
        }
    }

    public static IEnumerable<TestCaseData> Cases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(CorpusPath));
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
            yield return new TestCaseData(c.Clone()).SetName("Corpus: " + c.GetProperty("name").GetString());
    }

    private static RawNode Node(JsonElement e)
    {
        string? Str(string p) => e.TryGetProperty(p, out var v) ? v.GetString() : null;
        Assert.That(Roles.TryParse(Str("role"), out var role), Is.True, $"role {Str("role")}");
        var n = new RawNode
        {
            Id = new CorpusId(Str("testId") ?? "?"),
            Role = role,
            Name = Str("name"),
            TestId = Str("testId"),
            Enabled = true,
            Offscreen = e.TryGetProperty("offscreen", out var o) && o.GetBoolean(),
        };
        if (e.TryGetProperty("children", out var kids))
            foreach (var k in kids.EnumerateArray()) n.Children.Add(Node(k));
        return n;
    }

    [TestCaseSource(nameof(Cases))]
    public void Selector_text_and_decision(JsonElement c)
    {
        var wire = c.GetProperty("selector").Deserialize(ProtocolJson.Default.SelectorParams)!;
        var expect = c.GetProperty("expect");
        if (expect.TryGetProperty("invalidParams", out _))
        {
            Assert.Throws<InvalidParamsException>(() => Convert.Selector(wire));
            return;
        }
        var selector = Convert.Selector(wire);
        Assert.That(selector.ToString(), Is.EqualTo(c.GetProperty("text").GetString()));

        var window = new RawNode { Id = new CorpusId("window"), Role = Role.Window, Name = "w" };
        foreach (var e in c.GetProperty("tree").EnumerateArray()) window.Children.Add(Node(e));
        var tree = new RawTree("", [window]);

        if (Decisions.ScopeOf(selector, tree) is Decisions.Scope.Strict parent)
        {
            Assert.That(expect.TryGetProperty("strict", out var s), Is.True, "the parent is strict, the case did not expect that");
            Assert.That(parent.Parent.ToString(), Is.EqualTo(s.GetString()));
            Assert.That(parent.Candidates.Select(x => x.TestId), Is.EqualTo(expect.GetProperty("candidates").EnumerateArray().Select(x => x.GetString())));
            return;
        }
        switch (Decisions.DecideAction(Decisions.FindAll(selector, tree)))
        {
            case ActionDecision.Act a:
                Assert.That(a.Target.TestId, Is.EqualTo(expect.GetProperty("one").GetString()));
                if (expect.TryGetProperty("name", out var name)) Assert.That(a.Target.Name, Is.EqualTo(name.GetString()));
                break;
            case ActionDecision.Strict st:
                Assert.That(expect.TryGetProperty("strict", out var s), Is.True, "strict, the case did not expect that");
                Assert.That(selector.ToString(), Is.EqualTo(s.GetString()));
                Assert.That(st.Candidates.Select(x => x.TestId), Is.EqualTo(expect.GetProperty("candidates").EnumerateArray().Select(x => x.GetString())));
                break;
            case ActionDecision.Wait:
                Assert.That(expect.TryGetProperty("wait", out _), Is.True, "waits, the case did not expect that");
                break;
        }
    }
}
