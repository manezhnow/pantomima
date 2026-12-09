using Pantomima.Model;

namespace Pantomima.Client;

/// The driver answered a call with a JSON-RPC error. Domain errors (code -32000) carry
/// <see cref="Kind"/> and the rest of `error.data`; protocol errors (-32602 bad params, -32601 unknown
/// method, ...) have no kind.
public sealed class PantomimaException : Exception
{
    /// JSON-RPC code of a domain error.
    public const int DomainError = -32000;

    public PantomimaException(string method, int code, string message, ErrorData? data)
        : base(Format(method, message, data))
    {
        Method = method;
        Code = code;
        Data = data;
    }

    public PantomimaException() : this("", 0, "driver error", null) { }

    public PantomimaException(string message) : this("", 0, message, null) { }

    public PantomimaException(string message, Exception inner) : base(message, inner) => Method = "";

    /// The protocol method that failed (`locator.click`).
    public string Method { get; }

    /// JSON-RPC error code.
    public int Code { get; }

    /// `error.data` of a domain error.
    public new ErrorData? Data { get; }

    /// `data.kind` of a domain error (-32000); null for protocol errors.
    public ErrorKind? Kind => Data?.Kind;

    public string? Hint => Data?.Hint;

    /// The matches a strict or not-found error reports.
    public IReadOnlyList<Candidate>? Candidates => Data?.Candidates;

    /// What the engine last saw before a timeout.
    public Observation? Last => Data?.Last;

    private static string Format(string method, string message, ErrorData? data)
    {
        var text = method.Length > 0 ? $"{method}: {message}" : message;
        if (data?.Hint is { } hint) text += $" (hint: {hint})";
        if (data?.Last is { } last) text += $" [last seen: {last.Matches} match(es), {last.Reason}]";
        return text;
    }
}

/// The driver could not be started, or its connection broke (it exited, closed its output or wrote
/// something that is not JSON-RPC). Calls in flight fail with this exception; none hangs.
public sealed class DriverConnectionException : Exception
{
    public DriverConnectionException() : this("the driver connection is closed") { }

    public DriverConnectionException(string message) : base(message) { }

    public DriverConnectionException(string message, Exception inner) : base(message, inner) { }
}
