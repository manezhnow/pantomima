namespace Pantomima.Ports;

/// The only source of time for the engine. The real one lives in the composition root; tests use a
/// fake that advances only when slept on.
public interface IClock
{
    /// Monotonic time since an arbitrary origin.
    TimeSpan Now { get; }

    void Sleep(TimeSpan duration);
}
