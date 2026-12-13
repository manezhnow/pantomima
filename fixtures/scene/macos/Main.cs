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
    public sealed record SceneOptions(string Screen, int HangMs, int SlowMs, int OverlayDelayMs, string Layout)
    {
        public static readonly string[] Screens = ["form", "rows", "faults", "effects", "list", "quirks"];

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
            NSApplication.SharedApplication.MainMenu = MainMenu(() => _window!.Title += " (marked)");
            NSView content;
            switch (options.Screen)
            {
                case "form":
                    content = Screens.Form();
                    break;
                case "rows":
                    content = Screens.Rows();
                    break;
                case "list":
                    content = Screens.List();
                    break;
                case "effects":
                    content = Screens.Effects();
                    break;
                case "quirks":
                    content = Screens.Quirks();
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

        /// The menus every AppKit app has: text views get Command+A, C, V, X and Z from the Edit menu's key
        /// equivalents, not from keyDown, so without them Mod+A selects nothing. The Marks menu has an item
        /// to execute from the menu bar (fact mac.menu.bar-on-app): Mark window adds " (marked)" to the title.
        private static NSMenu MainMenu(Action mark)
        {
            static NSMenuItem Item(string title, string action, string key) => new(title, new ObjCRuntime.Selector(action), key);
            var appMenu = new NSMenu("Pantomima Scene");
            appMenu.AddItem(Item("Quit Pantomima Scene", "terminate:", "q"));
            var edit = new NSMenu("Edit");
            edit.AddItem(Item("Undo", "undo:", "z"));
            edit.AddItem(Item("Redo", "redo:", "Z"));
            edit.AddItem(NSMenuItem.SeparatorItem);
            edit.AddItem(Item("Cut", "cut:", "x"));
            edit.AddItem(Item("Copy", "copy:", "c"));
            edit.AddItem(Item("Paste", "paste:", "v"));
            edit.AddItem(Item("Select All", "selectAll:", "a"));
            var marks = new NSMenu("Marks");
            marks.AddItem(new NSMenuItem("Mark window", (_, _) => mark()));
            var bar = new NSMenu();
            bar.AddItem(new NSMenuItem("Pantomima Scene") { Submenu = appMenu });
            bar.AddItem(new NSMenuItem("Edit") { Submenu = edit });
            bar.AddItem(new NSMenuItem("Marks") { Submenu = marks });
            return bar;
        }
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

        /// Screen "rows" of scene.json: a view-based NSTableView of 10 000 rows with one column and its
        /// header "Row". AppKit makes cell views only for visible rows, the AppKit form of virtualization.
        /// With the header its rows are rows (fact mac.role.listitem).
        public static NSView Rows()
        {
            var table = new NSTableView { UsesAlternatingRowBackgroundColors = true }.Id("rows", "Rows");
            table.AddColumn(new NSTableColumn("row") { Width = 240, Title = "Row" });
            return Table(table, RowCount, NSTextField.CreateLabel($"{RowCount} rows").Id("rows-status"));
        }

        public const int ListCount = 100;

        /// Screen "list" of scene.json: a table of one column without a header, the way AppKit apps draw
        /// a plain list; its rows are list items (fact mac.role.listitem).
        public static NSView List()
        {
            var table = new NSTableView { HeaderView = null }.Id("list", "List");
            table.AddColumn(new NSTableColumn("row") { Width = 240 });
            return Table(table, ListCount);
        }

        private static NSView Table(NSTableView table, int count, params NSView[] below)
        {
            table.DataSource = new RowsSource(count);
            table.Delegate = new RowsDelegate();
            var scroll = new NSScrollView { DocumentView = table, HasVerticalScroller = true };
            scroll.WidthAnchor.ConstraintEqualTo(260).Active = true;
            scroll.HeightAnchor.ConstraintEqualTo(400).Active = true;
            return Ui.Column([scroll, .. below]);
        }

        private sealed class RowsSource(int count) : NSTableViewDataSource
        {
            public override nint GetRowCount(NSTableView tableView) => count;
        }

        private sealed class RowsDelegate : NSTableViewDelegate
        {
            // No reuse identifier: it would become the AXIdentifier of every cell.
            public override NSView GetViewForItem(NSTableView tableView, NSTableColumn tableColumn, nint row) =>
                NSTextField.CreateLabel($"Row {row + 1:D5}");
        }

        /// Screen "effects" of scene.json: an AXList whose items take a write of AXSelected and select
        /// nothing, as the instance rows of cTrader take UIA Select (facts win.uia.invoke-silent-noop,
        /// mac.ax.no-action-items). A left click selects.
        public static NSView Effects()
        {
            var status = Ui.Status();
            var picker = new PickList().Id("picker", "Picker");
            var picks = new List<Pick>();
            foreach (var name in new[] { "Alpha", "Beta" })
            {
                var item = new Pick(name).Id("pick-" + name.ToLowerInvariant(), name);
                item.Clicked += () =>
                {
                    foreach (var p in picks) p.Picked = p == item;
                    status.StringValue = "Picked: " + name;
                };
                // A test hook: the item starts picked, as after a click (AXSelected must say so).
                if (Environment.GetEnvironmentVariable("PANTOMIMA_SCENE_PICKED") == name) item.Picked = true;
                picks.Add(item);
                picker.AddArrangedSubview(item);
            }
            return Ui.Column(picker, status);
        }
        /// Screen "quirks" of scene.json (AppKit only): buttons whose AXPress opens a sheet or a modal
        /// (fact mac.ax.press-unknown-outcome), a button whose AXPress does nothing (mac.ax.press-silent-noop),
        /// a field whose change handler a write of AXValue does not reach (mac.ax.value-fill), two buttons with
        /// one AXIdentifier (mac.ax.identifier-not-unique) and a table whose rows change every 20 ms
        /// (mac.ax.nodes-vanish).
        public static NSView Quirks()
        {
            var status = Ui.Status();

            var sheet = Ui.Button("open-sheet", "Open sheet");
            sheet.Activated += (_, _) =>
            {
                var alert = new NSAlert { MessageText = "Sheet" };
                alert.AddButton("OK");
                status.StringValue = "Sheet open";
                alert.BeginSheetForResponse(sheet.Window!, _ => status.StringValue = "Sheet closed");
            };

            var modal = Ui.Button("open-modal", "Open modal");
            modal.Activated += (_, _) =>
            {
                var alert = new NSAlert { MessageText = "Modal" };
                alert.AddButton("OK");
                status.StringValue = "Modal open";
                alert.RunModal();
                status.StringValue = "Modal closed";
            };

            var silent = new SilentButton("Silent").Id("silent");
            silent.Clicked += () => status.StringValue = "Silent clicked";

            var filter = Ui.TextField("filter", "Filter", 200);
            filter.Changed += (_, _) => status.StringValue = "Filter: " + filter.StringValue;

            var twinA = Ui.Button("twin", "Twin A");
            twinA.Activated += (_, _) => status.StringValue = "Twin A";
            var twinB = Ui.Button("twin", "Twin B");
            twinB.Activated += (_, _) => status.StringValue = "Twin B";

            // Fact mac.menu.layer-101: a pop-up menu is a window of layer 101 and an AXMenu of the app, not of
            // the window. It opens after the press returns: PopUpMenu tracks the menu until it closes.
            var menu = new NSMenu("Marks") { AutoEnablesItems = false };
            foreach (var mark in new[] { "Mark A", "Mark B" })
                menu.AddItem(new NSMenuItem(mark, (_, _) => status.StringValue = "Menu: " + mark));
            var openMenu = Ui.Button("open-menu", "Open menu");
            openMenu.Activated += (_, _) =>
            {
                status.StringValue = "Menu open";
                openMenu.BeginInvokeOnMainThread(() => menu.PopUpMenu(null, new CGPoint(0, openMenu.Bounds.Height + 4), openMenu));
            };

            var churn = new NSTableView().Id("churn", "Churn");
            churn.AddColumn(new NSTableColumn("item") { Width = 200, Title = "Item" });
            var source = new ChurnSource();
            churn.DataSource = source;
            churn.Delegate = new ChurnDelegate(source);
            var scroll = new NSScrollView { DocumentView = churn, HasVerticalScroller = true };
            scroll.WidthAnchor.ConstraintEqualTo(220).Active = true;
            scroll.HeightAnchor.ConstraintEqualTo(160).Active = true;
            NSTimer.CreateRepeatingScheduledTimer(0.02, _ =>
            {
                source.Shift();
                churn.ReloadData();
            });

            return Ui.Column(sheet, modal, silent, filter, twinA, twinB, openMenu, scroll, status);
        }

        /// Items that move on: every tick drops the first and adds one at the end.
        private sealed class ChurnSource : NSTableViewDataSource
        {
            private int _first = 1;

            public string this[nint row] => $"Item {_first + row}";

            public void Shift() => _first++;

            public override nint GetRowCount(NSTableView tableView) => 30;
        }

        private sealed class ChurnDelegate(ChurnSource source) : NSTableViewDelegate
        {
            public override NSView GetViewForItem(NSTableView tableView, NSTableColumn tableColumn, nint row) =>
                NSTextField.CreateLabel(source[row]);
        }
    }

    /// A button in AX (AXButton with AXPress) whose AXPress answers success and does nothing, the fault of
    /// fact mac.ax.press-silent-noop. A click works.
    public sealed class SilentButton : NSView
    {
        public event Action? Clicked;

        public SilentButton(string title)
        {
            var label = NSTextField.CreateLabel(title);
            label.AccessibilityElement = false;
            label.TranslatesAutoresizingMaskIntoConstraints = false;
            AddSubview(label);
            label.LeadingAnchor.ConstraintEqualTo(LeadingAnchor, 8).Active = true;
            label.CenterYAnchor.ConstraintEqualTo(CenterYAnchor).Active = true;
            WidthAnchor.ConstraintEqualTo(120).Active = true;
            HeightAnchor.ConstraintEqualTo(26).Active = true;
            AccessibilityElement = true;
            AccessibilityRole = "AXButton";
            AccessibilityLabel = title;
        }

        public override NSObject[]? AccessibilityChildren
        {
            get => [];
            set { }
        }

        /// Success without effect: the fault this button injects.
        public override bool AccessibilityPerformPress() => true;

        public override bool IsAccessibilitySelectorAllowed(Selector selector) => true;

        public override NSView? HitTest(CGPoint point) => Frame.Contains(point) ? this : null;

        public override bool AcceptsFirstMouse(NSEvent? theEvent) => true;

        public override void MouseDown(NSEvent theEvent) => Clicked?.Invoke();
    }

    /// The list of the effects screen: an AXList whose children are its items.
    public sealed class PickList : NSStackView
    {
        public PickList()
        {
            Orientation = NSUserInterfaceLayoutOrientation.Vertical;
            Alignment = NSLayoutAttribute.Leading;
            Spacing = 4;
            AccessibilityElement = true;
            AccessibilityRole = "AXList";
        }
    }

    /// An item of the effects screen. AX sees an AXGroup named by its label, with a settable AXSelected
    /// that ignores the write; a click selects it.
    public sealed class Pick : NSView
    {
        private bool _picked;

        public event Action? Clicked;

        public Pick(string text)
        {
            WantsLayer = true;
            var label = NSTextField.CreateLabel(text);
            label.AccessibilityElement = false;
            label.TranslatesAutoresizingMaskIntoConstraints = false;
            AddSubview(label);
            label.LeadingAnchor.ConstraintEqualTo(LeadingAnchor, 8).Active = true;
            label.CenterYAnchor.ConstraintEqualTo(CenterYAnchor).Active = true;
            WidthAnchor.ConstraintEqualTo(200).Active = true;
            HeightAnchor.ConstraintEqualTo(26).Active = true;
            AccessibilityElement = true;
            AccessibilityRole = "AXGroup";
            Paint();
        }

        public bool Picked
        {
            get => _picked;
            set
            {
                _picked = value;
                Paint();
            }
        }

        private void Paint() => Layer!.BackgroundColor = (_picked ? NSColor.SelectedContentBackground : NSColor.ControlBackground).CGColor;

        /// The text inside is the item's name, not an element of its own.
        public override NSObject[]? AccessibilityChildren
        {
            get => [];
            set { }
        }

        /// Success without effect: the fault this screen injects.
        public override bool AccessibilitySelected
        {
            get => _picked;
            set { }
        }

        public override bool IsAccessibilitySelectorAllowed(Selector selector) => true;

        // The label must not take the click.
        public override NSView? HitTest(CGPoint point) => Frame.Contains(point) ? this : null;

        // A click on an inactive window selects at once, as on Windows.
        public override bool AcceptsFirstMouse(NSEvent? theEvent) => true;

        public override void MouseDown(NSEvent theEvent) => Clicked?.Invoke();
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
