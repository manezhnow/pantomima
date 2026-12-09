using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Pantomima.Engine;
using Pantomima.Ports;
using Pantomima.Rpc;

namespace Pantomima.Testkit;

/// A JSON-RPC error reply.
public sealed class RpcErrorException(int code, string message, string? kind) : Exception($"{code} {kind}: {message}")
{
    public int Code { get; } = code;
    public string? Kind { get; } = kind;
}

/// One conversation with a driver over the wire protocol. The contract suite talks only to this, so
/// the same tests run in process on the fake platform and against a real driver executable.
public abstract class DriverSession : IDisposable
{
    private int _id;

    /// Sends one request line and returns the reply line.
    protected abstract string Exchange(string requestLine);

    /// Calls a method; returns `result` or throws <see cref="RpcErrorException"/>.
    public JsonElement Call(string method, string paramsJson = "{}")
    {
        var request = $$"""{"jsonrpc":"2.0","id":{{++_id}},"method":"{{method}}","params":{{paramsJson}}}""";
        return Reply(Exchange(request));
    }

    /// Sends a raw line (for protocol-level tests) and returns the parsed reply.
    public JsonElement Raw(string line) => JsonElement.Parse(Exchange(line));

    private static JsonElement Reply(string line)
    {
        var root = JsonElement.Parse(line);
        if (root.TryGetProperty("result", out var result)) return result;
        var error = root.GetProperty("error");
        var kind = error.TryGetProperty("data", out var data) && data.TryGetProperty("kind", out var k) ? k.GetString() : null;
        throw new RpcErrorException(error.GetProperty("code").GetInt32(), error.GetProperty("message").GetString() ?? "", kind);
    }

    public virtual void Dispose() => GC.SuppressFinalize(this);
}

/// Every ring in this process: JSON-RPC server, engine and the given platform.
public sealed class InProcessSession : DriverSession
{
    private readonly Automation _automation;
    private readonly JsonRpcServer _server;

    public InProcessSession(IPlatform platform, IProcesses processes, IClock clock)
    {
        _automation = new Automation(platform, processes, clock, EngineOptions.Default);
        _server = new JsonRpcServer(_automation, Stream.Null, Stream.Null, TextWriter.Null);
    }

    /// Every ring over the in-memory scene.
    public static InProcessSession OnScene(FakeClock clock, bool capture = true, bool keyboard = true, bool packaged = true) =>
        OnScene(new ScenePlatform(clock, capture, keyboard, packaged), clock);

    /// Every ring over a scene the test keeps, to look at its processes.
    public static InProcessSession OnScene(ScenePlatform scene, FakeClock clock) => new(scene, scene.Processes, clock);

    protected override string Exchange(string requestLine) =>
        _server.Handle(Encoding.UTF8.GetBytes(requestLine)) is { } reply ? Encoding.UTF8.GetString(reply) : "";

    public override void Dispose()
    {
        _automation.Shutdown();
        base.Dispose();
    }
}

/// A real `pantomima-driver` process over stdio (the release shape).
public sealed class ProcessSession : DriverSession
{
    private readonly Process _driver;

    public ProcessSession(string driverPath)
    {
        var psi = new ProcessStartInfo(driverPath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = false,
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        _driver = Process.Start(psi) ?? throw new InvalidOperationException($"could not start {driverPath}");
    }

    /// The driver's pid, to look at it from outside.
    public int DriverPid => _driver.Id;

    /// Ends the driver the hard way (a crash, Task Manager): no shutdown runs in the driver.
    public void KillDriver()
    {
        _driver.Kill();
        _driver.WaitForExit(10_000);
    }

    /// Closes the driver's stdin and waits for it to exit; returns its exit code.
    public int CloseInput()
    {
        _driver.StandardInput.Close();
        if (!_driver.WaitForExit(20_000)) throw new InvalidOperationException("the driver did not exit after its stdin closed");
        return _driver.ExitCode;
    }

    protected override string Exchange(string requestLine)
    {
        _driver.StandardInput.WriteLine(requestLine);
        _driver.StandardInput.Flush();
        return _driver.StandardOutput.ReadLine() ?? throw new InvalidOperationException("the driver closed stdout");
    }

    public override void Dispose()
    {
        if (!_driver.HasExited)
        {
            _driver.StandardInput.Close();
            if (!_driver.WaitForExit(10_000)) _driver.Kill();
        }
        _driver.Dispose();
        base.Dispose();
    }
}
