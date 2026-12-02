namespace Pantomima;

/// <summary>An error from the driver, with what a person or an agent needs to recover.</summary>
public class PantomimaException : Exception
{
    /// <summary>Creates an error of the given kind.</summary>
    public PantomimaException(string message, ErrorKind kind = ErrorKind.Driver, IReadOnlyList<ElementInfo>? candidates = null, string? hint = null, Exception? innerException = null)
        : base(hint is null ? message : $"{message}\nHint: {hint}", innerException)
    {
        Kind = kind;
        Candidates = candidates ?? [];
        Hint = hint;
    }

    /// <summary>What went wrong. <see cref="ErrorKind.Driver"/> for errors on the client side.</summary>
    public ErrorKind Kind { get; }

    /// <summary>Elements that matched, for strict mode violations and timeouts.</summary>
    public IReadOnlyList<ElementInfo> Candidates { get; }

    /// <summary>A short hint, when the driver has one.</summary>
    public string? Hint { get; }
}

/// <summary>Thrown when an <see cref="Assertions.Expect"/> assertion is still false at its timeout.</summary>
public class PantomimaAssertionException(string message) : Exception(message);
