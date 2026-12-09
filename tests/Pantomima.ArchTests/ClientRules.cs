using System.Text.RegularExpressions;
using System.Xml.Linq;
using Mono.Cecil;

namespace Pantomima.ArchTests;

/// The C# client (clients/dotnet-e/src/Pantomima.Client) against ADR 0006 rules 8 and 9.
public sealed partial class ArchitectureTests
{
    private static readonly string[] ClientMayReference = ["Pantomima.Model", "Pantomima.Protocol"];

    private static string ClientDir => Path.GetFullPath(Ring.Meta("ClientDir"));

    private static string ClientProject => Path.Combine(ClientDir, "Pantomima.Client.csproj");

    private static IEnumerable<string> ClientSources => Directory.EnumerateFiles(ClientDir, "*.cs", SearchOption.AllDirectories)
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static AssemblyDefinition LoadClient()
    {
        var bin = Path.Combine(ClientDir, "bin", Ring.Meta("Configuration"));
        var dll = Directory.Exists(bin) ? Directory.EnumerateFiles(bin, "Pantomima.Client.dll", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() : null;
        return AssemblyDefinition.ReadAssembly(dll ?? throw new FileNotFoundException($"Pantomima.Client.dll is not built under {bin}"));
    }

    // --- rule 8: the client is not written by hand on the wire ----------------------------------------

    [Test]
    public void Rule8_the_client_takes_the_wire_from_protocol_and_model_only()
    {
        var doc = XDocument.Load(ClientProject);
        var refs = doc.Descendants("ProjectReference").Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value)).ToList();
        Assert.That(refs, Does.Contain("Pantomima.Protocol"), "the client references the protocol assembly instead of declaring wire types");
        Assert.That(refs, Is.SubsetOf(ClientMayReference), "the client sees the wire, not the engine, rpc or platforms");
        Assert.That(doc.Descendants("PackageReference"), Is.Empty, "the client needs no package: System.Text.Json and the registry are enough");

        using var asm = LoadClient();
        var ours = asm.MainModule.AssemblyReferences.Select(r => r.Name).Where(r => r.StartsWith("Pantomima.", StringComparison.Ordinal)).ToList();
        Assert.That(ours, Does.Contain("Pantomima.Protocol"));
        Assert.That(ours, Is.SubsetOf(ClientMayReference));
    }

    [Test]
    public void Rule8_the_client_declares_no_wire_types()
    {
        using var asm = LoadClient();
        var types = asm.MainModule.Types.SelectMany(AllTypes).Where(t => t.Name != "<Module>").ToList();

        static bool IsJson(ICustomAttributeProvider p) => p.HasCustomAttributes
            && p.CustomAttributes.Any(a => a.AttributeType.Namespace == "System.Text.Json.Serialization");
        var annotated = types.Where(IsJson).Select(t => t.FullName)
            .Concat(types.SelectMany(t => t.Properties).Where(IsJson).Select(p => p.FullName))
            .Concat(types.SelectMany(t => t.Fields).Where(IsJson).Select(f => f.FullName))
            .Concat(types.SelectMany(t => t.Methods).SelectMany(m => m.Parameters).Where(IsJson).Select(p => p.Name))
            .ToList();
        Assert.That(annotated, Is.Empty, "JSON shape attributes in the client mean a wire type: put it in Pantomima.Protocol");

        var serializers = types.Where(t => Inherits(t, "System.Text.Json.Serialization.JsonSerializerContext") || Inherits(t, "System.Text.Json.Serialization.JsonConverter"))
            .Select(t => t.FullName).ToList();
        Assert.That(serializers, Is.Empty, "the client serializes with ProtocolJson, not its own context or converters");

        var wireNames = new[] { "Pantomima.Protocol", "Pantomima.Model" }
            .SelectMany(p => Ring.All.Single(r => r.Project == p).Load().MainModule.Types.Where(t => t.IsPublic).Select(t => t.Name)).ToHashSet();
        var twins = types.Where(t => wireNames.Contains(t.Name)).Select(t => t.FullName).ToList();
        Assert.That(twins, Is.Empty, "a client type with the name of a wire type is a hand-written twin");
    }

    private static bool Inherits(TypeDefinition t, string baseName)
    {
        for (var b = t.BaseType; b is not null; b = SafeResolve(b)?.BaseType)
            if (b.FullName.StartsWith(baseName, StringComparison.Ordinal)) return true;
        return false;
    }

    private static TypeDefinition? SafeResolve(TypeReference t)
    {
        try
        {
            return t.Resolve();
        }
        catch (AssemblyResolutionException)
        {
            return null;
        }
    }

    // --- rule 9: the client neither polls nor swallows errors -----------------------------------------

    private static readonly string[] PollingApis =
    [
        "System.Threading.Thread::Sleep", "System.Threading.Thread::SpinWait", "System.Threading.SpinWait", "System.Threading.Tasks.Task::Delay",
        "System.Threading.Timer", "System.Threading.PeriodicTimer", "System.Timers.Timer", "System.Threading.WaitHandle::WaitOne",
    ];

    [Test]
    public void Rule9_the_client_does_not_poll()
    {
        using var asm = LoadClient();
        var hits = References(asm).Where(r => PollingApis.Any(p => Hits(r.Target, p))).Select(r => $"{r.From} -> {r.Target}").Distinct().ToList();
        Assert.That(hits, Is.Empty, "waiting belongs to the engine (locator.expect, the call's timeout), not to a client loop");
    }

    [GeneratedRegex(@"\bcatch\b(\s*\([^)]*\))?(\s*when\s*\([^)]*\))?\s*\{\s*\}")]
    private static partial Regex EmptyCatch();

    [Test]
    public void Rule9_the_client_has_no_empty_catch()
    {
        var hits = ClientSources.SelectMany(f => EmptyCatch().Matches(File.ReadAllText(f)).Select(m => $"{Path.GetFileName(f)}: {m.Value}")).ToList();
        Assert.That(hits, Is.Empty, "an error must reach the test");
    }
}
