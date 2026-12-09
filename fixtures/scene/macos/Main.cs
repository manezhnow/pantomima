using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using AppKit;
using CoreFoundation;
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using PantomimaSceneMac;

SceneOptions options;
try
{
    options = SceneOptions.Parse(args);
}
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}

NSApplication.Init();
var app = NSApplication.SharedApplication;
app.ActivationPolicy = NSApplicationActivationPolicy.Regular;
app.Delegate = new AppDelegate(options);
app.Run();
return 0;

namespace PantomimaSceneMac
{
    /// Command line of every scene implementation; scene.json documents it under app.launch.
    public sealed record SceneOptions(string Screen, int HangMs, int SlowMs, int OverlayDelayMs, string Layout, int KeyDelayMs = 0)
    {
        public static readonly string[] Screens = ["form", "rows", "faults"];

        public static SceneOptions Parse(string[] args)
        {
            var o = new SceneOptions("form", 5000, 1000, 500, "ru");
            for (var i = 0; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
                int Ms() => int.TryParse(Next(), out var n) && n >= 0 ? n : throw new ArgumentException($"{args[i - 1]} needs a number of milliseconds");
                o = args[i] switch
                {
                    "--screen" => o with { Screen = Next() },
                    "--hang-ms" => o with { HangMs = Ms() },
                    "--slow-ms" => o with { SlowMs = Ms() },
                    "--overlay-delay-ms" => o with { OverlayDelayMs = Ms() },
                    "--layout" => o with { Layout = Next() },
                    "--key-delay-ms" => o with { KeyDelayMs = Ms() },
                    // Added by macOS when an app is started from Finder or open(1).
                    var a when a.StartsWith("-psn_", StringComparison.Ordinal) => o,
                    _ => throw new ArgumentException($"unknown argument {args[i]}"),
                };
            }
            if (!Screens.Contains(o.Screen)) throw new ArgumentException($"unknown screen {o.Screen}; this implementation has {string.Join(", ", Screens)}");
            return o;
        }
    }

    public sealed class AppDelegate(SceneOptions options) : NSApplicationDelegate
    {
        private NSWindow? _window;
        private Faults? _faults;

        public override void DidFinishLaunching(NSNotification notification)
        {
            NSView content;
            switch (options.Screen)
            {
                case "form":
                    content = Screens.Form();
                    break;
                case "rows":
                    content = Screens.Rows();
                    break;
                default:
                    _faults = new Faults(options);
                    content = _faults.View;
                    break;
            }

            _window = new NSWindow(new CGRect(200, 200, 440, 400), NSWindowStyle.Titled | NSWindowStyle.Closable, NSBackingStore.Buffered, false)
            {
                Title = "Pantomima Scene: " + options.Screen,
                ContentView = content,
            };
            _faults?.Attach(_window);
            _window.Center();
            _window.MakeKeyAndOrderFront(null);
            // Activate() replaces it only from macOS 14; the scene supports 12.
#pragma warning disable CA1422
            NSApplication.SharedApplication.ActivateIgnoringOtherApps(true);
#pragma warning restore CA1422
        }

        public override bool ApplicationShouldTerminateAfterLastWindowClosed(NSApplication sender) => true;
    }

    /// Small helpers so each screen reads like scene.json. NSView.Identifier becomes AXIdentifier (the test id);
    /// AccessibilityLabel becomes AXDescription, the accessible name of controls without a title.
    public static class Ui
    {
        public static T Id<T>(this T view, string testId, string? name = null) where T : NSView
        {
            view.Identifier = testId;
            if (name is not null) view.AccessibilityLabel = name;
            return view;
        }

        public static NSButton Button(string testId, string title) =>
            new NSButton { Title = title, BezelStyle = NSBezelStyle.Rounded }.Id(testId);

        public static NSTextField Status() => NSTextField.CreateLabel("Ready").Id("status");

        public static NSTextField TextField(string testId, string name, int width)
        {
            var field = new NSTextField { StringValue = "" }.Id(testId, name);
            field.WidthAnchor.ConstraintEqualTo(width).Active = true;
            return field;
        }

        public static NSStackView Column(params NSView[] views)
        {
            var stack = NSStackView.FromViews(views);
            stack.Orientation = NSUserInterfaceLayoutOrientation.Vertical;
            stack.Alignment = NSLayoutAttribute.Leading;
            stack.EdgeInsets = new NSEdgeInsets(16, 16, 16, 16);
            return stack;
        }
    }

    public static class Screens
    {
        /// Screen "form" of scene.json.
        public static NSView Form()
        {
            var status = Ui.Status();
            var editor = Ui.TextField("editor", "Text editor", 300);

            var save = Ui.Button("save", "Save");
            save.Activated += (_, _) => status.StringValue = "Saved: " + editor.StringValue;

            var cancel = Ui.Button("cancel", "Cancel");
            cancel.Enabled = false;

            // Turns on a moment after launch, to test auto-waiting.
            var publish = Ui.Button("publish", "Publish");
            publish.Enabled = false;
            publish.Activated += (_, _) => status.StringValue = "Published";
            NSTimer.CreateScheduledTimer(0.8, false, _ => publish.Enabled = true);

            var wrap = new NSButton { Title = "Word wrap" }.Id("wrap");
            wrap.SetButtonType(NSButtonType.Switch);
            wrap.Activated += (_, _) => status.StringValue = wrap.State == NSCellStateValue.On ? "Word wrap: on" : "Word wrap: off";

            var size = new NSPopUpButton(new CGRect(0, 0, 200, 26), false).Id("size", "Size");
            size.AddItems(["Small", "Medium", "Large"]);
            size.Activated += (_, _) => status.StringValue = "Size: " + size.TitleOfSelectedItem;

            var volume = new NSSlider { MinValue = 0, MaxValue = 100, DoubleValue = 20 }.Id("volume", "Volume");
            volume.WidthAnchor.ConstraintEqualTo(300).Active = true;
            volume.Activated += (_, _) => status.StringValue = string.Create(CultureInfo.InvariantCulture, $"Volume: {volume.DoubleValue:0}");

            return Ui.Column(editor, save, cancel, publish, wrap, size, volume, status);
        }

        public const int RowCount = 10000;

        /// Screen "rows" of scene.json: a view-based NSTableView of 10 000 rows with one column.
        /// AppKit makes cell views only for visible rows, the AppKit form of virtualization.
        public static NSView Rows()
        {
            var table = new NSTableView { HeaderView = null, UsesAlternatingRowBackgroundColors = true }.Id("rows", "Rows");
            table.AddColumn(new NSTableColumn("row") { Width = 240 });
            table.DataSource = new RowsSource();
            table.Delegate = new RowsDelegate();
            var scroll = new NSScrollView { DocumentView = table, HasVerticalScroller = true };
            scroll.WidthAnchor.ConstraintEqualTo(260).Active = true;
            scroll.HeightAnchor.ConstraintEqualTo(400).Active = true;
            var status = NSTextField.CreateLabel($"{RowCount} rows").Id("rows-status");
            return Ui.Column(scroll, status);
        }

        private sealed class RowsSource : NSTableViewDataSource
        {
            public override nint GetRowCount(NSTableView tableView) => RowCount;
        }

        private sealed class RowsDelegate : NSTableViewDelegate
        {
            // No reuse identifier: it would become the AXIdentifier of every cell.
            public override NSView GetViewForItem(NSTableView tableView, NSTableColumn tableColumn, nint row) =>
                NSTextField.CreateLabel($"Row {row + 1:D5}");
        }
    }

    /// Screen "faults" of scene.json: a hung UI thread, slow accessibility, a window over the target,
    /// a keyboard layout switch and a log of the input the window received.
    public sealed class Faults
    {
        private const int MaxLogLines = 500;
        private readonly SceneOptions _options;
        private readonly NSTextField _status = Ui.Status();
        private readonly NSTextView _log;
        private readonly List<string> _lines = [];
        private readonly NSButton _target;
        private NSWindow? _window;
        private NSWindow? _overlay;
        private NSObject? _monitor;

        public NSView View { get; }

        public Faults(SceneOptions options)
        {
            _options = options;

            var hang = Ui.Button("hang", "Hang");
            hang.Activated += (_, _) =>
            {
                Thread.Sleep(_options.HangMs);
                _status.StringValue = $"Hung for {_options.HangMs} ms";
            };

            var slow = new SlowButton(options.SlowMs) { Title = "Slow", BezelStyle = NSBezelStyle.Rounded }.Id("slow");
            slow.Activated += (_, _) => _status.StringValue = "Slow pressed";

            _target = Ui.Button("overlay-target", "Overlay target");
            _target.Activated += (_, _) => _status.StringValue = "Target pressed";

            var showOverlay = Ui.Button("show-overlay", "Show overlay");
            showOverlay.Activated += (_, _) => NSTimer.CreateScheduledTimer(_options.OverlayDelayMs / 1000.0, false, _ => ShowOverlay());

            var switchLayout = Ui.Button("switch-layout", "Switch layout");
            switchLayout.Activated += (_, _) => _status.StringValue = Layouts.Switch(_options.Layout);

            var input = Ui.TextField("input-target", "Input target", 300);

            _log = new NSTextView(new CGRect(0, 0, 380, 140)) { Editable = false, Selectable = true, VerticallyResizable = true }.Id("input-log", "Input log");
            _log.AutoresizingMask = NSViewResizingMask.WidthSizable;
            _log.Font = NSFont.UserFixedPitchFontOfSize(11)!;
            var logScroll = new NSScrollView { DocumentView = _log, HasVerticalScroller = true };
            logScroll.WidthAnchor.ConstraintEqualTo(380).Active = true;
            logScroll.HeightAnchor.ConstraintEqualTo(140).Active = true;

            var clear = Ui.Button("clear-log", "Clear log");
            clear.Activated += (_, _) => { _lines.Clear(); _log.Value = ""; };

            View = Ui.Column(hang, slow, _target, showOverlay, switchLayout, input, logScroll, clear, _status);
        }

        /// Logs every input event the window receives, before any control sees it.
        public void Attach(NSWindow window)
        {
            _window = window;
            const NSEventMask mask = NSEventMask.KeyDown | NSEventMask.KeyUp | NSEventMask.LeftMouseDown | NSEventMask.LeftMouseUp
                | NSEventMask.RightMouseDown | NSEventMask.RightMouseUp | NSEventMask.OtherMouseDown | NSEventMask.OtherMouseUp
                | NSEventMask.ScrollWheel;
            _monitor = NSEvent.AddLocalMonitorForEventsMatchingMask(mask, e =>
            {
                if (e.Window == _window) Record(e);
                return e;
            });
            window.WillClose += (_, _) => _overlay?.Close();
        }

        private void Record(NSEvent e)
        {
            switch (e.Type)
            {
                case NSEventType.KeyDown:
                    Log($"key-down kc:0x{e.KeyCode:X2}{Mods(e)}");
                    if (_options.KeyDelayMs > 0) Thread.Sleep(_options.KeyDelayMs); // a busy UI thread
                    var text = e.Characters ?? "";
                    // AppKit puts function keys (arrows, F1) in the private use area; they are not text.
                    if (text.Length > 0 && !text.Any(c => char.IsControl(c) || (c >= '' && c <= ''))) Log("text " + Escape(text));
                    break;
                case NSEventType.KeyUp:
                    Log($"key-up kc:0x{e.KeyCode:X2}{Mods(e)}");
                    break;
                case NSEventType.LeftMouseDown or NSEventType.RightMouseDown or NSEventType.OtherMouseDown:
                    Log($"mouse-down {Button(e)} {Point(e)}");
                    break;
                case NSEventType.LeftMouseUp or NSEventType.RightMouseUp or NSEventType.OtherMouseUp:
                    Log($"mouse-up {Button(e)} {Point(e)}");
                    break;
                case NSEventType.ScrollWheel:
                    Log(string.Create(CultureInfo.InvariantCulture, $"wheel {e.ScrollingDeltaX:0},{e.ScrollingDeltaY:0}"));
                    break;
            }
        }

        private static string Mods(NSEvent e)
        {
            var m = e.ModifierFlags;
            var parts = new List<string>();
            if (m.HasFlag(NSEventModifierMask.ControlKeyMask)) parts.Add("ctrl");
            if (m.HasFlag(NSEventModifierMask.ShiftKeyMask)) parts.Add("shift");
            if (m.HasFlag(NSEventModifierMask.AlternateKeyMask)) parts.Add("alt");
            if (m.HasFlag(NSEventModifierMask.CommandKeyMask)) parts.Add("meta");
            return parts.Count == 0 ? "" : " mods:" + string.Join("+", parts);
        }

        private static string Button(NSEvent e) => e.Type switch
        {
            NSEventType.LeftMouseDown or NSEventType.LeftMouseUp => "left",
            NSEventType.RightMouseDown or NSEventType.RightMouseUp => "right",
            _ => e.ButtonNumber == 2 ? "middle" : $"button{e.ButtonNumber}",
        };

        /// In points from the top left of the window's content, as WPF reports it.
        private string Point(NSEvent e)
        {
            var p = e.LocationInWindow;
            var height = _window?.ContentView?.Frame.Height ?? 0;
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round((double)p.X)},{Math.Round((double)(height - p.Y))}");
        }

        /// Control characters become \n, \t, \u0008 and so on, so that one event stays one line.
        public static string Escape(string text)
        {
            var sb = new StringBuilder();
            foreach (var c in text)
            {
                sb.Append(c switch
                {
                    '\n' => "\\n",
                    '\r' => "\\r",
                    '\t' => "\\t",
                    '\\' => "\\\\",
                    _ when char.IsControl(c) => $"\\u{(int)c:x4}",
                    _ => c.ToString(),
                });
            }
            return sb.ToString();
        }

        private void Log(string line)
        {
            _lines.Add(line);
            if (_lines.Count > MaxLogLines) _lines.RemoveAt(0);
            _log.Value = string.Join("\n", _lines);
            _log.ScrollRangeToVisible(new NSRange(_log.Value.Length, 0));
        }

        /// A borderless window at the floating level, exactly over the target, that does not take focus.
        private void ShowOverlay()
        {
            _overlay?.Close();
            var window = _target.Window ?? throw new InvalidOperationException("target is not shown");
            var frame = window.ConvertRectToScreen(_target.ConvertRectToView(_target.Bounds, null));
            var overlay = new NSWindow(frame, NSWindowStyle.Borderless, NSBackingStore.Buffered, false)
            {
                Title = "Pantomima Scene: overlay",
                Level = NSWindowLevel.Floating,
            };
            overlay.ReleaseWhenClosed(false);
            var close = new NSButton { Title = "Close overlay", BezelStyle = NSBezelStyle.Rounded }.Id("overlay-close");
            close.Activated += (_, _) => { overlay.Close(); _overlay = null; };
            overlay.ContentView = close;
            overlay.OrderFrontRegardless();
            _overlay = overlay;
            _status.StringValue = "Overlay shown";
        }
    }

    /// A button whose accessibility reads (title, frame) take the given time, like a provider in a busy
    /// or badly written app. The delay runs on the main thread, as it would there.
    public sealed class SlowButton : NSButton
    {
        private readonly int _delayMs;

        public SlowButton(int delayMs) => _delayMs = delayMs;

        public override string? AccessibilityTitle
        {
            get
            {
                Thread.Sleep(_delayMs);
                // The base property is empty: NSButton answers AXTitle from its cell, not from accessibilityTitle.
                var title = base.AccessibilityTitle;
                return string.IsNullOrEmpty(title) ? Title : title;
            }
            set => base.AccessibilityTitle = value;
        }

        public override CGRect AccessibilityFrame
        {
            get
            {
                Thread.Sleep(_delayMs);
                return base.AccessibilityFrame;
            }
        }
    }

    /// Switches the keyboard input source through Text Input Sources, as a user picking it in the menu bar would.
    public static class Layouts
    {
        // The Carbon umbrella re-exports HIToolbox; the build links frameworks named in DllImport, and HIToolbox is not linkable on its own.
        private const string HIToolbox = "/System/Library/Frameworks/Carbon.framework/Carbon";
        private const string CoreFoundationLib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

        private static readonly Dictionary<string, string> Short = new()
        {
            ["ru"] = "com.apple.keylayout.Russian",
            ["us"] = "com.apple.keylayout.US",
            ["fr"] = "com.apple.keylayout.French",
            ["de"] = "com.apple.keylayout.German",
        };

        public static string Switch(string layout)
        {
            var id = Short.GetValueOrDefault(layout, layout);
            var lib = Dlfcn.dlopen(HIToolbox, 0);
            var key = Dlfcn.GetIntPtr(lib, "kTISPropertyInputSourceID");
            if (key == IntPtr.Zero) return "Layout failed: no kTISPropertyInputSourceID";

            using var filter = NSDictionary.FromObjectAndKey(new NSString(id), Runtime.GetNSObject<NSString>(key)!);
            var list = TISCreateInputSourceList(filter.Handle, true);
            if (list == IntPtr.Zero) return $"Layout failed: {id} is not installed";
            try
            {
                if (CFArrayGetCount(list) == 0) return $"Layout failed: {id} is not installed";
                var source = CFArrayGetValueAtIndex(list, 0);
                var enabled = TISEnableInputSource(source);
                var selected = TISSelectInputSource(source);
                if (selected != 0) return $"Layout failed: TISSelectInputSource {selected}, TISEnableInputSource {enabled}";
            }
            finally
            {
                CFRelease(list);
            }

            var current = TISCopyCurrentKeyboardInputSource();
            try
            {
                var currentId = CFString.FromHandle(TISGetInputSourceProperty(current, key));
                return currentId == id ? $"Layout: {id}" : $"Layout failed: current input source is {currentId}";
            }
            finally
            {
                CFRelease(current);
            }
        }

        [DllImport(HIToolbox)]
        private static extern IntPtr TISCreateInputSourceList(IntPtr properties, [MarshalAs(UnmanagedType.I1)] bool includeAllInstalled);

        [DllImport(HIToolbox)]
        private static extern int TISEnableInputSource(IntPtr source);

        [DllImport(HIToolbox)]
        private static extern int TISSelectInputSource(IntPtr source);

        [DllImport(HIToolbox)]
        private static extern IntPtr TISCopyCurrentKeyboardInputSource();

        [DllImport(HIToolbox)]
        private static extern IntPtr TISGetInputSourceProperty(IntPtr source, IntPtr key);

        [DllImport(CoreFoundationLib)]
        private static extern nint CFArrayGetCount(IntPtr array);

        [DllImport(CoreFoundationLib)]
        private static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);

        [DllImport(CoreFoundationLib)]
        private static extern void CFRelease(IntPtr cf);
    }
}
