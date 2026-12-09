using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bakeoff.Client;

/// A domain error from the driver (JSON-RPC code -32000), or a protocol error.
public sealed class DriverException(int code, string message, JsonNode? data) : Exception(message)
{
    public int Code { get; } = code;
    public JsonNode? Data { get; } = data;
    public string? Kind => Data?["kind"]?.GetValue<string>();
}

public sealed record Selector(string? Role = null, string? Name = null, string? TestId = null, string? Text = null)
{
    public JsonObject ToJson()
    {
        var o = new JsonObject();
        if (Role is not null) o["role"] = Role;
        if (Name is not null) o["name"] = Name;
        if (TestId is not null) o["testId"] = TestId;
        if (Text is not null) o["text"] = Text;
        return o;
    }
}

/// The same client drives both spike drivers: it starts `<driver> rpc` and talks newline-delimited JSON-RPC.
public sealed class Driver : IAsyncDisposable
{
    private readonly Process _process;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private int _nextId;

    private Driver(Process process) => _process = process;

    public static Driver Start(string path, string mode = "rpc")
    {
        var psi = new ProcessStartInfo(path, mode)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start " + path);
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) StderrLines.Add(e.Data); };
        p.BeginErrorReadLine();
        return new Driver(p);
    }

    public static List<string> StderrLines { get; } = [];
    public int Pid => _process.Id;

    /// The longest any call may take before the client gives up on a hung driver.
    public static TimeSpan CallLimit { get; set; } = TimeSpan.FromSeconds(90);

    public async Task<JsonNode?> CallAsync(string method, JsonObject? @params = null, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CallLimit);
        try { return await CallCoreAsync(method, @params, limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new DriverException(-2, $"{method}: no answer from the driver within {CallLimit.TotalSeconds:0} s (client limit)",
                new JsonObject { ["kind"] = "client_timeout" });
        }
    }

    private async Task<JsonNode?> CallCoreAsync(string method, JsonObject? @params, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var id = Interlocked.Increment(ref _nextId);
            var req = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = @params ?? new JsonObject() };
            await _process.StandardInput.WriteLineAsync(req.ToJsonString());
            await _process.StandardInput.FlushAsync(ct);
            while (true)
            {
                var line = await _process.StandardOutput.ReadLineAsync(ct)
                    ?? throw new DriverException(-1, "driver closed stdout; stderr: " + string.Join("\n", StderrLines.TakeLast(20)), null);
                if (string.IsNullOrWhiteSpace(line)) continue;
                var msg = JsonNode.Parse(line)!.AsObject();
                if (msg["id"] is null) continue; // a notification
                if (msg["id"]!.GetValue<int>() != id) continue;
                if (msg["error"] is JsonObject err)
                    throw new DriverException(err["code"]!.GetValue<int>(), err["message"]?.GetValue<string>() ?? "", err["data"]?.DeepClone());
                return msg["result"]?.DeepClone();
            }
        }
        finally { _lock.Release(); }
    }

    /// Sends raw bytes as one line and returns the raw reply line (for protocol robustness tests).
    public async Task<string?> RawAsync(byte[] line)
    {
        await _lock.WaitAsync();
        try
        {
            var s = _process.StandardInput.BaseStream;
            await s.WriteAsync(line);
            await s.WriteAsync("\n"u8.ToArray());
            await s.FlushAsync();
            return await _process.StandardOutput.ReadLineAsync();
        }
        finally { _lock.Release(); }
    }

    public Task<JsonNode?> HelloAsync() => CallAsync("hello");

    public async Task<App> LaunchAsync(string path, int timeoutMs = 20000, params string[] args)
    {
        var r = await CallAsync("app.launch", new JsonObject
        {
            ["path"] = path, ["timeoutMs"] = timeoutMs, ["args"] = new JsonArray(args.Select(a => (JsonNode)a!).ToArray()),
        });
        return new App(this, r!["appId"]!.GetValue<string>(), r["pid"]!.GetValue<int>());
    }

    public async Task<App> AttachAsync(int pid)
    {
        var r = await CallAsync("app.attach", new JsonObject { ["pid"] = pid });
        return new App(this, r!["appId"]!.GetValue<string>(), pid);
    }

    public async Task<(int Pid, string Title, int X, int Y)> ForegroundAsync()
    {
        var r = (await CallAsync("system.foreground"))!;
        return (r["pid"]!.GetValue<int>(), r["title"]?.GetValue<string>() ?? "", r["cursorX"]!.GetValue<int>(), r["cursorY"]!.GetValue<int>());
    }

    public async Task<long> RssBytesAsync() => (await CallAsync("driver.stats"))!["rssBytes"]!.GetValue<long>();

    public bool HasExited => _process.HasExited;
    public int? ExitCode => _process.HasExited ? _process.ExitCode : null;

    public async ValueTask DisposeAsync()
    {
        try { _process.StandardInput.Close(); } catch { /* already gone */ }
        if (!_process.WaitForExit(10000)) _process.Kill(true);
        await Task.CompletedTask;
    }
}

public sealed class App(Driver driver, string appId, int pid)
{
    public Driver Driver { get; } = driver;
    public string Id { get; } = appId;
    public int Pid { get; } = pid;

    public Locator GetByTestId(string id) => new(this, new Selector(TestId: id));
    public Locator GetByRole(string role, string? name = null) => new(this, new Selector(Role: role, Name: name));
    public Locator Locator(Selector s) => new(this, s);

    public async Task<JsonNode> SnapshotAsync(int? depth = null, IEnumerable<string>? props = null)
    {
        var p = new JsonObject { ["appId"] = Id };
        if (depth is not null) p["depth"] = depth;
        if (props is not null) p["props"] = new JsonArray(props.Select(x => (JsonNode)x!).ToArray());
        return (await Driver.CallAsync("snapshot", p))!;
    }

    public async Task<byte[]> ScreenshotAsync()
    {
        var r = (await Driver.CallAsync("window.screenshot", new JsonObject { ["appId"] = Id }))!;
        return Convert.FromBase64String(r["pngBase64"]!.GetValue<string>());
    }

    public Task CloseAsync(int timeoutMs = 5000) =>
        Driver.CallAsync("app.close", new JsonObject { ["appId"] = Id, ["timeoutMs"] = timeoutMs });
}

public sealed class Locator(App app, Selector selector)
{
    public Selector Selector { get; } = selector;

    private JsonObject P(int? timeoutMs = null)
    {
        var o = new JsonObject { ["appId"] = app.Id, ["selector"] = Selector.ToJson() };
        if (timeoutMs is not null) o["timeoutMs"] = timeoutMs;
        return o;
    }

    public async Task<int> CountAsync() => (await app.Driver.CallAsync("locator.count", P()))!["count"]!.GetValue<int>();

    public async Task<(string Route, string Effect)> ClickAsync(int timeoutMs = 5000)
    {
        var r = (await app.Driver.CallAsync("locator.click", P(timeoutMs)))!;
        return (r["route"]!.GetValue<string>(), r["effect"]!.GetValue<string>());
    }

    public async Task<(string Route, string Effect)> FillAsync(string value, int timeoutMs = 5000)
    {
        var p = P(timeoutMs);
        p["value"] = value;
        var r = (await app.Driver.CallAsync("locator.fill", p))!;
        return (r["route"]!.GetValue<string>(), r["effect"]!.GetValue<string>());
    }

    public async Task ExpectAsync(string condition, string? expected = null, int timeoutMs = 5000)
    {
        var p = P(timeoutMs);
        p["condition"] = condition;
        if (expected is not null) p["expected"] = expected;
        await app.Driver.CallAsync("locator.expect", p);
    }

    public Task ToBeVisibleAsync(int timeoutMs = 5000) => ExpectAsync("visible", null, timeoutMs);
    public Task ToBeHiddenAsync(int timeoutMs = 5000) => ExpectAsync("hidden", null, timeoutMs);
    public Task ToBeEnabledAsync(int timeoutMs = 5000) => ExpectAsync("enabled", null, timeoutMs);
    public Task ToHaveTextAsync(string text, int timeoutMs = 5000) => ExpectAsync("text", text, timeoutMs);
    public Task ToHaveCountAsync(int n, int timeoutMs = 5000) => ExpectAsync("count", n.ToString(), timeoutMs);
}
