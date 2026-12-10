using System.Buffers;
using System.Text.Encodings.Web;

using System.Text.Json;
using Pantomima.Engine;
using Pantomima.Model;
using Pantomima.Protocol;

namespace Pantomima.Rpc;

/// JSON-RPC 2.0 over newline-delimited UTF-8 (ADR 0001-E). Never exits on bad input: every line
/// gets an answer (except notifications). Requests of one connection run in order; the engine runs
/// one call at a time across connections (<see cref="EngineHost"/>).
public sealed class JsonRpcServer
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;
    public const int DomainError = -32000;

    /// The call was cancelled by `$/cancel` (LSP's RequestCancelled); `data.kind` is `cancelled`.
    public const int RequestCancelled = -32800;

    /// The notification that cancels a request of the same connection: `{"id": N}`.
    public const string CancelMethod = "$/cancel";

    private readonly EngineHost _host;
    private readonly Stream _input;
    private readonly Stream _output;

    /// A server with its own engine host, serving `input` and `output` (stdio) in <see cref="Run"/>.
    public JsonRpcServer(IAutomation automation, Stream input, Stream output, TextWriter log)
        : this(new EngineHost(automation, log), input, output)
    {
    }

    /// A server over a shared engine host (the stdio connection next to the socket, or MCP).
    public JsonRpcServer(EngineHost host, Stream input, Stream output)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _input = input;
        _output = output;
    }

    public EngineHost Host => _host;

    private IAutomation Automation => _host.Automation;

    private TextWriter Log => _host.Log;

    /// Serves until input ends, then closes every launched app. An I/O failure (the client closed
    /// stdout) is not swallowed: it closes the apps and propagates, so the process exits non-zero.
    public void Run()
    {
        var reason = "input closed";
        try
        {
            Serve(_input, _output, cancelOnEnd: false);
        }
        catch
        {
            reason = "crash";
            throw;
        }
        finally
        {
            Shutdown(Timeout.InfiniteTimeSpan, reason);
        }
    }

    /// Serves one connection until its input ends; the apps stay (they belong to the driver).
    public void Serve(Stream input, Stream output, bool cancelOnEnd) =>
        new RpcConnection(_host, this, input, output, cancelOnEnd).Serve();

    /// See <see cref="EngineHost.Shutdown"/>.
    public int? Shutdown(TimeSpan waitForRequest, string reason, bool cancelRunning = false) =>
        _host.Shutdown(waitForRequest, reason, cancelRunning);

    /// The reply line for one request line, or null for a notification, in the engine's default
    /// session. Not synchronized: in-process tests call it from one thread.
    public byte[]? Handle(ReadOnlySpan<byte> line) => Handle(line, Automation);

    /// The reply to a request that was cancelled before it ran, or null for a notification.
    internal static byte[]? Cancelled(ReadOnlySpan<byte> line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line.ToArray());
            if (!doc.RootElement.TryGetProperty("id", out var id)) return null;
            return CancelledReply(id);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static byte[] CancelledReply(JsonElement? id) => Write(id, w =>
    {
        w.WriteStartObject("error");
        w.WriteNumber("code", RequestCancelled);
        w.WriteString("message", "the call was cancelled");
        w.WritePropertyName("data");
        JsonSerializer.Serialize(w, new ErrorData(ErrorKind.Cancelled, "the call was cancelled"), ProtocolJson.Default.ErrorData);
        w.WriteEndObject();
    });

    /// The reply line for one request line, or null for a notification, calling `automation` (a
    /// session's view of the engine).
    internal byte[]? Handle(ReadOnlySpan<byte> line, IAutomation automation)
    {
        if (!System.Text.Unicode.Utf8.IsValid(line)) return Error(null, ParseError, "parse error: the line is not valid UTF-8");
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line.ToArray(), WireLimits.Document);
        }
        catch (JsonException e)
        {
            return Error(null, ParseError, "parse error: " + e.Message);
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Error(null, InvalidRequest, root.ValueKind == JsonValueKind.Array ? "batches are not supported" : "a request is a JSON object");

            JsonElement? id = null;
            if (root.TryGetProperty("id", out var idEl))
            {
                if (idEl.ValueKind is not (JsonValueKind.Number or JsonValueKind.String or JsonValueKind.Null))
                    return Error(null, InvalidRequest, "id must be a number, a string or null");
                id = idEl;
            }
            if (!root.TryGetProperty("jsonrpc", out var v) || v.ValueKind != JsonValueKind.String || v.GetString() != "2.0")
                return Error(id, InvalidRequest, "jsonrpc must be \"2.0\"");
            if (!root.TryGetProperty("method", out var m) || m.ValueKind != JsonValueKind.String)
                return Error(id, InvalidRequest, "method must be a string");

            JsonElement? @params = null;
            if (root.TryGetProperty("params", out var pEl) && pEl.ValueKind != JsonValueKind.Null)
            {
                if (pEl.ValueKind != JsonValueKind.Object) return Error(id, InvalidParams, "params must be an object");
                @params = pEl;
            }

            if (m.GetString() == CancelMethod)
                return id is null ? null : Error(id, InvalidRequest, "$/cancel is a notification: send it without an id");
            var reply = Dispatch(automation, m.GetString()!, @params, id);
            return id is null ? null : reply;
        }
    }

    private byte[] Dispatch(IAutomation automation, string method, JsonElement? @params, JsonElement? id)
    {
        if (!Methods.Table.TryGetValue(method, out var handler)) return Error(id, MethodNotFound, $"method not found: {method}");
        try
        {
            var result = handler.Call(automation, Methods.DecodeParams(handler, @params));
            return Write(id, w =>
            {
                w.WritePropertyName("result");
                Methods.WriteResult(w, handler, result);
            });
        }
        catch (InvalidParamsException e)
        {
            return Error(id, InvalidParams, e.Message);
        }
        catch (DriverException e) when (e.Kind == ErrorKind.Cancelled)
        {
            Log.WriteLine($"{method}: cancelled");
            return CancelledReply(id);
        }
        catch (DriverException e)
        {
            Log.WriteLine($"{method}: {e.Kind}: {e.Message}");
            return Write(id, w =>
            {
                w.WriteStartObject("error");
                w.WriteNumber("code", DomainError);
                w.WriteString("message", e.Message);
                w.WritePropertyName("data");
                JsonSerializer.Serialize(w, e.ToData(), ProtocolJson.Default.ErrorData);
                w.WriteEndObject();
            });
        }
#pragma warning disable CA1031 // A driver bug must answer this request, not kill the session.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Log.WriteLine($"{method}: internal error: {e}");
            return Error(id, InternalError, $"internal error: {e.GetType().Name}: {e.Message}");
        }
    }

    private static byte[] Error(JsonElement? id, int code, string message) => Write(id, w =>
    {
        w.WriteStartObject("error");
        w.WriteNumber("code", code);
        w.WriteString("message", message);
        w.WriteEndObject();
    });

    /// Readable output: only what JSON requires is escaped (no \u0027 for quotes in messages).
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = WireLimits.MaxDepth };

    private static byte[] Write(JsonElement? id, Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WritePropertyName("id");
            if (id is { } i) i.WriteTo(w);
            else w.WriteNullValue();
            body(w);
            w.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }
}
