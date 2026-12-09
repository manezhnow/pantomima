namespace Pantomima.Engine;

public sealed record EngineOptions
{
    public static EngineOptions Default { get; } = new();

    public string Name { get; init; } = "pantomima-driver";
    public string Version { get; init; } = "0.1.0";
    public TimeSpan DefaultTimeout { get; init; } = TimeSpan.FromMilliseconds(5000);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(50);
    public TimeSpan EffectWindow { get; init; } = TimeSpan.FromMilliseconds(1000);

    /// The least budget an OS call gets, even right at the deadline, so the last read can still
    /// answer. Keeps every call within timeout + 500 ms.
    public TimeSpan MinCallBudget { get; init; } = TimeSpan.FromMilliseconds(250);

    /// How long `Shutdown` lets launched apps close gracefully before it kills them.
    public TimeSpan ShutdownGrace { get; init; } = TimeSpan.FromMilliseconds(2000);

    /// After a kill, how long close waits to see the process gone.
    public TimeSpan KillWait { get; init; } = TimeSpan.FromMilliseconds(500);
}
