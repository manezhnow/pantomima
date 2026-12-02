// A small AppKit app for testing the macOS Accessibility backend.
// Mirrors the GTK and WinForms test apps. Run: swift fixtures/apps/appkit_test_app.swift
import AppKit

/// A view with only a click handler and no accessibility action, like many custom
/// controls: clicking it needs pointer input.
final class Tile: NSView {
    let onClick: () -> Void

    init(label: String, onClick: @escaping () -> Void) {
        self.onClick = onClick
        super.init(frame: NSRect(x: 0, y: 0, width: 120, height: 30))
        wantsLayer = true
        layer?.backgroundColor = NSColor.systemBlue.cgColor
        setAccessibilityElement(true)
        setAccessibilityRole(.group)
        setAccessibilityLabel(label)
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    override var intrinsicContentSize: NSSize { NSSize(width: 120, height: 30) }

    override func mouseDown(with event: NSEvent) { onClick() }
}

final class Delegate: NSObject, NSApplicationDelegate {
    var window: NSWindow!
    let editor = NSTextField(string: "")
    let status = NSTextField(labelWithString: "Ready")

    func applicationDidFinishLaunching(_ notification: Notification) {
        window = NSWindow(
            contentRect: NSRect(x: 200, y: 200, width: 400, height: 420),
            styleMask: [.titled, .closable],
            backing: .buffered,
            defer: false)
        window.title = "Pantomima Test App"

        editor.setAccessibilityLabel("Text editor")
        editor.setAccessibilityIdentifier("editor")
        status.setAccessibilityIdentifier("status")
        editor.target = self
        editor.action = #selector(entered(_:))

        let save = NSButton(title: "Save", target: self, action: #selector(save(_:)))
        save.setAccessibilityIdentifier("save")
        let cancel = NSButton(title: "Cancel", target: nil, action: nil)
        cancel.isEnabled = false
        let publish = NSButton(title: "Publish", target: nil, action: nil)
        publish.isEnabled = false
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.8) { publish.isEnabled = true }
        let wrap = NSButton(checkboxWithTitle: "Word wrap", target: nil, action: nil)

        let status = self.status
        let tile = Tile(label: "Color tile") { status.stringValue = "Tile clicked" }

        // The same, but covered by a button: a pointer click would hit the button instead.
        let covered = NSView(frame: NSRect(x: 0, y: 0, width: 120, height: 30))
        covered.translatesAutoresizingMaskIntoConstraints = false
        covered.widthAnchor.constraint(equalToConstant: 120).isActive = true
        covered.heightAnchor.constraint(equalToConstant: 30).isActive = true
        let hiddenTile = Tile(label: "Hidden tile") { status.stringValue = "Hidden tile clicked" }
        let cover = NSButton(title: "Cover", target: nil, action: nil)
        for view in [hiddenTile, cover] {
            view.frame = covered.bounds
            view.autoresizingMask = [.width, .height]
            covered.addSubview(view)  // Later subviews draw on top.
        }

        let stack = NSStackView(views: [editor, save, cancel, publish, wrap, tile, covered, status])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.edgeInsets = NSEdgeInsets(top: 16, left: 16, bottom: 16, right: 16)
        window.contentView = stack
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    @objc func entered(_ sender: Any?) {
        status.stringValue = "Entered: " + editor.stringValue
    }

    @objc func save(_ sender: Any?) {
        status.stringValue = "Saved: " + editor.stringValue
    }
}

let app = NSApplication.shared
app.setActivationPolicy(.regular)
let delegate = Delegate()
app.delegate = delegate
app.run()
