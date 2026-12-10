// Throwaway probe for the macOS input and process facts (not part of E). Prints what it sees.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

internal static unsafe class Program
{
    const string AS = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    const string CS = "/System/Library/Frameworks/CoreServices.framework/CoreServices";

    [DllImport(AS)] static extern IntPtr AXUIElementCreateApplication(int pid);
    [DllImport(AS)] static extern int AXObserverCreateWithInfoCallback(int pid, delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void> cb, out IntPtr observer);
    [DllImport(AS)] static extern int AXObserverCreate(int pid, delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, void> cb, out IntPtr observer);
    [DllImport(AS)] static extern int AXObserverAddNotification(IntPtr obs, IntPtr el, IntPtr name, IntPtr refcon);
    [DllImport(AS)] static extern IntPtr AXObserverGetRunLoopSource(IntPtr obs);
    [DllImport(AS)] static extern byte AXIsProcessTrusted();
    [DllImport(AS)] static extern int AXUIElementCopyAttributeValue(IntPtr el, IntPtr attr, out IntPtr value);
    [DllImport(AS)] static extern IntPtr CGEventCreateKeyboardEvent(IntPtr src, ushort key, byte down);
    [DllImport(AS)] static extern IntPtr CGEventCreateMouseEvent(IntPtr src, uint type, CGPoint p, uint button);
    [DllImport(AS)] static extern void CGEventSetIntegerValueField(IntPtr ev, uint field, long v);
    [DllImport(AS)] static extern long CGEventGetIntegerValueField(IntPtr ev, uint field);
    [DllImport(AS)] static extern void CGEventSetFlags(IntPtr ev, ulong flags);
    [DllImport(AS)] static extern void CGEventKeyboardSetUnicodeString(IntPtr ev, nuint len, char* s);
    [DllImport(AS)] static extern void CGEventPostToPid(int pid, IntPtr ev);
    [DllImport(AS)] static extern void CGEventPost(uint tap, IntPtr ev);
    [DllImport(AS)] static extern IntPtr CGEventSourceCreate(int state);
    [DllImport(AS)] static extern long CGEventSourceGetUserData(IntPtr src);
    [DllImport(AS)] static extern void CGEventSourceSetUserData(IntPtr src, long v);
    [DllImport(AS)] static extern ulong CGEventSourceFlagsState(int state);
    [DllImport(AS)] static extern byte CGPreflightPostEventAccess();
    [DllImport(CF)] static extern IntPtr CFRunLoopGetCurrent();
    [DllImport(CF)] static extern void CFRunLoopAddSource(IntPtr rl, IntPtr src, IntPtr mode);
    [DllImport(CF)] static extern int CFRunLoopRunInMode(IntPtr mode, double seconds, byte returnAfterSourceHandled);
    [DllImport(CF)] static extern IntPtr CFStringCreateWithCString(IntPtr alloc, string s, uint enc);
    [DllImport(CF)] static extern IntPtr CFCopyDescription(IntPtr o);
    [DllImport(CF)] static extern byte CFStringGetCString(IntPtr s, byte* buf, nint size, uint enc);
    [DllImport(CF)] static extern void CFRelease(IntPtr o);
    [DllImport(CF)] static extern IntPtr CFDataGetBytePtr(IntPtr d);
    [DllImport(CF)] static extern nint CFArrayGetCount(IntPtr a);
    [DllImport(CF)] static extern IntPtr CFArrayGetValueAtIndex(IntPtr a, nint i);
    [DllImport(CF)] static extern IntPtr CFDictionaryCreate(IntPtr alloc, IntPtr* keys, IntPtr* values, nint n, IntPtr kcb, IntPtr vcb);
    [DllImport(Carbon)] static extern IntPtr TISCopyCurrentKeyboardLayoutInputSource();
    [DllImport(Carbon)] static extern IntPtr TISCopyCurrentKeyboardInputSource();
    [DllImport(Carbon)] static extern IntPtr TISCopyCurrentASCIICapableKeyboardLayoutInputSource();
    [DllImport(Carbon)] static extern IntPtr TISGetInputSourceProperty(IntPtr src, IntPtr key);
    [DllImport(Carbon)] static extern IntPtr TISCreateInputSourceList(IntPtr props, byte includeAll);
    [DllImport(Carbon)] static extern int TISEnableInputSource(IntPtr src);
    [DllImport(Carbon)] static extern int TISSelectInputSource(IntPtr src);
    [DllImport(Carbon)] static extern byte LMGetKbdType();
    [DllImport(CS)] static extern int UCKeyTranslate(IntPtr layout, ushort code, ushort action, uint modState, uint kbdType, uint options, ref uint deadKeyState, nuint max, out nuint len, char* buf);
    [DllImport("libc")] static extern int getpgid(int pid);
    [DllImport("libc")] static extern int getsid(int pid);
    [DllImport("libc")] static extern int kill(int pid, int sig);

    [StructLayout(LayoutKind.Sequential)] struct CGPoint { public double X, Y; }

    static IntPtr Str(string s) => CFStringCreateWithCString(0, s, 0x08000100);
    static IntPtr Export(string lib, string name) => *(IntPtr*)NativeLibrary.GetExport(NativeLibrary.Load(lib), name);

    static string Desc(IntPtr o)
    {
        if (o == 0) return "(null)";
        var d = CFCopyDescription(o);
        var buf = stackalloc byte[8192];
        var s = CFStringGetCString(d, buf, 8192, 0x08000100) != 0 ? Encoding.UTF8.GetString(buf, new Span<byte>(buf, 8192).IndexOf((byte)0)) : "?";
        CFRelease(d);
        return s;
    }

    static readonly List<string> Seen = [];

    [UnmanagedCallersOnly]
    static void OnInfo(IntPtr obs, IntPtr el, IntPtr name, IntPtr info, IntPtr refcon)
    {
        Seen.Add($"{Desc(name)} info={Desc(info).Replace('\n', ' ')}");
    }

    static int Pump(double s) => CFRunLoopRunInMode(Export(CF, "kCFRunLoopDefaultMode"), s, 0);

    static void Main()
    {
        Console.WriteLine($"AXIsProcessTrusted={AXIsProcessTrusted()} CGPreflightPostEventAccess={CGPreflightPostEventAccess()} main thread id={Environment.CurrentManagedThreadId}");
        Layouts();
        Processes();
        EventProcessed();
    }

    // --- layouts ----------------------------------------------------------------------------------
    static string Id(IntPtr src) => Desc(TISGetInputSourceProperty(src, Export(Carbon, "kTISPropertyInputSourceID")));

    static string Translate(IntPtr src, ushort code, uint mods)
    {
        var data = TISGetInputSourceProperty(src, Export(Carbon, "kTISPropertyUnicodeKeyLayoutData"));
        if (data == 0) return "<no uchr>";
        uint dead = 0;
        var buf = stackalloc char[8];
        var r = UCKeyTranslate(CFDataGetBytePtr(data), code, 3 /*kUCKeyActionDisplay*/, mods, LMGetKbdType(), 1 /*NoDeadKeys*/, ref dead, 8, out var len, buf);
        return r == 0 ? new string(buf, 0, (int)len) : $"<err {r}>";
    }

    static IntPtr Find(string id)
    {
        var k = Export(Carbon, "kTISPropertyInputSourceID");
        var v = Str(id);
        var dict = CFDictionaryCreate(0, &k, &v, 1, NativeLibrary.GetExport(NativeLibrary.Load(CF), "kCFTypeDictionaryKeyCallBacks"), NativeLibrary.GetExport(NativeLibrary.Load(CF), "kCFTypeDictionaryValueCallBacks"));
        var list = TISCreateInputSourceList(dict, 1);
        return list != 0 && CFArrayGetCount(list) > 0 ? CFArrayGetValueAtIndex(list, 0) : 0;
    }

    static void Dump(string label)
    {
        var cur = TISCopyCurrentKeyboardLayoutInputSource();
        var ascii = TISCopyCurrentASCIICapableKeyboardLayoutInputSource();
        var sb = new StringBuilder();
        foreach (ushort c in new ushort[] { 0, 1, 6, 12, 13, 18, 41, 46 }) sb.Append($" {c}={Translate(cur, c, 0)}/{Translate(cur, c, 2 /*shift>>8*/)}");
        Console.WriteLine($"[{label}] current={Id(cur)} input={Id(TISCopyCurrentKeyboardInputSource())} ascii={Id(ascii)} kbdType={LMGetKbdType()}{sb}");
    }

    static void Layouts()
    {
        Dump("main");
        var t = new Thread(() =>
        {
            try { Dump("background thread"); } catch (Exception e) { Console.WriteLine("background TIS: " + e); }
        });
        t.Start();
        t.Join();
        foreach (var id in new[] { "com.apple.keylayout.Russian", "com.apple.keylayout.French", "com.apple.keylayout.ABC", "com.apple.keylayout.US" })
        {
            var src = Find(id);
            if (src == 0) { Console.WriteLine($"{id}: not found"); continue; }
            var en = TISEnableInputSource(src);
            var sel = TISSelectInputSource(src);
            Console.WriteLine($"{id}: enable={en} select={sel}");
            Dump(id);
        }
    }

    // --- processes --------------------------------------------------------------------------------
    static int? NewPid(string exe, HashSet<int> before)
    {
        foreach (var p in Process.GetProcesses())
        {
            try { if (!before.Contains(p.Id) && p.MainModule?.FileName?.Contains(exe, StringComparison.Ordinal) == true) return p.Id; }
            catch { }
        }
        return null;
    }

    static void Processes()
    {
        var me = Environment.ProcessId;
        Console.WriteLine($"driver pid={me} pgid={getpgid(me)} sid={getsid(me)}");
        foreach (var app in new[] { "/System/Applications/TextEdit.app", "/System/Applications/Calculator.app" })
        {
            var before = Process.GetProcesses().Select(p => p.Id).ToHashSet();
            var sw = Stopwatch.StartNew();
            using var open = Process.Start(new ProcessStartInfo("/usr/bin/open", ["-n", "-a", app, "--args", "--probe"]) { RedirectStandardError = true })!;
            open.WaitForExit();
            var opened = sw.ElapsedMilliseconds;
            var exe = Path.GetFileNameWithoutExtension(app);
            int? pid = NewPid("/Contents/MacOS/" + exe, before);
            var found = sw.ElapsedMilliseconds;
            var polls = 0;
            while (pid is null && sw.ElapsedMilliseconds < 5000) { Thread.Sleep(20); polls++; pid = NewPid("/Contents/MacOS/" + exe, before); }
            Console.WriteLine($"{app}: open exit={open.ExitCode} in {opened} ms, pid={pid} (found at {found} ms after {polls} polls) err={open.StandardError.ReadToEnd().Trim()}");
            if (pid is int p)
            {
                using var ps = Process.Start(new ProcessStartInfo("/bin/ps", ["-o", "pid,ppid,pgid,sess,lstart,command", "-p", p.ToString()]) { RedirectStandardOutput = true })!;
                Console.WriteLine(ps.StandardOutput.ReadToEnd());
                Console.WriteLine($"getpgid={getpgid(p)} getsid={getsid(p)}");
                if (exe == "Calculator") { Console.WriteLine($"killpg -> {kill(-p, 15)} errno={Marshal.GetLastPInvokeError()}"); Thread.Sleep(1500); Console.WriteLine($"alive after killpg: {kill(p, 0) == 0}"); }
            }
        }
    }

    // --- AXEventProcessed -------------------------------------------------------------------------
    static void EventProcessed()
    {
        var pid = Process.GetProcessesByName("TextEdit").Select(p => p.Id).FirstOrDefault();
        Console.WriteLine($"TextEdit pid={pid}");
        if (pid == 0) return;
        // Cmd+N for a document in front (the open panel may be showing).
        Pump(1.0);
        var app = AXUIElementCreateApplication(pid);
        Console.WriteLine($"AXFocusedWindow before: {(AXUIElementCopyAttributeValue(app, Str("AXFocusedWindow"), out var w) == 0 ? Desc(w)[..Math.Min(200, Desc(w).Length)] : "none")}");

        var rc = AXObserverCreateWithInfoCallback(pid, &OnInfo, out var obs);
        Console.WriteLine($"AXObserverCreateWithInfoCallback={rc}");
        foreach (var n in new[] { "AXEventProcessed", "AXFocusedUIElementChanged", "AXValueChanged" })
            Console.WriteLine($"add {n} = {AXObserverAddNotification(obs, app, Str(n), 0)}");
        CFRunLoopAddSource(CFRunLoopGetCurrent(), AXObserverGetRunLoopSource(obs), Export(CF, "kCFRunLoopDefaultMode"));

        void Key(string how, ushort code, ulong flags, long serial, IntPtr src, string? text = null)
        {
            Seen.Clear();
            var sw = Stopwatch.StartNew();
            foreach (var down in new byte[] { 1, 0 })
            {
                var ev = CGEventCreateKeyboardEvent(src, code, down);
                CGEventSetFlags(ev, flags);
                CGEventSetIntegerValueField(ev, 42, serial + down);
                if (text is not null) fixed (char* t = text) CGEventKeyboardSetUnicodeString(ev, (nuint)text.Length, t);
                Console.WriteLine($"   readback userdata={CGEventGetIntegerValueField(ev, 42)}");
                if (how == "pid") CGEventPostToPid(pid, ev); else CGEventPost(0, ev);
                CFRelease(ev);
            }
            var firstAt = -1L;
            while (sw.ElapsedMilliseconds < 1500)
            {
                Pump(0.05);
                if (Seen.Count > 0 && firstAt < 0) firstAt = sw.ElapsedMilliseconds;
            }
            Console.WriteLine($"{how} key {code} flags {flags:x} serial {serial}: first at {firstAt} ms, {Seen.Count} notifications");
            foreach (var s in Seen.Take(8)) Console.WriteLine("   " + s);
        }

        // Activate TextEdit with the open command again (front), then new document.
        Process.Start("/usr/bin/open", ["-a", "TextEdit"])!.WaitForExit();
        Pump(1.0);
        var priv = CGEventSourceCreate(-1);
        var hid = CGEventSourceCreate(1);
        Key("hid", 45, 0x100000, 1000, 0); // Cmd+N
        Pump(1.0);
        Key("hid", 0, 0, 2000, 0);       // a
        Key("hid", 1, 0, 3000, priv);    // s with private source
        Key("pid", 2, 0, 4000, 0);       // d to pid
        Key("pid", 3, 0, 5000, hid);     // f to pid with hid source
        Key("hid", 0, 0, 6000, 0, "ы");  // unicode string
        Console.WriteLine($"AXValue of focused: {(AXUIElementCopyAttributeValue(app, Str("AXFocusedUIElement"), out var f) == 0 && AXUIElementCopyAttributeValue(f, Str("AXValue"), out var v) == 0 ? Desc(v) : "?")}");
        Console.WriteLine($"flags state hid={CGEventSourceFlagsState(1):x} combined={CGEventSourceFlagsState(0):x}");
    }
}
