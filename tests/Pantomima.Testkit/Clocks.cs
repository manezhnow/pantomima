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
