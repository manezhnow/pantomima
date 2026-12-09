using Pantomima.Ports;

namespace Pantomima.Engine;

/// A point in Clock time a call must finish by.
internal readonly record struct Deadline(IClock Clock, TimeSpan Start, TimeSpan End)
{
    public static Deadline After(IClock clock, TimeSpan timeout)
    {
        var now = clock.Now;
        return new Deadline(clock, now, now + timeout);
    }

    public TimeSpan Remaining
    {
        get
        {
            var left = End - Clock.Now;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    public bool Passed => Clock.Now >= End;

    public TimeSpan Elapsed => Clock.Now - Start;

    /// Budget for one port call: what is left, but never less than `floor`.
    public Budget Budget(TimeSpan floor)
    {
        var left = Remaining;
        return new Budget(left > floor ? left : floor);
    }

    /// Sleep one poll interval, or less when the deadline is closer.
    public void SleepPoll(TimeSpan poll)
    {
        var left = Remaining;
        var d = left < poll ? left : poll;
        if (d > TimeSpan.Zero) Clock.Sleep(d);
    }
}
