using System.Runtime.InteropServices;
using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;
using static Pantomima.Platform.MacOS.Native.CGEvents;

namespace Pantomima.Platform.MacOS;

/// Confirms that an app has handled posted input (fact mac.input.event-processed), as XCTest does:
/// every event carries a serial number in kCGEventSourceUserData, and AppKit posts the accessibility
/// notification AXEventProcessed with that number under AXEventSourceUserDataKey once its event loop
/// has dispatched the event. Waiting for it replaces fixed pauses between keys and clicks.
///
/// Lives on the platform thread (<see cref="MacThread"/>) and is called only there. The observers'
/// run loop sources are in a private run loop mode, so a wait here runs nothing but them.
internal sealed unsafe class InputConfirmation : IDisposable
{
    /// The cap on one wait (B `HandledInput.cs`: 1 s). An app that has never confirmed and lets a wait
    /// run out is taken for one that does not post the notification, and is not waited for again.
    internal static readonly TimeSpan Cap = TimeSpan.FromSeconds(1);

    /// The high half of every serial: "Pant", so a log can tell our events from a person's.
    internal const long Mark = 0x5061_6E74L << 32;

    private static readonly IntPtr Mode = CF.Constant("com.pantomima.input");
    private static readonly IntPtr Notification = CF.Constant("AXEventProcessed");
    private static readonly IntPtr UserDataKey = CF.Constant("AXEventSourceUserDataKey");

    private sealed class App
    {
        public IntPtr Observer;
        public IntPtr Source;
        public long Processed; // the highest serial the app reported
        public bool Confirmed; // it has reported at least once
        public bool Silent; // a wait ran out before it ever confirmed: no more waiting for it
    }

    private readonly Dictionary<int, App> _apps = [];
    private readonly GCHandle _self;
    private readonly IntPtr _runLoop;
    private long _serial;

    public InputConfirmation()
    {
        _self = GCHandle.Alloc(this);
        _runLoop = CF.CFRunLoopGetCurrent();
    }

    /// The serial for the next event.
    public long Next() => Mark | ++_serial;

    /// Starts listening to `pid` before its first event, so no confirmation is missed. False when the
    /// app cannot be observed: it is then never waited for.
    public bool Watch(int pid)
    {
        if (_apps.TryGetValue(pid, out var known)) return !known.Silent;
        var app = new App();
        _apps[pid] = app;
        var observer = IntPtr.Zero;
        if (Ax.Code("AXObserverCreateWithInfoCallback", () => AXObserverCreateWithInfoCallback(pid, &OnNotification, out observer)) != AXError.Success
            || observer == IntPtr.Zero)
        {
            app.Silent = true;
            return false;
        }
        using var element = new CFRef(AX.AXUIElementCreateApplication(pid));
        var refcon = GCHandle.ToIntPtr(_self);
        var h = element.Handle;
        if (Ax.Code("AXObserverAddNotification(AXEventProcessed)", () => AXObserverAddNotification(observer, h, Notification, refcon)) != AXError.Success)
        {
            CF.CFRelease(observer);
            app.Silent = true;
            return false;
        }
        app.Observer = observer;
        app.Source = AXObserverGetRunLoopSource(observer);
        CF.CFRunLoopAddSource(_runLoop, app.Source, Mode);
        return true;
    }

    /// Waits until `pid` reports `serial` (or a later one) as handled, at most <see cref="Cap"/> and
    /// the call's budget. Returns whether it did.
    public bool Wait(int pid, long serial, Budget b)
    {
        if (!_apps.TryGetValue(pid, out var app) || app.Silent) return false;
        var limit = b.Remaining < Cap ? b.Remaining : Cap;
        var deadline = Environment.TickCount64 + (long)limit.TotalMilliseconds;
        while (app.Processed < serial)
        {
            var left = deadline - Environment.TickCount64;
            if (left <= 0)
            {
                if (!app.Confirmed) app.Silent = true;
                return false;
            }
            // pacing: mac.input.event-processed (runs this mode's observers only, until one fires)
            _ = CFRunLoopRunInMode(Mode, left / 1000.0, true);
        }
        return true;
    }

    /// Forgets an app: its observer and source go.
    public void Forget(int pid)
    {
        if (!_apps.Remove(pid, out var app) || app.Observer == IntPtr.Zero) return;
        CF.CFRunLoopRemoveSource(_runLoop, app.Source, Mode);
        CF.CFRelease(app.Observer);
    }

    public void Dispose()
    {
        foreach (var pid in _apps.Keys.ToList()) Forget(pid);
        _self.Free();
    }

    [UnmanagedCallersOnly]
    private static void OnNotification(IntPtr observer, IntPtr element, IntPtr notification, IntPtr info, IntPtr refcon)
    {
        // An exception must not unwind into AppKit's run loop: a malformed notification is ignored.
        try
        {
            if (refcon == IntPtr.Zero || GCHandle.FromIntPtr(refcon).Target is not InputConfirmation self) return;
            var number = CF.Get(info, UserDataKey);
            if (number == IntPtr.Zero || !CFNumberGetInt64(number, NumberSInt64Type, out var serial) || (serial & ~0xFFFF_FFFFL) != Mark) return;
            foreach (var app in self._apps.Values)
            {
                if (app.Observer != observer) continue;
                app.Confirmed = true;
                if (serial > app.Processed) app.Processed = serial;
            }
        }
        catch (InvalidOperationException)
        {
        }
    }
}
