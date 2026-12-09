using System.Buffers;
using System.Text.Encodings.Web;

using System.Text.Json;
using Pantomima.Engine;
using Pantomima.Model;
using Pantomima.Protocol;

namespace Pantomima.Rpc;

/// JSON-RPC 2.0 over newline-delimited UTF-8 (ADR 0001-E). One request at a time, in order.
/// Never exits on bad input: every line gets an answer (except notifications).
public sealed class JsonRpcServer(IAutomation automation, Stream input, Stream output, TextWriter log)
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;
    public const int DomainError = -32000;

    /// Serves until input ends, then closes every launched app.
    public void Run()
    {
        var reader = new LineReader(input);
        try
        {
            while (reader.ReadLine() is { } line)
            {
                if (line.AsSpan().Trim(" \t"u8).IsEmpty) continue;
                if (Handle(line) is { } reply)
                {
                    output.Write(reply);
                    output.WriteByte((byte)'\n');
                    output.Flush();
                }
            }
        }
        finally
        {
            automation.Shutdown();
        }
    }

    /// The reply line for one request line, or null for a notification.
    public byte[]? Handle(ReadOnlySpan<byte> line)
    {
        if (!System.Text.Unicode.Utf8.IsValid(line)) return Error(null, ParseError, "parse error: the line is not valid UTF-8");
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line.ToArray());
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

            var reply = Dispatch(m.GetString()!, @params, id);
            return id is null ? null : reply;
        }
    }

    private byte[] Dispatch(string method, JsonElement? @params, JsonElement? id)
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
        catch (DriverException e)
        {
            log.WriteLine($"{method}: {e.Kind}: {e.Message}");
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
            log.WriteLine($"{method}: internal error: {e}");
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
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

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
