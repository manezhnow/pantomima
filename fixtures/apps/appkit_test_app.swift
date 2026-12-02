// A small AppKit app for testing the macOS Accessibility backend.
// Mirrors the GTK and WinForms test apps. Run: swift fixtures/apps/appkit_test_app.swift
import AppKit

final class Delegate: NSObject, NSApplicationDelegate, NSTableViewDataSource, NSTableViewDelegate,
    NSTabViewDelegate
{
    var window: NSWindow!
    let editor = NSTextField(string: "")
    let status = NSTextField(labelWithString: "Ready")
    let fruits = ["Apple", "Banana", "Cherry"]
    let fruitTable = NSTableView()
    let size = NSPopUpButton(frame: .zero, pullsDown: false)
    let slider = NSSlider(value: 20, minValue: 0, maxValue: 100, target: nil, action: nil)

    func applicationDidFinishLaunching(_ notification: Notification) {
        window = NSWindow(
            contentRect: NSRect(x: 200, y: 100, width: 480, height: 640),
            styleMask: [.titled, .closable],
            backing: .buffered,
            defer: false)
        window.title = "Pantomima Test App"

        editor.setAccessibilityLabel("Text editor")
        editor.setAccessibilityIdentifier("editor")
        status.setAccessibilityIdentifier("status")

        let save = NSButton(title: "Save", target: self, action: #selector(save(_:)))
        save.setAccessibilityIdentifier("save")
        let cancel = NSButton(title: "Cancel", target: nil, action: nil)
        cancel.isEnabled = false
        let publish = NSButton(title: "Publish", target: nil, action: nil)
        publish.isEnabled = false
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.8) { publish.isEnabled = true }
        let wrap = NSButton(checkboxWithTitle: "Word wrap", target: nil, action: nil)

        // Richer widgets, after the status label: a menu, a list, a pop-up button, tabs and a
        // slider. Each reports what happened in the status label.
        // AppKit has no in-window menu bar, so the menu is a pull-down button.
        let edit = NSPopUpButton(frame: .zero, pullsDown: true)
        edit.setAccessibilityIdentifier("edit")
        edit.addItem(withTitle: "Edit")
        for title in ["Copy", "Paste"] {
            let item = NSMenuItem(title: title, action: #selector(menuItem(_:)), keyEquivalent: "")
            item.target = self
            edit.menu?.addItem(item)
        }

        let column = NSTableColumn(identifier: NSUserInterfaceItemIdentifier("fruit"))
        column.width = 200
        fruitTable.addTableColumn(column)
        fruitTable.headerView = nil
        fruitTable.dataSource = self
        fruitTable.delegate = self
        fruitTable.setAccessibilityLabel("Fruits")
        fruitTable.setAccessibilityIdentifier("fruits")
        let scroll = NSScrollView()
        scroll.documentView = fruitTable
        scroll.translatesAutoresizingMaskIntoConstraints = false
        scroll.widthAnchor.constraint(equalToConstant: 220).isActive = true
        scroll.heightAnchor.constraint(equalToConstant: 80).isActive = true

        size.addItems(withTitles: ["Small", "Medium", "Large"])
        size.setAccessibilityLabel("Size")
        size.setAccessibilityIdentifier("size")
        size.target = self
        size.action = #selector(sizeChanged(_:))

        let tabs = NSTabView()
        tabs.setAccessibilityLabel("Sections")
        tabs.setAccessibilityIdentifier("sections")
        for title in ["General", "Advanced"] {
            let item = NSTabViewItem(identifier: title)
            item.label = title
            item.view = NSTextField(labelWithString: title + " settings")
            tabs.addTabViewItem(item)
        }
        tabs.delegate = self
        tabs.translatesAutoresizingMaskIntoConstraints = false
        tabs.widthAnchor.constraint(equalToConstant: 300).isActive = true
        tabs.heightAnchor.constraint(equalToConstant: 90).isActive = true

        slider.setAccessibilityLabel("Volume")
        slider.setAccessibilityIdentifier("volume")
        slider.target = self
        slider.action = #selector(volumeChanged(_:))

        let stack = NSStackView(views: [
            editor, save, cancel, publish, wrap, status, edit, scroll, size, tabs, slider,
        ])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.edgeInsets = NSEdgeInsets(top: 16, left: 16, bottom: 16, right: 16)
        window.contentView = stack
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    @objc func save(_ sender: Any?) {
        status.stringValue = "Saved: " + editor.stringValue
    }

    @objc func menuItem(_ sender: NSMenuItem) {
        status.stringValue = "Menu: " + sender.title
    }

    @objc func sizeChanged(_ sender: NSPopUpButton) {
        status.stringValue = "Size: " + (sender.titleOfSelectedItem ?? "")
    }

    @objc func volumeChanged(_ sender: NSSlider) {
        status.stringValue = "Volume: \(sender.integerValue)"
    }

    func numberOfRows(in tableView: NSTableView) -> Int { fruits.count }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        NSTextField(labelWithString: fruits[row])
    }

    /// Rows carry their fruit as their accessibility label, so they can be found by name.
    func tableView(_ tableView: NSTableView, rowViewForRow row: Int) -> NSTableRowView? {
        let view = NSTableRowView()
        view.setAccessibilityLabel(fruits[row])
        return view
    }

    func tableViewSelectionDidChange(_ notification: Notification) {
        let row = fruitTable.selectedRow
        if row >= 0 { status.stringValue = "Fruit: " + fruits[row] }
    }

    func tabView(_ tabView: NSTabView, didSelect tabViewItem: NSTabViewItem?) {
        // Adding the first tab selects it; only report changes once the window is up.
        if window.isVisible { status.stringValue = "Tab: " + (tabViewItem?.label ?? "") }
    }
}

let app = NSApplication.shared
app.setActivationPolicy(.regular)
let delegate = Delegate()
app.delegate = delegate
app.run()
