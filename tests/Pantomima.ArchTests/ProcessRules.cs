using Mono.Cecil;

namespace Pantomima.ArchTests;

/// Rules 18 and 20 of ADR 0006, on the compiled IL.
public sealed class ProcessRules
{
    // --- rule 18: only what the driver started, by handle and start time --------------------------

    /// Ways to find or end a process by name or by bare pid. Process.GetProcessById is allowed: the
    /// adapter reads names and liveness of attached apps with it, and the port gives it nothing to kill.
    private static readonly string[] ByNameOrPid =
    [
        "System.Diagnostics.Process::GetProcessesByName", "System.Diagnostics.Process::Kill", "System.Diagnostics.Process::CloseMainWindow",
        "System.Diagnostics.Process::Start",
    ];

    [TestCaseSource(typeof(Ring), nameof(Ring.All))]
    public void Rule18_no_ring_finds_or_ends_a_process_by_name_or_pid(Ring ring)
    {
        using var asm = ring.Load();
        var hits = Calls(asm).Where(c => ByNameOrPid.Any(f => c.Target.StartsWith(f, StringComparison.Ordinal))).Select(c => $"{c.From} -> {c.Target}").Distinct().ToList();
        Assert.That(hits, Is.Empty, "launch through IProcesses (a job object, a handle) and close only a LaunchedProcess (rule 18)");
    }

    [Test]
    public void Rule18_the_port_closes_and_kills_only_launched_processes()
    {
        var ports = Ring.All.Single(r => r.Name == "ports");
        using var asm = ports.Load();
        var processes = asm.MainModule.GetType("Pantomima.Ports.IProcesses");
        foreach (var name in new[] { "RequestClose", "Kill" })
        {
            var m = processes.Methods.Single(x => x.Name == name);
            Assert.That(m.Parameters.Select(p => p.ParameterType.FullName), Is.EqualTo(new[] { "Pantomima.Ports.LaunchedProcess" }), $"{name} takes a LaunchedProcess, never a pid");
        }
    }

    // --- rule 20: the fake is no smarter than the platforms --------------------------------------------

    /// Optional capability interfaces of the ports: a fake may offer one only if a real adapter does.
    private static IEnumerable<string> Capabilities(AssemblyDefinition asm, AssemblyDefinition ports)
    {
        var optional = ports.MainModule.Types
            .Where(t => t.FullName is "Pantomima.Ports.IPlatform" or "Pantomima.Ports.IProcesses")
            .SelectMany(t => t.Properties)
            .Select(p => p.PropertyType.FullName.TrimEnd('?'))
            .Where(n => n.StartsWith("Pantomima.Ports.I", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        return asm.MainModule.Types.SelectMany(t => t.Interfaces).Select(i => i.InterfaceType.FullName).Where(optional.Contains).Distinct();
    }

    [Test]
    public void Rule20_every_capability_of_the_fakes_is_offered_by_a_real_adapter()
    {
        using var ports = Ring.All.Single(r => r.Name == "ports").Load();
        var real = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ring in Ring.All.Where(r => r.Platform))
        {
            using var asm = ring.Load();
            real.UnionWith(Capabilities(asm, ports));
        }
        using var testkit = AssemblyDefinition.ReadAssembly(TestkitPath);
        var fake = Capabilities(testkit, ports).ToList();
        Assert.That(fake, Is.Not.Empty, "the fakes offer optional capabilities (capture, packaged apps)");
        Assert.That(fake.Where(c => !real.Contains(c)), Is.Empty, "a fake capability no real adapter has proves nothing (rule 20)");
    }

    private static string TestkitPath
    {
        get
        {
            var bin = Path.GetFullPath(Path.Combine(Ring.SrcDir, "..", "tests", "Pantomima.Testkit", "bin", Ring.Meta("Configuration")));
            return Directory.EnumerateFiles(bin, "Pantomima.Testkit.dll", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).First();
        }
    }

    // ---

    private sealed record Call(string From, string Target);

    private static IEnumerable<Call> Calls(AssemblyDefinition asm) =>
        from type in asm.MainModule.GetTypes()
        from m in type.Methods
        where m.HasBody
        from ins in m.Body.Instructions
        where ins.Operand is MethodReference
        let mr = (MethodReference)ins.Operand
        select new Call(m.FullName, mr.DeclaringType.FullName + "::" + mr.Name);
}
