using System.Reflection;
using Mono.Cecil;

namespace Pantomima.ArchTests;

/// The ring table of ADR 0006, as data.
public sealed record Ring(string Name, string Project, string[] MayReference, string[] Packages, bool Pure, bool Platform)
{
    /// Rings of ADR 0006. The fake platform lives in tests/Pantomima.Testkit and is no ring (rule 1).
    public static readonly Ring[] All =
    [
        new("model", "Pantomima.Model", [], [], Pure: true, Platform: false),
        new("ports", "Pantomima.Ports", ["Pantomima.Model"], [], Pure: true, Platform: false),
        new("engine", "Pantomima.Engine", ["Pantomima.Model", "Pantomima.Ports"], [], Pure: true, Platform: false),
        new("protocol", "Pantomima.Protocol", ["Pantomima.Model"], [], Pure: false, Platform: false),
        new("rpc", "Pantomima.Rpc", ["Pantomima.Model", "Pantomima.Protocol", "Pantomima.Engine"], [], Pure: false, Platform: false),
        // MCP is the second inbound adapter: it serves the registry through rpc's bindings, so both
        // adapters decode params and call the engine the same way. The MCP SDK lives only here (rule 2).
        new("mcp", "Pantomima.Mcp", ["Pantomima.Model", "Pantomima.Protocol", "Pantomima.Engine", "Pantomima.Rpc"], ["ModelContextProtocol.Core"], Pure: false, Platform: false),
        new("platform-windows", "Pantomima.Platform.Windows", ["Pantomima.Model", "Pantomima.Ports"], [], Pure: false, Platform: true),
        new("platform-macos", "Pantomima.Platform.MacOS", ["Pantomima.Model", "Pantomima.Ports"], [], Pure: false, Platform: true),
        new("driver", "Pantomima.Driver",
            ["Pantomima.Model", "Pantomima.Ports", "Pantomima.Engine", "Pantomima.Protocol", "Pantomima.Rpc", "Pantomima.Mcp",
             "Pantomima.Platform.Windows", "Pantomima.Platform.MacOS"],
            [], Pure: false, Platform: false),
    ];

    public override string ToString() => Name;

    public static string SrcDir => Meta("SrcDir");
    private static string Configuration => Meta("Configuration");

    internal static string Meta(string key) => typeof(Ring).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;

    public string ProjectDir => Path.GetFullPath(Path.Combine(SrcDir, Project));
    public string ProjectFile => Path.Combine(ProjectDir, Project + ".csproj");

    public IEnumerable<string> Sources => Directory.EnumerateFiles(ProjectDir, "*.cs", SearchOption.AllDirectories)
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    /// The compiled assembly (net10.0 or net10.0-windows), from this configuration's build.
    public string AssemblyPath
    {
        get
        {
            var name = Project == "Pantomima.Driver" ? "pantomima-driver.dll" : Project + ".dll";
            var bin = Path.Combine(ProjectDir, "bin", Configuration);
            var found = Directory.Exists(bin)
                ? Directory.EnumerateFiles(bin, name, SearchOption.AllDirectories).Where(p => !p.Contains($"{Path.DirectorySeparatorChar}publish{Path.DirectorySeparatorChar}"))
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;
            return found ?? throw new FileNotFoundException($"{name} is not built under {bin}: build the solution first");
        }
    }

    public AssemblyDefinition Load() => AssemblyDefinition.ReadAssembly(AssemblyPath, new ReaderParameters { ReadSymbols = false });
}
