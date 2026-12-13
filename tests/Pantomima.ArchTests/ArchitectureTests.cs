using System.Text.RegularExpressions;
using System.Xml.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Pantomima.ArchTests;

/// ADR 0006. Each rule is checked twice where it can be: on what the author wrote (project
/// files, sources) and on what the compiler produced (IL), so neither a csproj edit nor an alias in
/// code slips through.
public sealed partial class ArchitectureTests
{
    private static IEnumerable<Ring> Rings => Ring.All;
    private static IEnumerable<Ring> PureRings => Ring.All.Where(r => r.Pure);
    private static IEnumerable<Ring> PlatformRings => Ring.All.Where(r => r.Platform);
    private static IEnumerable<Ring> NonPlatformRings => Ring.All.Where(r => !r.Platform);

    // --- rule 1: the ring table ---------------------------------------------------------------------

    [Test]
    public void No_project_under_src_references_tests()
    {
        var offenders = Ring.All.SelectMany(r => XDocument.Load(r.ProjectFile).Descendants("ProjectReference")
                .Select(e => e.Attribute("Include")!.Value).Where(i => i.Replace('\\', '/').Contains("/tests/", StringComparison.Ordinal))
                .Select(i => $"{r.Project} -> {i}"))
            .ToList();
        Assert.That(offenders, Is.Empty, "Testkit and the fake platform are test-only (rule 1)");
    }

    [Test]
    public void Every_project_under_src_is_a_ring()
    {
        var projects = Directory.EnumerateDirectories(Ring.SrcDir).Select(Path.GetFileName).Order().ToList();
        Assert.That(projects, Is.EquivalentTo(Ring.All.Select(r => r.Project)), "a new project needs a row in the ring table");
    }

    [TestCaseSource(nameof(Rings))]
    public void Rule1_project_references_follow_the_ring_table(Ring ring)
    {
        var doc = XDocument.Load(ring.ProjectFile);
        var refs = doc.Descendants("ProjectReference").Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value)).ToList();
        Assert.That(refs, Is.SubsetOf(ring.MayReference), $"{ring.Name} may reference only {string.Join(", ", ring.MayReference)}");
        var packages = doc.Descendants("PackageReference").Select(e => e.Attribute("Include")!.Value).ToList();
        Assert.That(packages, Is.SubsetOf(ring.Packages), $"{ring.Name} may use only the packages {string.Join(", ", ring.Packages)}");
    }

    [TestCaseSource(nameof(Rings))]
    public void Rule1_compiled_references_follow_the_ring_table(Ring ring)
    {
        using var asm = ring.Load();
        var refs = asm.MainModule.AssemblyReferences.Select(r => r.Name).ToList();
        var ours = refs.Where(r => r.StartsWith("Pantomima.", StringComparison.Ordinal)).ToList();
        Assert.That(ours, Is.SubsetOf(ring.MayReference), $"{ring.Name} uses types of a ring it may not depend on");
        var foreign = refs.Where(r => !ours.Contains(r) && !IsFramework(r)).ToList();
        Assert.That(foreign, Is.SubsetOf(ring.Packages.Concat(PackageDependencies(ring))), $"{ring.Name} uses a library outside its ring row");
    }

    /// Assemblies that come with an allowed package.
    private static IEnumerable<string> PackageDependencies(Ring ring) =>
        ring.Packages.Contains("ModelContextProtocol.Core") ? ["Microsoft.Extensions.AI.Abstractions", "Microsoft.Extensions.Logging.Abstractions"] : [];

    private static bool IsFramework(string name) =>
        name is "netstandard" or "mscorlib" || name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Microsoft.Win32", StringComparison.Ordinal)
        || name == "Microsoft.CSharp";

    [Test]
    public void Rule1_the_composition_root_stays_small()
    {
        var driver = Ring.All.Single(r => r.Name == "driver");
        var lines = driver.Sources.SelectMany(File.ReadLines).Count(l => !string.IsNullOrWhiteSpace(l));
        Assert.That(lines, Is.LessThanOrEqualTo(150), "the driver is wiring only (ADR 0006: ~150 lines max)");
    }

    // --- rule 2: model, ports and engine read no clock, sleep, do no I/O and no OS interop ---------

    /// Types and members the pure rings must not touch (by full name; "Type::member" for one member).
    private static readonly string[] Forbidden =
    [
        "System.Diagnostics.Stopwatch", "System.DateTime::get_Now", "System.DateTime::get_UtcNow", "System.DateTime::get_Today",
        "System.DateTimeOffset::get_Now", "System.DateTimeOffset::get_UtcNow", "System.Environment", "System.TimeProvider",
        "System.Threading.Thread::Sleep", "System.Threading.Thread::SpinWait", "System.Threading.Thread::Yield", "System.Threading.SpinWait",
        "System.Threading.Timer", "System.Threading.PeriodicTimer", "System.Threading.Tasks.Task::Delay", "System.Threading.WaitHandle",
        "System.IO.File", "System.IO.FileInfo", "System.IO.FileStream", "System.IO.Directory", "System.IO.DirectoryInfo",
        "System.IO.StreamReader", "System.IO.StreamWriter", "System.IO.Pipes", "System.Console", "System.Diagnostics.Process",
        "System.Net", "System.Runtime.InteropServices.Marshal", "System.Runtime.InteropServices.NativeLibrary",
        "System.Runtime.InteropServices.SafeHandle", "Microsoft.Win32", "System.OperatingSystem",
    ];

    [TestCaseSource(nameof(PureRings))]
    public void Rule2_pure_rings_use_no_clock_sleep_io_or_interop(Ring ring)
    {
        using var asm = ring.Load();
        var hits = References(asm).Where(r => Forbidden.Any(f => Hits(r.Target, f))).Select(r => $"{r.From} -> {r.Target}").Distinct().ToList();
        Assert.That(hits, Is.Empty, $"{ring.Name} must get time through the Clock port and do no I/O or OS interop");
    }

    private static bool Hits(string target, string forbidden) =>
        forbidden.Contains("::", StringComparison.Ordinal)
            ? target.StartsWith(forbidden, StringComparison.Ordinal)
            : target == forbidden || target.StartsWith(forbidden + "::", StringComparison.Ordinal) || target.StartsWith(forbidden + ".", StringComparison.Ordinal)
              || target.StartsWith(forbidden + "`", StringComparison.Ordinal);

    [TestCaseSource(nameof(PureRings))]
    public void Rule2_pure_rings_use_the_banned_api_analyzer(Ring ring)
    {
        var doc = XDocument.Load(ring.ProjectFile);
        Assert.That(doc.Descendants("PantomimaPureRing").Select(e => e.Value), Does.Contain("true"),
            "pure rings opt into BannedApiAnalyzers (Directory.Build.props) so violations fail the build too");
    }

    // --- rule 3: adapters never wait for an effect ---------------------------------------------------

    [GeneratedRegex(@"\bThread\.Sleep\b|\bTask\.Delay\b|\bSpinWait\b|\bThread\.Yield\b|\bnew\s+(System\.Threading\.)?Timer\b|\bPeriodicTimer\b|\.WaitOne\(|\bWaitForInputIdle\b")]
    private static partial Regex SleepCall();

    private static readonly string[] SleepApis =
    [
        "System.Threading.Thread::Sleep", "System.Threading.Thread::SpinWait", "System.Threading.Thread::Yield", "System.Threading.SpinWait",
        "System.Threading.Tasks.Task::Delay", "System.Threading.Timer", "System.Threading.PeriodicTimer", "System.Threading.WaitHandle::WaitOne",
        "System.Diagnostics.Process::WaitForInputIdle",
    ];

    [TestCaseSource(nameof(PlatformRings))]
    public void Rule3_adapters_sleep_only_for_input_pacing_marked_as_such(Ring ring)
    {
        var unmarked = new List<string>();
        var marked = 0;
        foreach (var file in ring.Sources)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var code = lines[i].Split("//")[0];
                if (!SleepCall().IsMatch(code)) continue;
                if (lines[i].Contains("// pacing:", StringComparison.Ordinal) || (i > 0 && lines[i - 1].TrimStart().StartsWith("// pacing:", StringComparison.Ordinal))) marked++;
                else unmarked.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
            }
        }
        Assert.That(unmarked, Is.Empty, "a sleep or wait in an adapter is allowed only as input pacing, marked `// pacing:`");

        // The IL backstop: every sleep the compiler emitted must be one of the marked ones.
        using var asm = ring.Load();
        var emitted = References(asm).Count(r => r.IsCall && SleepApis.Any(s => Hits(r.Target, s)));
        Assert.That(emitted, Is.LessThanOrEqualTo(marked), "a sleep reaches the IL that no `// pacing:` line accounts for (an alias or a using static?)");
    }

    // --- rule 4: unsafe and native imports only in platform-* ----------------------------------------

    [TestCaseSource(nameof(NonPlatformRings))]
    public void Rule4_no_unsafe_or_native_imports_outside_platform_rings(Ring ring)
    {
        using var asm = ring.Load();
        var module = asm.MainModule;
        var pinvokes = module.Types.SelectMany(AllTypes).SelectMany(t => t.Methods).Where(m => m.IsPInvokeImpl || m.HasCustomAttribute("System.Runtime.InteropServices.LibraryImportAttribute")).Select(m => m.FullName).ToList();
        var comImports = module.Types.SelectMany(AllTypes).Where(t => t.IsImport || t.HasCustomAttribute("System.Runtime.InteropServices.ComImportAttribute")
                                                                     || t.HasCustomAttribute("System.Runtime.InteropServices.Marshalling.GeneratedComInterfaceAttribute")).Select(t => t.FullName).ToList();
        var unsafeModule = module.HasCustomAttribute("System.Security.UnverifiableCodeAttribute");
        Assert.Multiple(() =>
        {
            Assert.That(pinvokes, Is.Empty, $"{ring.Name}: DllImport/LibraryImport belong in platform-*");
            Assert.That(comImports, Is.Empty, $"{ring.Name}: COM imports belong in platform-*");
            Assert.That(unsafeModule, Is.False, $"{ring.Name} is compiled with unsafe code");
        });
        var allow = XDocument.Load(ring.ProjectFile).Descendants("AllowUnsafeBlocks").Select(e => e.Value.Trim().ToLowerInvariant());
        Assert.That(allow, Has.None.EqualTo("true"), $"{ring.Name} must not allow unsafe blocks");
    }

    [GeneratedRegex(@"\bunsafe\b|\[\s*(DllImport|LibraryImport|ComImport|GeneratedComInterface)\b")]
    private static partial Regex UnsafeSource();

    [TestCaseSource(nameof(NonPlatformRings))]
    public void Rule4_sources_outside_platform_rings_have_no_unsafe_or_imports(Ring ring)
    {
        var hits = ring.Sources.SelectMany(f => File.ReadLines(f).Select((l, i) => (f, l, i)))
            .Where(x => UnsafeSource().IsMatch(x.l.Split("//")[0]))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}: {x.l.Trim()}").ToList();
        Assert.That(hits, Is.Empty);
    }

    /// Built-in COM interop breaks under trimming and NativeAOT (fact win.dotnet.builtin-com-not-aot):
    /// even platform rings declare COM interfaces with [GeneratedComInterface] only.
    [TestCaseSource(nameof(Rings))]
    [Fact("win.dotnet.builtin-com-not-aot")]
    public void Rule4_no_ring_uses_built_in_com_interop(Ring ring)
    {
        using var asm = ring.Load();
        var comImports = asm.MainModule.Types.SelectMany(AllTypes)
            .Where(t => t.IsImport || t.HasCustomAttribute("System.Runtime.InteropServices.ComImportAttribute"))
            .Select(t => t.FullName).ToList();
        Assert.That(comImports, Is.Empty, $"{ring.Name}: [ComImport] is not NativeAOT-safe; use [GeneratedComInterface]");
    }

    // --- rule 5: the composition root decides nothing -------------------------------------------------

    /// Calls the driver must not make: starting processes, parsing strings, platform APIs.
    private static readonly string[] DriverForbidden =
    [
        "System.Diagnostics.Process::Start", "System.Int32::Parse", "System.Int32::TryParse", "System.String::Split",
        "System.Text.RegularExpressions", "System.Runtime.InteropServices.Marshal", "Microsoft.Win32",
    ];

    [Test]
    public void Rule5_the_driver_starts_no_process_parses_no_strings_and_calls_no_platform_api()
    {
        using var asm = Ring.All.Single(r => r.Name == "driver").Load();
        var hits = References(asm).Where(r => DriverForbidden.Any(f => Hits(r.Target, f))).Select(r => $"{r.From} -> {r.Target}").Distinct().ToList();
        Assert.That(hits, Is.Empty, "the driver is wiring only: process control, parsing and OS calls belong in adapters or the engine");
    }

    [Test]
    public void Rule5_operating_system_checks_live_in_one_adapter_choice_method()
    {
        using var asm = Ring.All.Single(r => r.Name == "driver").Load();
        var callers = References(asm).Where(r => r.IsCall && r.Target.StartsWith("System.OperatingSystem::", StringComparison.Ordinal))
            .Select(r => r.From).Distinct().ToList();
        Assert.That(callers.Count, Is.LessThanOrEqualTo(1), $"OperatingSystem.Is* only in the adapter choice method; found in: {string.Join(", ", callers)}");
    }

    // --- rule 4: the adapter lets only PlatformException out --------------------------------------

    /// Source-generated COM throws an HRESULT as the .NET exception of that HRESULT (E_INVALIDARG as
    /// ArgumentException, E_NOTIMPL as NotImplementedException), not as a COMException. A COM call
    /// outside the adapter's translation therefore leaks an internal error through the port; that is
    /// how cTrader's ItemContainer E_INVALIDARG became "internal error" while CI stayed green
    /// (PR 104). Every call on a [GeneratedComInterface] interface must sit in a lambda given to
    /// Uia.Call or Uia.Local, or in a method marked [HandlesComFailures] that catches Exception or
    /// only calls PreserveSig methods.
    [TestCaseSource(nameof(PlatformRings))]
    public void Rule4_every_com_call_is_translated_into_a_port_failure(Ring ring)
    {
        using var asm = ring.Load();
        var types = asm.MainModule.Types.SelectMany(AllTypes).ToList();
        var com = types.Where(t => t.HasCustomAttribute("System.Runtime.InteropServices.Marshalling.GeneratedComInterfaceAttribute"))
            .Select(t => t.FullName).ToHashSet(StringComparer.Ordinal);
        if (com.Count == 0) Assert.Pass($"{ring.Name} declares no COM interfaces");

        // Lambdas handed to Uia.Call or Uia.Local: `ldftn <lambda>` shortly before the call.
        var translated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in types.SelectMany(t => t.Methods).Where(m => m.HasBody))
        {
            var ins = m.Body.Instructions;
            for (var i = 0; i < ins.Count; i++)
            {
                if (ins[i].OpCode != OpCodes.Ldftn || ins[i].Operand is not MethodReference lambda) continue;
                for (var j = i + 1; j < Math.Min(ins.Count, i + 8); j++)
                {
                    if (ins[j].OpCode == OpCodes.Call && ins[j].Operand is MethodReference c && c.DeclaringType.Name == "Uia" && c.Name is "Call" or "Local")
                    {
                        translated.Add((lambda.Resolve() ?? throw new InvalidOperationException(lambda.FullName)).FullName);
                        break;
                    }
                }
            }
        }

        var leaks = new List<string>();
        foreach (var m in types.Where(t => !com.Contains(t.FullName) && !IsGeneratedComProxy(t)).SelectMany(t => t.Methods).Where(m => m.HasBody))
        {
            var calls = m.Body.Instructions
                .Where(i => (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) && i.Operand is MethodReference r && com.Contains(r.DeclaringType.FullName))
                .Select(i => (MethodReference)i.Operand).ToList();
            if (calls.Count == 0 || translated.Contains(m.FullName)) continue;
            if (m.HasCustomAttribute("Pantomima.Platform.Windows.HandlesComFailuresAttribute"))
            {
                var catchesAll = m.Body.ExceptionHandlers.Any(h => h.HandlerType == ExceptionHandlerType.Filter || h.CatchType?.FullName == "System.Exception");
                var preserveSig = calls.All(r => r.Resolve() is { } d && d.ReturnType.FullName == "System.Int32" && d.ImplAttributes.HasFlag(MethodImplAttributes.PreserveSig));
                if (catchesAll || preserveSig) continue;
                leaks.Add($"{m.DeclaringType.Name}::{m.Name} is marked [HandlesComFailures] but neither catches Exception nor calls only PreserveSig methods");
                continue;
            }
            leaks.AddRange(calls.Select(r => $"{m.DeclaringType.Name}::{m.Name} -> {r.DeclaringType.Name}.{r.Name}"));
        }
        Assert.That(leaks.Distinct(), Is.Empty, "wrap the call in Uia.Call (a cross-process call) or Uia.Local (in process)");
    }

    /// The same guard for AX (macOS): an AX function reports failure as an AXError return value, which
    /// code that ignores it turns into a silent no-op or an internal error later. Every call of a
    /// function that returns AXError must sit in a lambda given to Ax.Call or Ax.Code, which translate
    /// every AXError and every exception into a PlatformException, or in a method marked
    /// [HandlesAxErrors] that catches Exception.
    [Test]
    public void Rule4_every_ax_call_is_translated_into_a_port_failure()
    {
        using var asm = Ring.All.Single(r => r.Name == "platform-macos").Load();
        var types = asm.MainModule.Types.SelectMany(AllTypes).ToList();
        const string axError = "Pantomima.Platform.MacOS.Native.AXError";
        var translated = LambdasGivenTo(types, "Ax", "Call", "Code");

        var leaks = new List<string>();
        var calls = 0;
        foreach (var m in types.SelectMany(t => t.Methods).Where(m => m.HasBody))
        {
            var ax = m.Body.Instructions
                .Where(i => (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) && i.Operand is MethodReference r && r.ReturnType.FullName == axError
                            && r.DeclaringType.Namespace == "Pantomima.Platform.MacOS.Native")
                .Select(i => (MethodReference)i.Operand).ToList();
            // The LibraryImport stubs call their own native entry point.
            if (ax.Count == 0 || m.DeclaringType.Namespace == "Pantomima.Platform.MacOS.Native") continue;
            calls += ax.Count;
            if (translated.Contains(m.FullName)) continue;
            if (m.HasCustomAttribute("Pantomima.Platform.MacOS.HandlesAxErrorsAttribute")
                && m.Body.ExceptionHandlers.Any(h => h.HandlerType == ExceptionHandlerType.Filter || h.CatchType?.FullName == "System.Exception"))
                continue;
            leaks.AddRange(ax.Select(r => $"{m.DeclaringType.Name}::{m.Name} -> {r.Name}"));
        }
        Assert.That(calls, Is.GreaterThan(0), "the check found no AX calls at all: is AXError still the return type of the AX imports?");
        Assert.That(leaks.Distinct(), Is.Empty, "wrap the call in Ax.Call (must succeed) or Ax.Code (the caller reads the AXError)");
    }

    /// Methods (lambdas) whose `ldftn` is shortly followed by a call of `owner.name`.
    private static HashSet<string> LambdasGivenTo(List<TypeDefinition> types, string owner, params string[] names)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in types.SelectMany(t => t.Methods).Where(m => m.HasBody))
        {
            var ins = m.Body.Instructions;
            for (var i = 0; i < ins.Count; i++)
            {
                if (ins[i].OpCode != OpCodes.Ldftn || ins[i].Operand is not MethodReference lambda) continue;
                for (var j = i + 1; j < Math.Min(ins.Count, i + 8); j++)
                {
                    if (ins[j].OpCode == OpCodes.Call && ins[j].Operand is MethodReference c && c.DeclaringType.Name == owner && names.Contains(c.Name))
                    {
                        found.Add((lambda.Resolve() ?? throw new InvalidOperationException(lambda.FullName)).FullName);
                        break;
                    }
                }
            }
        }
        return found;
    }

    /// The COM source generator's own proxy and stub types.
    private static bool IsGeneratedComProxy(TypeDefinition t)
    {
        for (var x = t; x is not null; x = x.DeclaringType)
            if (x.Name.Contains("InterfaceImplementation", StringComparison.Ordinal) || x.HasCustomAttribute("System.Runtime.CompilerServices.CompilerGeneratedAttribute") && x.Name.StartsWith("<Pantomima", StringComparison.Ordinal))
                return true;
        return false;
    }

    // --- IL walking ---------------------------------------------------------------------------------

    private sealed record Reference(string From, string Target, bool IsCall);

    private static IEnumerable<TypeDefinition> AllTypes(TypeDefinition t) => new[] { t }.Concat(t.NestedTypes.SelectMany(AllTypes));

    /// Every type and member a module's code and signatures refer to, as "Namespace.Type" or
    /// "Namespace.Type::member".
    private static IEnumerable<Reference> References(AssemblyDefinition asm)
    {
        foreach (var type in asm.MainModule.Types.SelectMany(AllTypes))
        {
            if (type.BaseType is { } b) yield return new(type.FullName, Name(b), false);
            foreach (var f in type.Fields) yield return new(type.FullName, Name(f.FieldType), false);
            foreach (var m in type.Methods)
            {
                yield return new(m.FullName, Name(m.ReturnType), false);
                foreach (var p in m.Parameters) yield return new(m.FullName, Name(p.ParameterType), false);
                if (!m.HasBody) continue;
                foreach (var v in m.Body.Variables) yield return new(m.FullName, Name(v.VariableType), false);
                foreach (var ins in m.Body.Instructions)
                {
                    switch (ins.Operand)
                    {
                        case MethodReference mr:
                            var isCall = ins.OpCode == OpCodes.Call || ins.OpCode == OpCodes.Callvirt || ins.OpCode == OpCodes.Newobj;
                            yield return new(m.FullName, Name(mr.DeclaringType) + "::" + mr.Name, isCall);
                            break;
                        case FieldReference fr:
                            yield return new(m.FullName, Name(fr.DeclaringType) + "::" + fr.Name, false);
                            break;
                        case TypeReference tr:
                            yield return new(m.FullName, Name(tr), false);
                            break;
                    }
                }
            }
        }
    }

    private static string Name(TypeReference t)
    {
        while (t is TypeSpecification { ElementType: { } inner }) t = inner;
        return t is FunctionPointerType ? "fnptr" : t.FullName.Replace('/', '.');
    }
}

internal static class CecilExtensions
{
    public static bool HasCustomAttribute(this ICustomAttributeProvider p, string fullName) =>
        p.HasCustomAttributes && p.CustomAttributes.Any(a => a.AttributeType.FullName == fullName);
}
