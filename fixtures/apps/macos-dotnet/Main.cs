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
            cancel.Enabled = false;

            // Publish turns on a moment after launch, to test auto-waiting.
            var publish = Button("Publish");
            publish.Enabled = false;
            NSTimer.CreateScheduledTimer(0.8, false, _ => publish.Enabled = true);

            var wrap = new NSButton { Title = "Word wrap" };
            wrap.SetButtonType(NSButtonType.Switch);

            var stack = NSStackView.FromViews([editor, save, cancel, publish, wrap, status]);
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
}
