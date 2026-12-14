using System.Diagnostics;
using System.Text.Json;
using Pantomima.Testkit;

namespace Pantomima.Platform.MacOS.Contract;

/// The TCC facts that need a Mac whose TCC the test may change: a Tart VM with SIP off (docs/environment.md). The
/// driver is the release shape (NativeAOT osx-arm64), and the permissions are what its own `hello` reports, read from
/// a copy at a fixed path started two ways: as a child of the test (its responsible process is the one that started
/// the test, tart-guest-agent or sshd, which have the grants) and as a launchd job of its own (TCC judges the driver).
/// Run by scripts/env/macos/tart-gate.sh, which publishes two builds of the driver (A, and B with other code) and sets:
///   PANTOMIMA_TART_GATE=1      turns the tests on; then a missing driver fails (rule 13)
///   PANTOMIMA_DRIVER           build A
///   PANTOMIMA_DRIVER_B         build B: the same driver with a code change, so its cdhash differs
/// The tests write the system TCC.db through scripts/env/macos/tcc.sh (sudo) and revoke what they granted.
[TestFixture]
[Category("tart")]
[NonParallelizable]
public sealed class TartTccTests
{
    private const string Dest = "/Users/Shared/pantomima-gate/pantomima-driver";
    private const string Label = "dev.pantomima.tartgate";

    private static string Env => Path.Combine(Root(), "scripts", "env", "macos");

    private static string A => Required("PANTOMIMA_DRIVER");

    private static string B => Required("PANTOMIMA_DRIVER_B");

    [OneTimeSetUp]
    public void RequireTart()
    {
        if (Environment.GetEnvironmentVariable("PANTOMIMA_TART_GATE") != "1")
            Assert.Ignore("set PANTOMIMA_TART_GATE=1 (scripts/env/macos/tart-gate.sh, in a Tart VM): these tests change the system TCC.db");
        _ = A + B;
    }

    [TearDown]
    public void Revoke() => Bash($"'{Env}/tcc.sh' revoke '{Dest}'", check: false);

    [Test]
    [Fact("mac.tcc.responsible-process")]
    public void The_permission_belongs_to_the_process_that_started_the_driver()
    {
        Install(A, certificate: true);
        Bash($"'{Env}/tcc.sh' revoke '{Dest}'", check: false);
        Assert.Multiple(() =>
        {
            // No grant for the driver itself: started by the test it has the permissions of whatever started the test...
            Assert.That(Missing(launchd: false), Does.Not.Contain("accessibility"), "a child of the test runner (tart-guest-agent or sshd)");
            // ...and on its own, as a launchd job, it has none.
            Assert.That(Missing(launchd: true), Does.Contain("accessibility"), "the same binary as a launchd job, no grant");
        });
    }

    [Test]
    [Fact("mac.tcc.cdhash")]
    public void A_grant_to_the_signing_identity_outlives_a_rebuild_and_a_grant_to_an_ad_hoc_build_does_not()
    {
        Install(A, certificate: true);
        var requirementA = Requirement();
        var cdhashA = Cdhash();
        Bash($"'{Env}/tcc.sh' grant '{Dest}'");
        Assert.That(Missing(launchd: true), Is.Empty, "build A, signed, granted");

        Install(B, certificate: true);
        Assert.Multiple(() =>
        {
            Assert.That(Cdhash(), Is.Not.EqualTo(cdhashA), "build B has other code: its cdhash must differ, or this proves nothing");
            Assert.That(Requirement(), Is.EqualTo(requirementA), "the requirement is the identifier and the certificate");
            Assert.That(Missing(launchd: true), Is.Empty, "build B under the grant of build A: the grant holds");
        });

        Install(B, certificate: false);
        Assert.Multiple(() =>
        {
            Assert.That(Requirement(), Does.StartWith("cdhash"), "an ad-hoc signature is pinned to its cdhash");
            Assert.That(Missing(launchd: true), Does.Contain("accessibility"), "the ad-hoc build does not meet the stored requirement");
        });

        Install(B, certificate: true);
        Assert.That(Missing(launchd: true), Is.Empty, "the same build signed with the identity again");
    }

    /// Copies a build to the fixed path the grant names and signs it: with the dev identity (sign.sh) or ad hoc.
    private static void Install(string build, bool certificate)
    {
        Bash($"sudo mkdir -p '{Path.GetDirectoryName(Dest)}' && sudo chown $(id -u) '{Path.GetDirectoryName(Dest)}' && rm -f '{Dest}' && cp '{build}' '{Dest}'");
        Bash(certificate ? $"'{Env}/sign.sh' '{Dest}'" : $"codesign --force --sign - '{Dest}'");
    }

    private static string Requirement() => Bash($"codesign -d -r- '{Dest}' 2>&1 | sed -n 's/^.*designated => //p'").Trim();

    private static string Cdhash() => Bash($"codesign -dvvv '{Dest}' 2>&1 | sed -n 's/^CDHash=//p'").Trim();

    /// The permissions `hello` says are missing.
    private static List<string> Missing(bool launchd)
    {
        var line = launchd ? HelloAsJob() : HelloAsChild();
        using var doc = JsonDocument.Parse(line);
        var result = doc.RootElement.GetProperty("result");
        return result.TryGetProperty("missingPermissions", out var m) && m.ValueKind == JsonValueKind.Array
            ? m.EnumerateArray().Select(p => p.GetProperty("permission").GetString()!).ToList()
            : [];
    }

    private const string Hello = """{"jsonrpc":"2.0","id":1,"method":"hello"}""";

    private static string HelloAsChild()
    {
        using var p = Process.Start(new ProcessStartInfo(Dest) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.StandardInput.WriteLine(Hello);
        p.StandardInput.Close();
        var line = p.StandardOutput.ReadLine() ?? throw new AssertionException("the driver wrote nothing");
        p.WaitForExit(10_000);
        return line;
    }

    /// The driver as a launchd agent of the GUI session: nothing above it holds a grant, so TCC judges the driver.
    private static string HelloAsJob()
    {
        var work = Directory.CreateTempSubdirectory("pantomima-tart-gate").FullName;
        var input = Path.Combine(work, "in.jsonl");
        var output = Path.Combine(work, "out.jsonl");
        var plist = Path.Combine(work, "job.plist");
        File.WriteAllText(input, Hello + "\n");
        File.WriteAllText(plist, $$"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><dict>
              <key>Label</key><string>{{Label}}</string>
              <key>ProgramArguments</key><array><string>{{Dest}}</string></array>
              <key>StandardInPath</key><string>{{input}}</string>
              <key>StandardOutPath</key><string>{{output}}</string>
              <key>StandardErrorPath</key><string>{{Path.Combine(work, "err.txt")}}</string>
              <key>RunAtLoad</key><true/>
            </dict></plist>
            """);
        Bash($"launchctl bootout gui/$(id -u)/{Label}", check: false);
        Bash($"launchctl bootstrap gui/$(id -u) '{plist}'");
        try
        {
            var end = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < end)
            {
                if (File.Exists(output) && File.ReadAllLines(output).FirstOrDefault(l => l.Contains("\"result\"", StringComparison.Ordinal)) is { } line)
                    return line;
                Thread.Sleep(200);
            }
            Assert.Fail($"the launchd job wrote no answer in 20 s; stderr: {(File.Exists(Path.Combine(work, "err.txt")) ? File.ReadAllText(Path.Combine(work, "err.txt")) : "none")}");
            return "";
        }
        finally
        {
            Bash($"launchctl bootout gui/$(id -u)/{Label}", check: false);
        }
    }

    private static string Bash(string command, bool check = true)
    {
        using var p = Process.Start(new ProcessStartInfo("/bin/bash", ["-c", command]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (check && p.ExitCode != 0) Assert.Fail($"`{command}` exited {p.ExitCode}: {stderr}{stdout}");
        return stdout;
    }

    private static string Required(string name)
    {
        var path = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) Assert.Fail($"PANTOMIMA_TART_GATE=1, but {name} ('{path}') does not exist");
        return path!;
    }

    private static string Root()
    {
        for (var d = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Pantomima.E.slnx"))) return d.FullName;
        throw new InvalidOperationException("Pantomima.E.slnx not found above the test directory");
    }
}
