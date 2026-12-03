// A small AppKit app for experiments (see experiments/README.md). Each button counts its presses
// in the "presses" label, so a test can tell one press from two.
import AppKit

final class Delegate: NSObject, NSApplicationDelegate {
    let window = NSWindow(contentRect: NSRect(x: 200, y: 200, width: 420, height: 260),
                          styleMask: [.titled, .closable], backing: .buffered, defer: false)
    let presses = NSTextField(labelWithString: "Presses: 0")
    let status = NSTextField(labelWithString: "Ready")
    var count = 0

    func applicationDidFinishLaunching(_ notification: Notification) {
        window.title = "Pantomima Experiments"
        presses.setAccessibilityIdentifier("presses")
        status.setAccessibilityIdentifier("status")
        let buttons = [
            NSButton(title: "Open alert", target: self, action: #selector(alert(_:))),
            NSButton(title: "Open sheet", target: self, action: #selector(sheet(_:))),
            NSButton(title: "Open menu", target: self, action: #selector(menu(_:))),
            NSButton(title: "Open window", target: self, action: #selector(newWindow(_:))),
            NSButton(title: "Hang", target: self, action: #selector(hang(_:))),
        ]
        let stack = NSStackView(views: buttons + [presses, status])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.frame = NSRect(x: 20, y: 20, width: 380, height: 220)
        window.contentView!.addSubview(stack)
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    func pressed() { count += 1; presses.stringValue = "Presses: \(count)" }

    @objc func alert(_ sender: Any?) {
        pressed()
        let a = NSAlert(); a.messageText = "Experiment alert"; a.addButton(withTitle: "OK")
        a.runModal()
        status.stringValue = "Alert closed"
    }

    @objc func sheet(_ sender: Any?) {
        pressed()
        let a = NSAlert(); a.messageText = "Experiment sheet"; a.addButton(withTitle: "OK")
        a.beginSheetModal(for: window) { _ in self.status.stringValue = "Sheet closed" }
    }

    @objc func menu(_ sender: NSButton) {
        pressed()
        let m = NSMenu(title: "Experiment menu")
        m.addItem(withTitle: "First", action: nil, keyEquivalent: "")
        m.addItem(withTitle: "Second", action: nil, keyEquivalent: "")
        m.popUp(positioning: nil, at: NSPoint(x: 0, y: sender.bounds.height), in: sender)
        status.stringValue = "Menu closed"
    }

    @objc func newWindow(_ sender: Any?) {
        pressed()
        let w = NSWindow(contentRect: NSRect(x: 260, y: 160, width: 300, height: 120),
                         styleMask: [.titled, .closable], backing: .buffered, defer: false)
        w.title = "Experiment window \(count)"
        w.isReleasedWhenClosed = false
        w.makeKeyAndOrderFront(nil)
    }

    // Blocks the main thread (so Accessibility calls time out) for 5 s, starting 300 ms after
    // the press so the press itself returns.
    @objc func hang(_ sender: Any?) {
        pressed()
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) {
            self.status.stringValue = "Hanging"
            Thread.sleep(forTimeInterval: 5)
            self.status.stringValue = "Recovered"
        }
    }
}

let app = NSApplication.shared
let delegate = Delegate()
app.delegate = delegate
app.setActivationPolicy(.regular)
app.run()
