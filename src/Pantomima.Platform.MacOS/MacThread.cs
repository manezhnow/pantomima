using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS;

/// The one platform thread of the macOS adapter (ADR 0006, "Потоки, дедлайн и отмена"). It runs a
/// CFRunLoop, so AX observers (AXEventProcessed for input, later change notifications) can be
/// scheduled on it, and executes every port call: the caller's thread hands the call over through a
/// run loop source and blocks until it is done. The port stays synchronous; each call is bounded by
/// the AX messaging timeout that the adapter sets from the call's budget, so the rendezvous never
/// outlives the budget by more than one AX message.
internal sealed unsafe class MacThread : IDisposable
{
    private readonly ConcurrentQueue<IWork> _queue = new();
    private readonly Thread _thread;
    private GCHandle _self;
    private IntPtr _runLoop;
    private IntPtr _source;

    public MacThread(string name = "pantomima-ax")
    {
        _self = GCHandle.Alloc(this);
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Loop(ready)) { IsBackground = true, Name = name };
        _thread.Start();
        ready.Wait(); // the rendezvous with the new thread's run loop, not a wait for an effect
    }

    /// The thread's CFRunLoop, for sources and AX observers (AXObserverGetRunLoopSource) that must
    /// fire on the platform thread. Add them with <see cref="AddSource"/>.
    public IntPtr RunLoop => _runLoop;

    /// Whether the caller already is the platform thread.
    public bool IsCurrent => Environment.CurrentManagedThreadId == _thread.ManagedThreadId;

    /// Schedules a CFRunLoopSource (an AXObserver's) on the platform thread's run loop.
    public void AddSource(IntPtr source) => Run(() => CF.CFRunLoopAddSource(_runLoop, source, CF.DefaultMode));

    public void RemoveSource(IntPtr source) => Run(() => CF.CFRunLoopRemoveSource(_runLoop, source, CF.DefaultMode));

    private void Loop(ManualResetEventSlim ready)
    {
        _runLoop = CF.CFRetain(CF.CFRunLoopGetCurrent());
        var context = new CF.RunLoopSourceContext { Info = GCHandle.ToIntPtr(_self), Perform = &Perform };
        _source = CF.CFRunLoopSourceCreate(IntPtr.Zero, 0, &context); // the context is copied
        CF.CFRunLoopAddSource(_runLoop, _source, CF.DefaultMode);
        ready.Set();
        CF.CFRunLoopRun(); // until Dispose stops it
    }

    [UnmanagedCallersOnly]
    private static void Perform(IntPtr info)
    {
        if (GCHandle.FromIntPtr(info).Target is MacThread t) t.Drain();
    }

    private void Drain()
    {
        while (_queue.TryDequeue(out var work)) work.Execute();
    }

    /// Runs `f` on the platform thread and returns its result. Its exceptions come back to the caller;
    /// anything but a PlatformException becomes one (Other), so nothing else leaves the port (rule 4).
    public T Run<T>(Func<T> f)
    {
        ArgumentNullException.ThrowIfNull(f);
        if (IsCurrent) return Guard(f);
        using var work = new Work<T>(f);
        _queue.Enqueue(work);
        CF.CFRunLoopSourceSignal(_source);
        CF.CFRunLoopWakeUp(_runLoop);
        return work.Result();
    }

    public void Run(Action f) => Run(() =>
    {
        f();
        return 0;
    });

    private static T Guard<T>(Func<T> f)
    {
        try
        {
            return f();
        }
        catch (ObjectDisposedException e)
        {
            throw new PlatformException(PlatformFailure.Gone, "the element was released with an older read", null, e);
        }
        catch (Exception e) when (e is not PlatformException)
        {
            throw new PlatformException(PlatformFailure.Other, $"macOS adapter: {e.GetType().Name}: {e.Message}", null, e);
        }
    }

    public void Dispose()
    {
        if (_runLoop != IntPtr.Zero) CF.CFRunLoopStop(_runLoop);
        if (_self.IsAllocated) _self.Free();
    }

    private interface IWork
    {
        void Execute();
    }

    private sealed class Work<T>(Func<T> f) : IWork, IDisposable
    {
        private readonly ManualResetEventSlim _done = new();
        private T? _result;
        private ExceptionDispatchInfo? _error;

        public void Execute()
        {
            try
            {
                _result = Guard(f);
            }
            catch (Exception e)
            {
                _error = ExceptionDispatchInfo.Capture(e);
            }
            finally
            {
                _done.Set();
            }
        }

        public T Result()
        {
            _done.Wait(); // the platform thread runs the call; bounded by the AX messaging timeout
            _error?.Throw();
            return _result!;
        }

        public void Dispose() => _done.Dispose();
    }
}
