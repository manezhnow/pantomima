using System.Collections.Concurrent;
using System.Text.Json;
using Pantomima.Engine;

namespace Pantomima.Rpc;

/// One JSON-RPC client: stdio, or one connection of the socket. The connection is a session of the
/// engine (its snapshot refs are its own). Requests run one after another in the order they came;
/// the reader keeps reading meanwhile, so `{"method":"$/cancel","params":{"id":N}}` cancels request N,
/// running (it stops before its next OS call) or queued (it is answered without running). Both answer
/// -32800 with `data.kind` `cancelled`.
internal sealed class RpcConnection(EngineHost host, JsonRpcServer server, Stream input, Stream output, bool cancelOnEnd)
{
    private sealed record Pending(byte[] Line, string? Id, CancellationTokenSource Cancel);

    private readonly Lock _write = new();
    private readonly ConcurrentDictionary<string, Pending> _open = new(StringComparer.Ordinal);

    /// Serves until input ends. `cancelOnEnd` (socket): the client hung up, so its open requests are
    /// cancelled. Without it (stdio, where input may end before the last replies are read) they finish.
    /// A read failure is not swallowed: the open requests finish or are cancelled the same way, then it
    /// propagates.
    public void Serve()
    {
        var session = host.OpenSession();
        using var queue = new BlockingCollection<Pending>();
        var worker = new Thread(() => Work(session, queue)) { IsBackground = true, Name = "pantomima-rpc-" + session.Id };
        worker.Start();
        try
        {
            var reader = new LineReader(input);
            while (!host.IsShutDown && reader.ReadLine() is { } line)
            {
                if (line.AsSpan().Trim(" \t"u8).IsEmpty) continue;
                if (CancelTarget(line) is { } target)
                {
                    if (_open.TryGetValue(target, out var p)) p.Cancel.Cancel();
                    continue;
                }
                var pending = new Pending(line, IdOf(line), new CancellationTokenSource());
                if (pending.Id is { } id) _open[id] = pending;
                queue.Add(pending);
            }
        }
        finally
        {
            if (cancelOnEnd)
                foreach (var p in _open.Values) p.Cancel.Cancel();
            queue.CompleteAdding();
            worker.Join();
            host.CloseSession(session);
        }
    }

    private void Work(Session session, BlockingCollection<Pending> queue)
    {
        foreach (var p in queue.GetConsumingEnumerable())
        {
            try
            {
                if (host.IsShutDown) continue;
                byte[]? reply;
                try
                {
                    reply = p.Cancel.IsCancellationRequested
                        ? JsonRpcServer.Cancelled(p.Line)
                        : host.Call(session, a => server.Handle(p.Line, a), p.Cancel.Token);
                }
                catch (OperationCanceledException)
                {
                    reply = JsonRpcServer.Cancelled(p.Line);
                }
                catch (ObjectDisposedException)
                {
                    continue; // the driver shut down while this request waited
                }
                if (reply is null) continue;
                lock (_write)
                {
                    output.Write(reply);
                    output.WriteByte((byte)'\n');
                    output.Flush();
                }
            }
#pragma warning disable CA1031 // the client went away: its other requests still drain, the reader ends the connection
            catch (IOException e)
#pragma warning restore CA1031
            {
                host.Log.WriteLine($"{session}: write failed: {e.Message}");
            }
            finally
            {
                if (p.Id is { } id) _open.TryRemove(id, out _);
                p.Cancel.Dispose();
            }
        }
    }

    /// The id of a request line as raw JSON text ("1", "\"a\""), or null for a notification or a line
    /// that does not parse (the server answers that one).
    private static string? IdOf(byte[] line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line, Pantomima.Protocol.ProtocolJson.Document);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("id", out var id)
                   && id.ValueKind is JsonValueKind.Number or JsonValueKind.String
                ? id.GetRawText()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// For a `$/cancel` notification, the id it cancels (raw JSON text); null for anything else.
    private static string? CancelTarget(byte[] line)
    {
        if (line.AsSpan().IndexOf("$/cancel"u8) < 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(line, Pantomima.Protocol.ProtocolJson.Document);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                   && root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String && m.GetString() == JsonRpcServer.CancelMethod
                   && !root.TryGetProperty("id", out _)
                   && root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object
                   && p.TryGetProperty("id", out var id) && id.ValueKind is JsonValueKind.Number or JsonValueKind.String
                ? id.GetRawText()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
