using AppKit;
using CoreGraphics;
using Foundation;

NSApplication.Init();
var app = NSApplication.SharedApplication;
app.ActivationPolicy = NSApplicationActivationPolicy.Regular;
app.Delegate = new PantomimaMacTestApp.AppDelegate();
app.Run();

namespace PantomimaMacTestApp
{
    public sealed class AppDelegate : NSApplicationDelegate
    {
        private NSWindow? _window;
        private NSWindow? _catalogWindow;
        public const int CatalogCount = 1500;

        // Bake-off addition: a second window with a 1500-row table, the AppKit twin of the WPF Catalog tab.
        private static NSWindow CatalogWindow()
        {
            var w = new NSWindow(new CGRect(640, 200, 300, 400), NSWindowStyle.Titled, NSBackingStore.Buffered, false)
            {
                Title = "Catalog",
            };
            var table = new NSTableView { Identifier = "catalog", HeaderView = null };
            table.AddColumn(new NSTableColumn("part") { Width = 260 });
            table.DataSource = new CatalogSource();
            table.Delegate = new CatalogDelegate();
            var scroll = new NSScrollView { DocumentView = table, HasVerticalScroller = true };
            w.ContentView = scroll;
            return w;
        }

        public override void DidFinishLaunching(NSNotification notification)
        {
            _window = new NSWindow(
                new CGRect(200, 200, 400, 320),
                NSWindowStyle.Titled | NSWindowStyle.Closable,
                NSBackingStore.Buffered,
                false)
            {
                Title = "Pantomima Test App",
            };

            // Identifier (NSUserInterfaceItemIdentification) becomes AXIdentifier, which Pantomima finds with GetByTestId.
            var editor = new NSTextField { StringValue = "" };
            editor.AccessibilityLabel = "Text editor";
            editor.Identifier = "editor";
            editor.WidthAnchor.ConstraintEqualTo(300).Active = true;

            var status = NSTextField.CreateLabel("Ready");
            status.Identifier = "status";

            var save = Button("Save");
            save.Identifier = "save";
            save.Activated += (_, _) => status.StringValue = "Saved: " + editor.StringValue;

            var cancel = Button("Cancel");
            cancel.Identifier = "cancel";
            cancel.Enabled = false;

            // Publish turns on a moment after launch, to test auto-waiting.
            var publish = Button("Publish");
            publish.Identifier = "publish";
            publish.Enabled = false;
            publish.Activated += (_, _) => status.StringValue = "Published";
            NSTimer.CreateScheduledTimer(0.8, false, _ => publish.Enabled = true);

            var wrap = new NSButton { Title = "Word wrap" };
            wrap.SetButtonType(NSButtonType.Switch);
            wrap.Identifier = "wrap";

            // Bake-off: the Catalog window opens and closes on demand, like the WPF Catalog tab, so
            // ordinary reads do not crawl 1500 rows.
            var catalog = Button("Catalog");
            catalog.Identifier = "catalog-toggle";
            catalog.Activated += (_, _) =>
            {
                _catalogWindow ??= CatalogWindow();
                if (_catalogWindow.IsVisible) _catalogWindow.OrderOut(null);
                else _catalogWindow.OrderFront(null);
            };

            var stack = NSStackView.FromViews([editor, save, cancel, publish, wrap, catalog, status]);
            stack.Orientation = NSUserInterfaceLayoutOrientation.Vertical;
            stack.Alignment = NSLayoutAttribute.Leading;
            stack.EdgeInsets = new NSEdgeInsets(16, 16, 16, 16);
            _window.ContentView = stack;
            _window.MakeKeyAndOrderFront(null);
            NSApplication.SharedApplication.ActivateIgnoringOtherApps(true);
        }

        public override bool ApplicationShouldTerminateAfterLastWindowClosed(NSApplication sender) => true;

        private static NSButton Button(string title) => new() { Title = title, BezelStyle = NSBezelStyle.Rounded };
    }

    public sealed class CatalogSource : NSTableViewDataSource
    {
        public override nint GetRowCount(NSTableView tableView) => AppDelegate.CatalogCount;
    }

    public sealed class CatalogDelegate : NSTableViewDelegate
    {
        public override NSView GetViewForItem(NSTableView tableView, NSTableColumn tableColumn, nint row)
        {
            var label = NSTextField.CreateLabel($"Part {row + 1:D4}");
            return label;
        }
    }
}
