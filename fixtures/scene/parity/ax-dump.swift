// ax-dump --app <binary> --screen <id> --out <file.json> [--probe]
// Starts a scene implementation on one screen, records every element with a test id (AXIdentifier) and,
// with --probe on the faults screen, checks that each fault really happens. check.py compares the file with scene.json.
// Not Pantomima code: just enough of the Accessibility API to compare a scene with scene.json.
// Build: swiftc -O fixtures/scene/parity/ax-dump.swift -o ax-dump
import ApplicationServices
import Cocoa

let hangMs = 3000
let slowMs = 1500

struct Options {
    var app = ""
    var screen = "form"
    var out = ""
    var probe = false
}

func parse() -> Options {
    var o = Options()
    var it = CommandLine.arguments.dropFirst().makeIterator()
    while let a = it.next() {
        switch a {
        case "--app": o.app = it.next() ?? ""
        case "--screen": o.screen = it.next() ?? ""
        case "--out": o.out = it.next() ?? ""
        case "--probe": o.probe = true
        default:
            FileHandle.standardError.write("unknown argument \(a)\n".data(using: .utf8)!)
            exit(2)
        }
    }
    if o.app.isEmpty || o.out.isEmpty {
        FileHandle.standardError.write("--app and --out are required\n".data(using: .utf8)!)
        exit(2)
    }
    return o
}

struct Failure: Error, CustomStringConvertible { let description: String }

func now() -> Double { Date().timeIntervalSince1970 * 1000 }

/// One read. An app that is busy (the slow button keeps the main thread for --slow-ms per read) can
/// answer kAXErrorCannotComplete; that is retried twice, the way an AX client would.
func attr(_ e: AXUIElement, _ name: String) -> AnyObject? {
    for _ in 0..<3 {
        var v: AnyObject?
        let err = AXUIElementCopyAttributeValue(e, name as CFString, &v)
        if err == .success { return v }
        if err != .cannotComplete { return nil }
    }
    return nil
}

func string(_ e: AXUIElement, _ name: String) -> String? {
    switch attr(e, name) {
    case let s as String: return s
    case let n as NSNumber: return n.stringValue
    default: return nil
    }
}

func json(_ s: String?) -> Any { s.map { $0 as Any } ?? NSNull() }

func children(_ e: AXUIElement) -> [AXUIElement] { attr(e, "AXChildren") as? [AXUIElement] ?? [] }

func frame(_ e: AXUIElement) -> CGRect? {
    guard let p = attr(e, "AXPosition"), let s = attr(e, "AXSize") else { return nil }
    var point = CGPoint.zero
    var size = CGSize.zero
    guard AXValueGetValue(p as! AXValue, .cgPoint, &point), AXValueGetValue(s as! AXValue, .cgSize, &size) else { return nil }
    return CGRect(origin: point, size: size)
}

func press(_ e: AXUIElement) throws {
    let err = AXUIElementPerformAction(e, "AXPress" as CFString)
    if err != .success { throw Failure(description: "AXPress failed: \(err.rawValue)") }
}

func windows(_ app: AXUIElement) -> [AXUIElement] { attr(app, "AXWindows") as? [AXUIElement] ?? [] }

func waitForWindow(_ app: AXUIElement, _ title: String, timeoutMs: Double) -> AXUIElement? {
    let start = now()
    repeat {
        if let w = windows(app).first(where: { string($0, "AXTitle") == title }) { return w }
        if timeoutMs > 0 { usleep(200_000) }
    } while now() - start < timeoutMs
    return nil
}

/// Every element with a test id, depth first. Tables are not entered: their rows are read through AXRows.
/// The visit gets the element's parent too: a list item's role comes from it (fact mac.role.listitem).
func walk(_ e: AXUIElement, parent: AXUIElement? = nil, depth: Int = 0, visit: (AXUIElement, AXUIElement?) -> Void) {
    if let id = string(e, "AXIdentifier"), !id.isEmpty { visit(e, parent) }
    let role = string(e, "AXRole") ?? ""
    if depth > 40 || role == "AXTable" || role == "AXOutline" { return }
    for c in children(e) { walk(c, parent: e, depth: depth + 1, visit: visit) }
}

func find(_ root: AXUIElement, _ testId: String) throws -> AXUIElement {
    var found: AXUIElement?
    walk(root) { e, _ in if found == nil && string(e, "AXIdentifier") == testId { found = e } }
    guard let f = found else { throw Failure(description: "no element with test id \(testId)") }
    return f
}

/// The text of a row: the first static text (or text field) value under it.
func rowText(_ row: AXUIElement, depth: Int = 0) -> String? {
    let role = string(row, "AXRole")
    if depth > 0 && (role == "AXStaticText" || role == "AXTextField"), let v = string(row, "AXValue") { return v }
    if depth > 3 { return nil }
    for c in children(row) { if let t = rowText(c, depth: depth + 1) { return t } }
    return nil
}

func row(_ table: AXUIElement, _ index: Int) -> AXUIElement? {
    var values: CFArray?
    guard AXUIElementCopyAttributeValues(table, "AXRows" as CFString, index, 1, &values) == .success,
          let rows = values as? [AXUIElement], let r = rows.first else { return nil }
    return r
}

/// Row count from AXRows, and the text of the first and last rows. An off-screen row of a view-based
/// table has no cell view, so the last row is scrolled into view first, as a test would.
func table(_ t: AXUIElement) -> [String: Any] {
    var result: [String: Any] = [:]
    var count: CFIndex = 0
    guard AXUIElementGetAttributeValueCount(t, "AXRows" as CFString, &count) == .success else {
        result["error"] = "no AXRows"
        return result
    }
    result["count"] = count
    // One column and no header make the rows list items (fact mac.role.listitem).
    result["header"] = attr(t, "AXHeader") != nil
    result["columns"] = (attr(t, "AXColumns") as? [AXUIElement])?.count ?? 0
    if let first = row(t, 0) {
        result["firstCell"] = json(rowText(first))
        result["rowRole"] = json(string(first, "AXRole"))
        result["rowSubrole"] = json(string(first, "AXSubrole"))
    }
    if count > 0, var last = row(t, count - 1) {
        if rowText(last) == nil {
            AXUIElementPerformAction(last, "AXScrollToVisible" as CFString)
            usleep(500_000)
            last = row(t, count - 1) ?? last
        }
        result["lastCell"] = json(rowText(last))
    }
    return result
}

func elements(_ window: AXUIElement) -> [[String: Any]] {
    var out: [[String: Any]] = []
    walk(window) { e, parent in
        var item: [String: Any] = [
            "testid": string(e, "AXIdentifier") ?? "",
            "role": json(string(e, "AXRole")),
            "subrole": json(string(e, "AXSubrole")),
            "title": json(string(e, "AXTitle")),
            "description": json(string(e, "AXDescription")),
            "value": json(string(e, "AXValue")),
            "enabled": (attr(e, "AXEnabled") as? Bool).map { $0 as Any } ?? NSNull(),
            "parentRole": json(parent.flatMap { string($0, "AXRole") }),
        ]
        item["native"] = [item["role"], item["subrole"]].compactMap { $0 as? String }.joined(separator: "/")
        if string(e, "AXRole") == "AXTable" || string(e, "AXRole") == "AXOutline" { item["table"] = table(e) }
        out.append(item)
    }
    return out
}

// MARK: probes

func waitForValue(_ e: AXUIElement, _ name: String, timeoutMs: Double, _ done: (String) -> Bool) -> String {
    let start = now()
    var v = string(e, name) ?? ""
    while !done(v) && now() - start < timeoutMs {
        usleep(100_000)
        v = string(e, name) ?? ""
    }
    return v
}

func key(_ pid: pid_t, _ code: CGKeyCode) {
    for down in [true, false] {
        let e = CGEvent(keyboardEventSource: nil, virtualKey: code, keyDown: down)!
        e.postToPid(pid)
        usleep(50_000)
    }
}

func probes(pid: pid_t, app: AXUIElement, window: AXUIElement) -> [String: Any] {
    var results: [String: Any] = [:]
    func probe(_ name: String, _ body: () throws -> (Bool, String)) {
        let start = now()
        do {
            let (ok, detail) = try body()
            results[name] = ["ok": ok, "detail": detail, "ms": Int(now() - start)]
        } catch {
            results[name] = ["ok": false, "detail": "\(error)", "ms": Int(now() - start)]
        }
    }

    probe("slow") {
        let slow = try find(window, "slow")
        let start = now()
        let title = string(slow, "AXTitle") ?? ""
        let ms = Int(now() - start)
        return (ms >= slowMs * 8 / 10 && title == "Slow", "reading the title took \(ms) ms (--slow-ms \(slowMs)), title '\(title)'")
    }

    // Types A (key code 0) into input-target and looks for it in input-log.
    func input(_ text: String) throws -> (Bool, String) {
        try press(try find(window, "clear-log"))
        AXUIElementSetAttributeValue(app, "AXFrontmost" as CFString, kCFBooleanTrue)
        AXUIElementPerformAction(window, "AXRaise" as CFString)
        AXUIElementSetAttributeValue(try find(window, "input-target"), "AXFocused" as CFString, kCFBooleanTrue)
        usleep(300_000)
        key(pid, 0)
        usleep(700_000)
        let log = string(try find(window, "input-log"), "AXValue") ?? ""
        let lines = log.split(separator: "\n").map(String.init)
        let ok = lines.contains("key-down kc:0x00") && lines.contains("key-up kc:0x00") && lines.contains("text \(text)")
        return (ok, "pressed A, wanted 'text \(text)'; log: \(lines.joined(separator: " | "))")
    }

    probe("input") { try input("a") }

    probe("layout") {
        try press(try find(window, "switch-layout"))
        let status = waitForValue(try find(window, "status"), "AXValue", timeoutMs: 5000) { $0.hasPrefix("Layout") }
        return (status.hasPrefix("Layout: "), "status '\(status)'")
    }

    probe("input-after-layout") { try input("ф") }

    probe("overlay") {
        let target = try find(window, "overlay-target")
        guard let t = frame(target) else { throw Failure(description: "overlay-target has no frame") }
        try press(try find(window, "show-overlay"))
        guard let overlay = waitForWindow(app, "Pantomima Scene: overlay", timeoutMs: 5000) else { return (false, "no overlay window in 5 s") }
        guard let o = frame(overlay) else { throw Failure(description: "overlay has no frame") }
        let covers = o.contains(CGPoint(x: t.midX, y: t.midY))
        try press(try find(overlay, "overlay-close"))
        usleep(500_000)
        let gone = waitForWindow(app, "Pantomima Scene: overlay", timeoutMs: 0) == nil
        return (covers && gone, "target \(t), overlay \(o), covers the target's center: \(covers), closed by overlay-close: \(gone)")
    }

    // Hang blocks the main thread: AXPress itself waits for it (or times out) instead of answering at once.
    probe("hang") {
        let status = try find(window, "status")
        let hang = try find(window, "hang")
        let start = now()
        let err = AXUIElementPerformAction(hang, "AXPress" as CFString)
        _ = string(status, "AXValue")
        let blocked = Int(now() - start)
        let after = waitForValue(status, "AXValue", timeoutMs: 10000) { $0.hasPrefix("Hung") }
        return (blocked >= hangMs / 2 && after == "Hung for \(hangMs) ms", "press and a read during the hang took \(blocked) ms (AXPress \(err.rawValue)); status after: '\(after)'")
    }
    return results
}

// MARK: main

let opts = parse()
var dump: [String: Any] = ["platform": "ax", "screen": opts.screen, "app": opts.app]
let process = Process()
process.executableURL = URL(fileURLWithPath: opts.app)
process.arguments = ["--screen", opts.screen, "--hang-ms", "\(hangMs)", "--slow-ms", "\(slowMs)", "--overlay-delay-ms", "300"]
var status: Int32 = 0
do {
    if !AXIsProcessTrusted() { throw Failure(description: "this process is not trusted for Accessibility") }
    try process.run()
    let pid = process.processIdentifier
    let app = AXUIElementCreateApplication(pid)
    // A hung app answers after the hang, not after AX's default 6 s.
    AXUIElementSetMessagingTimeout(app, 10)
    AXUIElementSetMessagingTimeout(AXUIElementCreateSystemWide(), 10)
    guard let window = waitForWindow(app, "Pantomima Scene: \(opts.screen)", timeoutMs: 60000) else {
        throw Failure(description: "no window 'Pantomima Scene: \(opts.screen)' from process \(pid) in 60 s")
    }
    // Publish turns on 800 ms after launch.
    usleep(1_500_000)
    dump["window"] = ["name": json(string(window, "AXTitle")), "role": json(string(window, "AXRole")), "subrole": json(string(window, "AXSubrole"))]
    dump["elements"] = elements(window)
    if opts.probe { dump["probes"] = probes(pid: pid, app: app, window: window) }
} catch {
    dump["error"] = "\(error)"
    FileHandle.standardError.write("\(error)\n".data(using: .utf8)!)
    status = 1
}
if process.isRunning { process.terminate() }
let data = try! JSONSerialization.data(withJSONObject: dump, options: [.prettyPrinted, .sortedKeys])
try! data.write(to: URL(fileURLWithPath: opts.out))
print("wrote \(opts.out)")
exit(status)
