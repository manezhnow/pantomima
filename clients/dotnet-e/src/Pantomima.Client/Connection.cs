using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Pantomima.Model;
using Pantomima.Protocol;

namespace Pantomima.Client;

/// JSON-RPC 2.0 over two newline-delimited UTF-8 streams (ADR 0001-E). Params and results are
/// (de)serialized with the registry's source-generated metadata, so no wire type is declared here.
/// Calls may overlap: replies are matched by id. When the stream breaks, every call in flight fails
/// with <see cref="DriverConnectionException"/>.
internal sealed class Connection : IAsyncDisposable
{
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = WireLimits.MaxDepth };

    private readonly Stream _fromDriver;
    private readonly Stream _toDriver;
    private readonly Func<Task<string>> _describeEnd;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly ConcurrentDictionary<long, Pending> _pending = new();
    private readonly Task _reader;
    private long _nextId;
    private Exception? _broken;

    private sealed record Pending(MethodSpec Spec, TaskCompletionSource<object> Done);

    /// <param name="describeEnd">Says why the stream ended (exit code, stderr), for error messages.</param>
    public Connection(Stream fromDriver, Stream toDriver, Func<Task<string>>? describeEnd = null)
    {
        _fromDriver = fromDriver;
        _toDriver = toDriver;
        _describeEnd = describeEnd ?? (() => Task.FromResult(""));
        _reader = Task.Run(ReadLoopAsync);
    }

    /// Calls a registry method and returns its result (of type <c>spec.Result.Type</c>).
    public async Task<object> CallAsync(MethodSpec spec, object @params, CancellationToken ct)
    {
        if (!spec.Params.Type.IsInstanceOfType(@params))
            throw new ArgumentException($"{spec.Name} takes {spec.Params.Type.Name}, not {@params.GetType().Name}", nameof(@params));
        ThrowIfBroken();

        var id = Interlocked.Increment(ref _nextId);
        var done = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = new Pending(spec, done);
        if (Volatile.Read(ref _broken) is not null)
        {
            _pending.TryRemove(id, out _);
            ThrowIfBroken();
        }

        var line = Encode(id, spec, @params);
        try
        {
            await _write.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _pending.TryRemove(id, out _);
            throw;
        }
        try
        {
            // Not cancellable: half a line would break every later call.
            await _toDriver.WriteAsync(line, CancellationToken.None).ConfigureAwait(false);
            await _toDriver.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            _pending.TryRemove(id, out _);
            throw new DriverConnectionException($"{spec.Name}: could not write to the driver: {e.Message}", e);
        }
        finally
        {
            _write.Release();
        }

        using var registration = ct.Register(() =>
        {
            if (!_pending.TryRemove(id, out var p)) return;
            p.Done.TrySetCanceled(ct);
            // The engine runs one call at a time: a wait left running there would hold every later call
            // until its own timeout. Its reply (-32800) finds no pending call and is dropped.
            _ = SendCancelAsync(id);
        });
        return await done.Task.ConfigureAwait(false);
    }

    /// `$/cancel` for request <paramref name="id"/>; best effort: a broken stream already failed every call.
    private async Task SendCancelAsync(long id)
    {
        var line = Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","method":"$/cancel","params":{"id":"""
            + id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}}\n");
        try
        {
            await _write.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        try
        {
            await _toDriver.WriteAsync(line, CancellationToken.None).ConfigureAwait(false);
            await _toDriver.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or NotSupportedException)
        {
            // The connection is closing; nothing is left to cancel.
        }
        finally
        {
            _write.Release();
        }
    }

    private void ThrowIfBroken()
    {
        if (Volatile.Read(ref _broken) is { } e) throw new DriverConnectionException(e.Message, e);
    }

    private static ReadOnlyMemory<byte> Encode(long id, MethodSpec spec, object @params)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteNumber("id", id);
            w.WriteString("method", spec.Name);
            w.WritePropertyName("params");
            JsonSerializer.Serialize(w, @params, spec.Params);
            w.WriteEndObject();
        }
        buffer.Write("\n"u8);
        return buffer.WrittenMemory;
    }

    private async Task ReadLoopAsync()
    {
        Exception reason;
        try
        {
            using var reader = new StreamReader(_fromDriver, new UTF8Encoding(false), false, 64 * 1024, leaveOpen: true);
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                Deliver(line);
            }
            reason = new DriverConnectionException("the driver closed its output" + await DescribeEndAsync().ConfigureAwait(false));
        }
        catch (DriverConnectionException e)
        {
            reason = new DriverConnectionException(e.Message + await DescribeEndAsync().ConfigureAwait(false), e);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            reason = new DriverConnectionException("reading from the driver failed: " + e.Message + await DescribeEndAsync().ConfigureAwait(false), e);
        }
        Break(reason);
    }

    private async Task<string> DescribeEndAsync()
    {
        var text = await _describeEnd().ConfigureAwait(false);
        return string.IsNullOrEmpty(text) ? "" : "; " + text;
    }

    /// Matches one reply line to its call.
    private void Deliver(string line)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line, WireLimits.Document);
        }
        catch (JsonException e)
        {
            throw new DriverConnectionException($"the driver wrote a line that is not JSON-RPC: {Cut(line)}", e);
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number
                || !idEl.TryGetInt64(out var id))
            {
                // A reply without our id means the driver could not read a request: the stream is out of step.
                var message = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var err) && err.TryGetProperty("message", out var m)
                    ? m.GetString() : Cut(line);
                throw new DriverConnectionException($"the driver answered a request it could not read: {message}");
            }
            if (!_pending.TryRemove(id, out var pending)) return; // cancelled by the caller
            var method = pending.Spec.Name;

            if (root.TryGetProperty("error", out var error))
            {
                pending.Done.TrySetException(ToException(method, error));
                return;
            }
            if (!root.TryGetProperty("result", out var result))
            {
                pending.Done.TrySetException(new DriverConnectionException($"{method}: the reply has neither result nor error"));
                return;
            }
            try
            {
                var value = result.Deserialize(pending.Spec.Result);
                if (value is null) pending.Done.TrySetException(new DriverConnectionException($"{method}: the result is null"));
                else pending.Done.TrySetResult(value);
            }
            catch (JsonException e)
            {
                pending.Done.TrySetException(new DriverConnectionException($"{method}: the result does not match the protocol: {e.Message}", e));
            }
        }
    }

    private static PantomimaException ToException(string method, JsonElement error)
    {
        var code = error.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : 0;
        var message = error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : "driver error";
        ErrorData? data = null;
        if (code == PantomimaException.DomainError && error.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object)
        {
            try
            {
                data = d.Deserialize(ProtocolJson.Default.ErrorData);
            }
            catch (JsonException e)
            {
                return new PantomimaException(method, code, $"{message} (error.data does not match the protocol: {e.Message})", null);
            }
        }
        return new PantomimaException(method, code, message, data);
    }

    private static string Cut(string line) => line.Length <= 200 ? line : line[..200] + "...";

    /// Fails every call in flight and every later call with <paramref name="reason"/>.
    private void Break(Exception reason)
    {
        Interlocked.CompareExchange(ref _broken, reason, null);
        foreach (var id in _pending.Keys)
            if (_pending.TryRemove(id, out var p))
                p.Done.TrySetException(new DriverConnectionException($"{p.Spec.Name}: {reason.Message}", reason));
    }

    /// Closes the stream to the driver (a driver shuts down when its input ends) and waits until it
    /// has closed its output, so no reply is lost.
    public async ValueTask DisposeAsync()
    {
        await _write.WaitAsync().ConfigureAwait(false);
        try
        {
            await _toDriver.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _write.Release();
        }
        await _reader.ConfigureAwait(false);
        _write.Dispose();
    }
}
