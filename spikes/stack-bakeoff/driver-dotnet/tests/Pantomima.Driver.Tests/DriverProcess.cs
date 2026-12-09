using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

namespace Pantomima.Driver.Tests;

/// The built driver executable, started with the fake platform.
internal sealed class DriverProcess : IAsyncDisposable
{
    /// The build of this solution, or any other build (a published single-file or AOT binary)
    /// named by PANTOMIMA_SPIKE_EXE.
    public static string Executable => Environment.GetEnvironmentVariable("PANTOMIMA_SPIKE_EXE") is { Length: > 0 } exe
        ? exe
        : typeof(DriverProcess).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "DriverExecutable").Value!;

    /// A child "app" for the fake platform to launch: a real long-running process.
    public static string FakeApp { get; } = CreateFakeApp();

    private static string CreateFakeApp()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pantomima-fake-app-{Environment.ProcessId}.sh");
        File.WriteAllText(path, "#!/bin/sh\nexec sleep 600\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private readonly Process _p;
    private readonly StringBuilder _stderr = new();
    private int _id;

    private DriverProcess(Process p)
    {
        _p = p;
        _p.ErrorDataReceived += (_, e) => { lock (_stderr) _stderr.AppendLine(e.Data); };
        _p.BeginErrorReadLine();
    }

    public static DriverProcess Start(string mode = "rpc")
    {
        var psi = new ProcessStartInfo(Executable, mode)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.Environment["PANTOMIMA_SPIKE_PLATFORM"] = "fake";
        return new DriverProcess(Process.Start(psi)!);
    }

    public bool HasExited => _p.HasExited;
    public int ExitCode => _p.ExitCode;
    public string Stderr { get { lock (_stderr) return _stderr.ToString(); } }

    public async Task<string> RawAsync(byte[] line)
    {
        var s = _p.StandardInput.BaseStream;
        await s.WriteAsync(line);
        await s.WriteAsync("\n"u8.ToArray());
        await s.FlushAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await _p.StandardOutput.ReadLineAsync(cts.Token) ?? throw new InvalidOperationException("driver closed stdout: " + Stderr);
    }

    public async Task<JsonObject> CallAsync(string method, JsonObject? @params = null)
    {
        var id = ++_id;
        var req = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = @params ?? new JsonObject() };
        var reply = JsonNode.Parse(await RawAsync(Encoding.UTF8.GetBytes(req.ToJsonString())))!.AsObject();
        Assert.That(reply["id"]!.GetValue<int>(), Is.EqualTo(id));
        return reply;
    }

    public async Task<JsonNode> ResultAsync(string method, JsonObject? @params = null)
    {
        var reply = await CallAsync(method, @params);
        Assert.That(reply["error"], Is.Null, () => reply.ToJsonString());
        return reply["result"]!;
    }

    public async Task CloseStdinAndWaitAsync()
    {
        _p.StandardInput.Close();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await _p.WaitForExitAsync(cts.Token);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_p.HasExited)
        {
            try { await CloseStdinAndWaitAsync(); }
            catch (OperationCanceledException) { _p.Kill(true); }
        }
        _p.Dispose();
    }
}
