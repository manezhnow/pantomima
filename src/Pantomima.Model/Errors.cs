using System.Text.Json.Serialization;

namespace Pantomima.Model;

/// `data.kind` of a domain error (JSON-RPC code -32000).
[JsonConverter(typeof(SnakeEnumConverter<ErrorKind>))]
public enum ErrorKind
{
    Strict,
    Timeout,
    NotFound,
    NotActionable,
    NoSemanticRoute,
    AppNotFound,
    NotOwned,
    StaleRef,
    Unsupported,
    Platform,

    /// Keys were not sent: the app's window does not have the keyboard focus (rule 16).
    NotFocused,

    /// The client cancelled the call (`$/cancel`, a closed connection, an MCP cancellation). The engine
    /// stops between two OS calls; what was already delivered stays delivered.
    Cancelled,

    /// The OS refused: the driver (or the app that runs it) lacks a permission, such as Accessibility or
    /// Screen Recording on macOS. `hint` says how to grant it; `hello.missingPermissions` lists them.
    PermissionDenied,
}

/// A match as reported in `candidates` and in a timeout's last observation.
public sealed record Candidate(Role Role, string? Name = null, string? TestId = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Value { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Enabled { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Offscreen { get; init; }
}

/// A candidate of an ambiguous selector with a selector that picks it alone, or null when no
/// selector the engine can build (testId, role and name, within a uniquely named ancestor) does.
public sealed record CandidateSelector(Candidate Candidate, Selector? Unique);

/// What the engine last saw before it gave up: `data.last` of a timeout.
public sealed record Observation(int Matches, IReadOnlyList<Candidate> Sample, string Reason);

/// `data` of a domain error.
public sealed record ErrorData(ErrorKind Kind, string Message)
{
    public string? Hint { get; init; }
    public IReadOnlyList<Candidate>? Candidates { get; init; }
    public Observation? Last { get; init; }
}

/// A domain error: becomes JSON-RPC -32000 with `data`, or an MCP tool error text.
public sealed class DriverException : Exception
{
    public DriverException(ErrorKind kind, string message, string? hint = null) : base(message)
    {
        Kind = kind;
        Hint = hint;
    }

    public DriverException() : this(ErrorKind.Platform, "driver error") { }

    public DriverException(string message) : this(ErrorKind.Platform, message) { }

    public DriverException(string message, Exception inner) : base(message, inner) => Kind = ErrorKind.Platform;

    public ErrorKind Kind { get; }
    public string? Hint { get; }
    public IReadOnlyList<Candidate>? Candidates { get; init; }
    public Observation? Last { get; init; }

    public ErrorData ToData() => new(Kind, Message) { Hint = Hint, Candidates = Candidates, Last = Last };
}

/// Bad params: JSON-RPC -32602.
public sealed class InvalidParamsException : Exception
{
    public InvalidParamsException(string message) : base(message) { }

    public InvalidParamsException() : this("invalid params") { }

    public InvalidParamsException(string message, Exception inner) : base(message, inner) { }
}
