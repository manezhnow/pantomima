using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Pantomima.Testkit;

namespace Pantomima.Rpc.Tests;

/// How the driver process ends (rules 18 and 19), on the test host: the same StdioHost as the release
/// driver, over the scene. stdin close and signals close the launched apps; bad input does not end
/// the process; a crash ends it with a non-zero code.
[NonParallelizable]
public sealed class DriverProcessTests
{
    private static string HostDll =>
        Path.GetFullPath(typeof(DriverProcessTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "TestHost").Value!);

    private static string Dotnet => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } dotnet ? dotnet : "dotnet";

    private sealed class Host : IDisposable
    {
        private readonly StringBuilder _stderr = new();
        public Process Process { get; }

        public Host()
        {
            var psi = new ProcessStartInfo(Dotnet)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
            };
            psi.ArgumentList.Add(HostDll);
            Process = Process.Start(psi)!;
            Process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                lock (_stderr) _stderr.AppendLine(e.Data);
            };
            Process.BeginErrorReadLine();
        }

        public string Stderr
        {
            get
            {
                lock (_stderr) return _stderr.ToString();
            }
        }

        public void Send(byte[] line)
        {
            var stdin = Process.StandardInput.BaseStream;
            stdin.Write(line);
            stdin.WriteByte((byte)'\n');
            stdin.Flush();
        }

        public JsonElement Call(string method, string @params = "{}")
        {
            Send(Encoding.UTF8.GetBytes($$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{@params}}}"""));
            return JsonElement.Parse(Process.StandardOutput.ReadLine() ?? throw new InvalidOperationException("the host closed stdout"));
        }

        public int WaitForExit()
        {
            Assert.That(Process.WaitForExit(20_000), Is.True, "the host did not exit");
            Process.WaitForExit(); // drains stderr
            return Process.ExitCode;
        }

        public void Dispose()
        {
            if (!Process.HasExited) Process.Kill();
            Process.Dispose();
        }
    }

    private static void LaunchScene(Host h) =>
        Assert.That(h.Call("app.launch", $$"""{"path":"{{ScenePlatform.ScenePath}}"}""").GetProperty("result").GetProperty("appId").GetString(), Is.EqualTo("app-1"));

    [Test]
    public void Closing_stdin_closes_the_launched_apps_and_exits_0()
    {
        using var h = new Host();
        LaunchScene(h);
        h.Process.StandardInput.Close();
        Assert.That(h.WaitForExit(), Is.EqualTo(0));
        Assert.That(h.Stderr, Does.Contain("shutdown (input closed): closed 1 launched app(s)"));
    }

    [TestCase("TERM", "SIGTERM", 143)]
    [TestCase("INT", "SIGINT", 130)]
    [TestCase("HUP", "SIGHUP", 129)]
    [Platform(Exclude = "Win", Reason = "POSIX signals; on Windows the job object ends the apps with the driver (Windows e2e)")]
    public void A_signal_closes_the_launched_apps_and_exits_128_plus_the_signal(string kill, string name, int code)
    {
        using var h = new Host();
        LaunchScene(h);
        using (var k = Process.Start("kill", ["-" + kill, h.Process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)])) k.WaitForExit();
        Assert.That(h.WaitForExit(), Is.EqualTo(code));
        Assert.That(h.Stderr, Does.Contain($"shutdown ({name}): closed 1 launched app(s)"));
    }

    [Test]
    public void Invalid_utf8_gets_a_parse_error_and_the_driver_keeps_serving()
    {
        using var h = new Host();
        h.Send([0x7B, 0xFF, 0xFE, 0x7D]);
        var reply = JsonElement.Parse(h.Process.StandardOutput.ReadLine()!);
        Assert.That(reply.GetProperty("error").GetProperty("code").GetInt32(), Is.EqualTo(-32700));
        Assert.That(h.Call("hello").GetProperty("result").GetProperty("name").GetString(), Is.EqualTo("pantomima-driver"));
        Assert.That(h.Process.HasExited, Is.False);
        h.Process.StandardInput.Close();
        Assert.That(h.WaitForExit(), Is.EqualTo(0));
    }

    /// A stream that fails like a broken pipe or a closed handle.
    private sealed class FailingStream(Stream inner, bool failReads) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) =>
            failReads && inner.Position >= inner.Length ? throw new IOException("the pipe is broken") : inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
    }

    [Test]
    public void A_crash_closes_the_launched_apps_and_exits_1()
    {
        // stdin fails after the launch request: not bad input, a broken transport.
        var clock = new FakeClock();
        var scene = new ScenePlatform(clock);
        var automation = new Pantomima.Engine.Automation(scene, scene.Processes, clock, Pantomima.Engine.EngineOptions.Default);
        using var requests = new MemoryStream(Encoding.UTF8.GetBytes($$$"""{"jsonrpc":"2.0","id":1,"method":"app.launch","params":{"path":"{{{ScenePlatform.ScenePath}}}"}}""" + "\n"));
        using var input = new FailingStream(requests, failReads: true);
        using var log = new StringWriter();
        var code = StdioHost.Run(automation, "test-host", input, Stream.Null, log);
        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(1), "a crash is never a clean exit");
            Assert.That(scene.Processes.Running, Is.Empty, "the launched app is closed");
            Assert.That(log.ToString(), Does.Contain("shutdown (crash): closed 1 launched app(s)"));
            Assert.That(log.ToString(), Does.Contain("test-host: fatal: IOException: the pipe is broken"));
        });
    }
}
