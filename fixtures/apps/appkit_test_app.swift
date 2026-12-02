// A small AppKit app for testing the macOS Accessibility backend.
// Mirrors the GTK and WinForms test apps. Run: swift fixtures/apps/appkit_test_app.swift
import AppKit

/// A view with only a click handler and no accessibility action, like many custom
/// controls: clicking it needs pointer input.
class Tile: NSView {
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

/// Reports pointer gestures: hover, right and double click, and the wheel.
final class PointerPad: Tile {
    let report: (String) -> Void
    var scrolled = 0

    init(report: @escaping (String) -> Void) {
        self.report = report
        super.init(label: "Pointer pad") {}
        addTrackingArea(NSTrackingArea(
            rect: .zero, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: self, userInfo: nil))
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    override func mouseEntered(with event: NSEvent) { report("Hovered") }
    override func mouseExited(with event: NSEvent) { report("Not hovered") }
    override func rightMouseDown(with event: NSEvent) { report("Right clicked") }
    override func mouseDown(with event: NSEvent) {
        if event.clickCount == 2 { report("Double clicked") }
    }
    override func scrollWheel(with event: NSEvent) {
        // One event per notch. Count the way the wheel turned (positive is up), undoing
        // "natural scrolling", which flips the delta the app sees.
        var delta = event.scrollingDeltaY != 0 ? event.scrollingDeltaY : event.deltaY
        if event.isDirectionInvertedFromDevice { delta = -delta }
        if delta != 0 {
            scrolled += delta < 0 ? 1 : -1
            report("Scrolled \(scrolled)")
        }
    }
}

/// Drag it onto `target`: AppKit sends the release to the view that got the press, so
/// the source checks where it happened.
final class DragSource: Tile {
    weak var target: NSView?
    let onDrop: () -> Void

    init(onDrop: @escaping () -> Void) {
        self.onDrop = onDrop
        super.init(label: "Drag source") {}
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    override func mouseDown(with event: NSEvent) {}
    override func mouseDragged(with event: NSEvent) {}
    override func mouseUp(with event: NSEvent) {
        guard let target = target else { return }
        if target.bounds.contains(target.convert(event.locationInWindow, from: nil)) { onDrop() }
    }
}

final class Delegate: NSObject, NSApplicationDelegate {
    var window: NSWindow!
    let editor = NSTextField(string: "")
    let status = NSTextField(labelWithString: "Ready")

    func applicationDidFinishLaunching(_ notification: Notification) {
        window = NSWindow(
            contentRect: NSRect(x: 200, y: 200, width: 400, height: 560),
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

        // Pointer gestures report on their own label, so a cursor left over the pad by an
        // earlier test cannot change the status.
        let gestures = NSTextField(labelWithString: "Not hovered")
        let pad = PointerPad { gestures.stringValue = $0 }
        let dragSource = DragSource { gestures.stringValue = "Dropped on target" }
        let dropTarget = Tile(label: "Drop target") {}
        dragSource.target = dropTarget
        let dragRow = NSStackView(views: [dragSource, dropTarget])
        dragRow.spacing = 40

        let stack = NSStackView(views: [
            editor, save, cancel, publish, wrap, tile, covered, pad, dragRow, gestures, status,
        ])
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
