using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pantomima;

/// <summary>One <c>pantomima-driver</c> process, spoken to with JSON-RPC 2.0 over stdio.</summary>
public sealed class Connection : IAsyncDisposable
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(5);

    private readonly Process _process;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly StringBuilder _stderr = new();
    private readonly Task _reader;
    private long _nextId;
    private int _disposed;
    private volatile PantomimaException? _closed;

    private Connection(Process process)
    {
        _process = process;
        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (_stderr) _stderr.AppendLine(e.Data);
        };
        _process.BeginErrorReadLine();
        _reader = Task.Run(ReadLoopAsync);
    }

    /// <summary>Start a driver process.</summary>
    public static Connection Start(DriverOptions? options = null)
    {
        options ??= new DriverOptions();
        var path = DriverLocator.Resolve(options.DriverPath);
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        info.ArgumentList.Add("--backend");
        info.ArgumentList.Add(DriverOptions.BackendName(options.Backend));
        if (options.Fixture is not null)
        {
            info.ArgumentList.Add("--fixture");
            info.ArgumentList.Add(options.Fixture);
        }

        Process process;
        try
        {
            process = Process.Start(info) ?? throw new PantomimaException($"cannot start pantomima-driver at {path}");
        }
        catch (Exception e) when (e is not PantomimaException)
        {
            throw new PantomimaException(
                $"cannot start pantomima-driver at {path}: {e.Message}",
                hint: "build it with `cargo build -p pantomima-driver`, or set PANTOMIMA_DRIVER or DriverOptions.DriverPath",
                innerException: e);
        }
        return new Connection(process);
    }

    /// <summary>Send one request and wait for its result.</summary>
    public async Task<T> SendAsync<T>(string method, object? parameters = null, CancellationToken cancellationToken = default)
    {
        var result = await SendRawAsync(method, parameters, cancellationToken).ConfigureAwait(false);
        try
        {
            return result.Deserialize<T>(Json)!;
        }
        catch (JsonException e)
        {
            throw new PantomimaException($"unexpected result for {method}: {e.Message}", innerException: e);
        }
    }

    /// <summary>Send one request and return its result as raw JSON.</summary>
    public async Task<JsonElement> SendRawAsync(string method, object? parameters = null, CancellationToken cancellationToken = default)
    {
        if (_closed is { } closed) throw closed;
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters }, Json);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_closed is { } c) throw c;
            await _process.StandardInput.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            _pending.TryRemove(id, out _);
            // The driver went away; the read loop reports why once it sees the exit.
            await _reader.ConfigureAwait(false);
            throw _closed ?? new PantomimaException($"cannot write to pantomima-driver: {e.Message}", innerException: e);
        }
        catch
        {
            _pending.TryRemove(id, out _);
            throw;
        }
        finally
        {
            _writeLock.Release();
        }

        using (cancellationToken.Register(() =>
        {
            if (_pending.TryRemove(id, out var p)) p.TrySetCanceled(cancellationToken);
        }))
        {
            return await tcs.Task.ConfigureAwait(false);
        }
    }

    /// <summary>Ask the driver to shut down, and stop it if it does not.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        if (_closed is null)
        {
            try
            {
                using var cts = new CancellationTokenSource(ShutdownGrace);
                await SendRawAsync("shutdown", null, cts.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is PantomimaException or OperationCanceledException)
            {
                // Already gone, or stuck; handled below.
            }
            try
            {
                _process.StandardInput.Close();
            }
            catch (IOException)
            {
            }
        }

        using (var cts = new CancellationTokenSource(ShutdownGrace))
        {
            try
            {
                await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        await _reader.ConfigureAwait(false);
        _process.Dispose();
        _writeLock.Dispose();
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                OnLine(line);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // Treated like the end of the stream.
        }

        await _process.WaitForExitAsync().ConfigureAwait(false);
        string detail;
        lock (_stderr) detail = _stderr.ToString().Trim();
        if (detail.Length == 0) detail = $"exit code {_process.ExitCode}";
        FailAll(new PantomimaException($"pantomima-driver exited: {detail}"));
    }

    private void OnLine(string line)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("id", out var idElement)
                || !idElement.TryGetInt64(out var id)
                || !_pending.TryRemove(id, out var tcs))
            {
                return;
            }

            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                tcs.TrySetException(ToException(error));
            }
            else
            {
                tcs.TrySetResult(root.TryGetProperty("result", out var result) ? result.Clone() : default);
            }
        }
    }

    private static PantomimaException ToException(JsonElement error)
    {
        var message = error.TryGetProperty("message", out var m) ? m.GetString() ?? "driver error" : "driver error";
        if (!error.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return new PantomimaException(message);
        }
        ErrorData? parsed;
        try
        {
            parsed = data.Deserialize<ErrorData>(Json);
        }
        catch (JsonException)
        {
            // A kind this client does not know yet; keep the message.
            return new PantomimaException(message);
        }
        return parsed is null
            ? new PantomimaException(message)
            : new PantomimaException(message, parsed.Kind, parsed.Candidates, parsed.Hint);
    }

    private void FailAll(PantomimaException error)
    {
        _closed = error;
        foreach (var id in _pending.Keys)
        {
            if (_pending.TryRemove(id, out var p)) p.TrySetException(error);
        }
    }
}

internal static class DriverLocator
{
    internal static string ExecutableName =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "pantomima-driver.exe" : "pantomima-driver";

    internal static string Resolve(string? explicitPath)
    {
        if (!string.IsNullOrEmpty(explicitPath)) return explicitPath;
        var fromEnv = Environment.GetEnvironmentVariable("PANTOMIMA_DRIVER");
        if (!string.IsNullOrEmpty(fromEnv)) return fromEnv;

        var exe = ExecutableName;
        var baseDir = AppContext.BaseDirectory;
        // A driver shipped with the app: runtimes/<rid>/native (NuGet layout) or next to it.
        foreach (var candidate in new[]
        {
            Path.Combine(baseDir, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", exe),
            Path.Combine(baseDir, "runtimes", PortableRid(), "native", exe),
            Path.Combine(baseDir, exe),
        })
        {
            if (File.Exists(candidate)) return candidate;
        }

        // Development layout: a Cargo target directory somewhere above the test binaries.
        for (var dir = new DirectoryInfo(baseDir); dir is not null; dir = dir.Parent)
        {
            foreach (var profile in new[] { "debug", "release" })
            {
                var candidate = Path.Combine(dir.FullName, "target", profile, exe);
                if (File.Exists(candidate)) return candidate;
            }
        }

        return exe;
    }

    private static string PortableRid()
    {
        var os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "win"
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "osx"
            : "linux";
        return $"{os}-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";
    }
}
