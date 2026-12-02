// A small AppKit app for testing the macOS Accessibility backend.
// Mirrors the GTK and WinForms test apps. Run: swift fixtures/apps/appkit_test_app.swift
import AppKit

final class Delegate: NSObject, NSApplicationDelegate {
    var window: NSWindow!
    let editor = NSTextField(string: "")
    let status = NSTextField(labelWithString: "Ready")

    func applicationDidFinishLaunching(_ notification: Notification) {
        window = NSWindow(
            contentRect: NSRect(x: 200, y: 200, width: 400, height: 320),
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

        let stack = NSStackView(views: [editor, save, cancel, publish, wrap, status])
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
