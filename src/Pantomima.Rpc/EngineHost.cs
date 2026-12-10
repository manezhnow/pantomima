using Pantomima.Engine;

namespace Pantomima.Rpc;

/// The engine behind every inbound adapter of one driver process: the stdio connection, the socket's
/// connections and the MCP session all call through here, one call at a time (the engine is
/// synchronous, ADR 0006). Waiting for the turn is cancellable, so a `$/cancel` of a call queued
/// behind another client's long wait answers at once.
public sealed class EngineHost : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _ending = new();
    private int _shutDown;

    public EngineHost(IAutomation automation, TextWriter log)
    {
        Automation = automation ?? throw new ArgumentNullException(nameof(automation));
        Log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public IAutomation Automation { get; }

    public TextWriter Log { get; }

    /// Cancelled when the driver ends on a signal: every running call stops before its next OS call.
    public CancellationToken Ending => _ending.Token;

    public bool IsShutDown => Volatile.Read(ref _shutDown) != 0;

    /// Runs one engine call in `session`, after the call in flight (if any). Throws
    /// <see cref="OperationCanceledException"/> when cancelled while waiting for the turn, and
    /// <see cref="ObjectDisposedException"/> after shutdown.
    public T Call<T>(Session session, Func<IAutomation, T> call, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(call);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, _ending.Token);
        _gate.Wait(linked.Token);
        try
        {
            ObjectDisposedException.ThrowIf(IsShutDown, this);
            return call(Automation.Within(session, linked.Token));
        }
        finally
        {
            _gate.Release();
        }
    }

    public Session OpenSession() => Locked(Automation.OpenSession);

    public void CloseSession(Session session) => Locked(() =>
    {
        Automation.CloseSession(session);
        return 0;
    });

    private T Locked<T>(Func<T> f)
    {
        _gate.Wait();
        try
        {
            return f();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Closes every launched app once, after the call in flight (if any) has answered; safe from any
    /// thread. With `cancelRunning` (signals), the call in flight is cancelled first, so it ends at its
    /// next OS call instead of at its deadline. Returns how many apps it closed, or null when it gave up
    /// waiting for the call in flight (or another thread already shut down).
    public int? Shutdown(TimeSpan waitForCall, string reason, bool cancelRunning = false)
    {
        if (cancelRunning) _ending.Cancel();
        if (!_gate.Wait(waitForCall))
        {
            Log.WriteLine($"shutdown ({reason}): a request is still running, so the apps are left to the OS (Windows: their job objects end them with the driver)");
            return null;
        }
        try
        {
            if (Interlocked.Exchange(ref _shutDown, 1) != 0) return null;
            var closed = Automation.Shutdown();
            Log.WriteLine($"shutdown ({reason}): closed {closed} launched app(s)");
            return closed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _ending.Dispose();
        _gate.Dispose();
    }
}
