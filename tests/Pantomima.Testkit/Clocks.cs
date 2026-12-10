using Pantomima.Ports;

namespace Pantomima.Testkit;

/// Time that moves only when the engine sleeps or a test advances it: waits cost no wall time.
public sealed class FakeClock : IClock
{
    public TimeSpan Now { get; private set; } = TimeSpan.FromSeconds(100);
    public int Sleeps { get; private set; }

    public void Sleep(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) throw new InvalidOperationException("the engine never sleeps for nothing");
        Sleeps++;
        Now += duration;
    }

    public void Advance(TimeSpan d) => Now += d;
}

/// Wall-clock time: a 30 s wait really takes 30 s (for tests about cancellation and timing across a process).
public sealed class RealClock : IClock
{
    public TimeSpan Now => System.Diagnostics.Stopwatch.GetElapsedTime(0);

    public void Sleep(TimeSpan duration) => Thread.Sleep(duration);
}
