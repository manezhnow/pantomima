using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Engine;

/// A point in Clock time a call must finish by, and the call's cancellation. The engine asks for a
/// budget before every OS call and sleeps only here, so a cancelled call stops between two OS calls
/// (ADR 0006, "Потоки, дедлайн и отмена"): a port call is never interrupted midway, the next one
/// just does not start.
internal readonly record struct Deadline(IClock Clock, TimeSpan Start, TimeSpan End, CancellationToken Cancel)
{
    public static Deadline After(IClock clock, TimeSpan timeout, CancellationToken cancel)
    {
        var now = clock.Now;
        return new Deadline(clock, now, now + timeout, cancel);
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

    /// Budget for one port call: what is left, but never less than `floor`. Throws `cancelled` when
    /// the client cancelled the call.
    public Budget Budget(TimeSpan floor)
    {
        ThrowIfCancelled();
        var left = Remaining;
        return new Budget(left > floor ? left : floor);
    }

    /// Sleep one poll interval, or less when the deadline is closer.
    public void SleepPoll(TimeSpan poll)
    {
        ThrowIfCancelled();
        var left = Remaining;
        var d = left < poll ? left : poll;
        if (d > TimeSpan.Zero) Clock.Sleep(d);
        ThrowIfCancelled();
    }

    public void ThrowIfCancelled()
    {
        if (Cancel.IsCancellationRequested)
            throw new DriverException(ErrorKind.Cancelled, "the call was cancelled", "nothing after the last OS call was done");
    }
}
