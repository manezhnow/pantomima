#!/usr/bin/env swift
// Read-only macOS Accessibility (AX) probe: the counterpart of uia-dump.cs.
//
//   swift scripts/probes/ax-dump.swift <command> [options]
//   (or compile once: swiftc -O scripts/probes/ax-dump.swift -o /tmp/ax-dump)
//
// The calling process needs the Accessibility permission (inside a Tart VM, `tart exec` runs under
// tart-guest-agent, which has it).
//
// Commands
//   windows    [--app cTrader]                          top-level windows of the app (AXWindows)
//   dump       --out probes/x [--root-id ID | --root-path 0/3/1] [--window N] [--max-depth 200] [--max-nodes 200000]
//              [--timeout 180] [--ax-timeout 3]            writes x.json and x.txt (indented)
//   find       [--within-id ID | --within-path P] [--id ID] [--role R] [--subrole S] [--title T] [--title-contains T]
//              [--desc-contains T] [--value-contains T] [--max 50]          path of each match is printed
//   press      same selectors (--index N picks the Nth match, or --path P): AXPress
//   select     same selectors: set AXSelected = true
//   action     same selectors, --name AXShowMenu|AXIncrement|...: any AX action (use with care)
//   scrollto   same selectors: AXScrollToVisible
//   focus      same selectors: set AXFocused = true
//   setvalue   same selectors, --text T: set AXValue of a text field
//   set        same selectors, --attr AXDisclosing --bool true|false: set a boolean view attribute (expand/collapse a row)
//   click      same selectors: a real CGEvent mouse click at the centre (last resort; --activate brings the app to front)
//   rclick     same selectors: a real CGEvent right click at the centre (context menus)
//   virt       same selectors, a list/table/outline: AXChildren vs AXRows vs AXVisibleRows/AXVisibleChildren; with
//              --scroll-last AXScrollToVisible on the last row, re-reads, then scrolls back to the first row
//   shot       --out x.png                              screencapture of the main window (keep screenshots out of git)
//
// Every action prints the frontmost app and the focused window before and after it, so focus theft is visible.
// Dumps go to a public repository: URL hosts and query strings, e-mail addresses, token=..., 6-10 digit numbers (account
// and instance ids) and every string given with --mask (login, broker name of a live account; comma separated,
// or AX_DUMP_MASK in the environment) are masked unless --no-redact is given.

import AppKit
import ApplicationServices
import Foundation

let argv = Array(CommandLine.arguments.dropFirst())
guard let command = argv.first else { FileHandle.standardError.write("usage: see header of ax-dump.swift\n".data(using: .utf8)!); exit(2) }
func opt(_ name: String) -> String? { if let i = argv.firstIndex(of: "--" + name), i + 1 < argv.count { return argv[i + 1] }; return nil }
func optInt(_ name: String, _ fallback: Int) -> Int { opt(name).flatMap { Int($0) } ?? fallback }
func flag(_ name: String) -> Bool { argv.contains("--" + name) }
func eprint(_ s: String) { FileHandle.standardError.write((s + "\n").data(using: .utf8)!) }

// MARK: redaction

let redact = !flag("no-redact")
let maskWords: [String] = ((opt("mask") ?? "") + "," + (ProcessInfo.processInfo.environment["AX_DUMP_MASK"] ?? ""))
    .split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }.filter { $0.count >= 3 }

func sub(_ s: String, _ pattern: String, _ template: String) -> String {
    guard let re = try? NSRegularExpression(pattern: pattern) else { return s }
    return re.stringByReplacingMatches(in: s, range: NSRange(s.startIndex..., in: s), withTemplate: template)
}
func redactText(_ input: String?) -> String? {
    guard redact, var s = input else { return input }
    s = sub(s, #"(https?://[^\s?'"]+)\?[^\s'"]*"#, "$1?<query redacted>")
    s = sub(s, #"(https?://)[^/\s'"]+"#, "$1<host>")
    s = sub(s, #"[\w.+-]+@[\w-]+(\.[\w-]+)+"#, "<email>")
    s = sub(s, #"(?i)\b(authToken|token|password|session\w*)=[^&\s'"]+"#, "$1=<redacted>")
    if let re = try? NSRegularExpression(pattern: #"(?<![\d.,])\d{6,10}(?![\d.,])"#) {
        let ns = s as NSString
        var out = s
        for m in re.matches(in: s, range: NSRange(location: 0, length: ns.length)).reversed() {
            let r = Range(m.range, in: out)!
            out.replaceSubrange(r, with: String(repeating: "#", count: m.range.length))
        }
        s = out
    }
    for w in maskWords { s = s.replacingOccurrences(of: w, with: "<masked>", options: .caseInsensitive) }
    return s
}

// MARK: app and AX helpers

let appName = opt("app") ?? "cTrader"
guard let app = NSWorkspace.shared.runningApplications.first(where: {
    ($0.localizedName ?? "").localizedCaseInsensitiveContains(appName) || ($0.executableURL?.lastPathComponent ?? "").localizedCaseInsensitiveContains(appName)
}) else { eprint("no running app matching \(appName)"); exit(3) }
let pid = app.processIdentifier
let axApp = AXUIElementCreateApplication(pid)
AXUIElementSetMessagingTimeout(axApp, Float(Double(opt("ax-timeout") ?? "3") ?? 3))
if !AXIsProcessTrusted() { eprint("warning: this process is not trusted for Accessibility") }

func attr(_ e: AXUIElement, _ name: String) -> AnyObject? {
    var v: CFTypeRef?
    let err = AXUIElementCopyAttributeValue(e, name as CFString, &v)
    return err == .success ? v : nil
}
func attrErr(_ e: AXUIElement, _ name: String) -> AXError {
    var v: CFTypeRef?
    return AXUIElementCopyAttributeValue(e, name as CFString, &v)
}
func str(_ e: AXUIElement, _ name: String) -> String? { attr(e, name) as? String }
func elements(_ e: AXUIElement, _ name: String) -> [AXUIElement] { (attr(e, name) as? [AXUIElement]) ?? [] }
func count(_ e: AXUIElement, _ name: String) -> Int? {
    var n: CFIndex = 0
    return AXUIElementGetAttributeValueCount(e, name as CFString, &n) == .success ? n : nil
}
func actions(_ e: AXUIElement) -> [String] {
    var names: CFArray?
    guard AXUIElementCopyActionNames(e, &names) == .success, let a = names as? [String] else { return [] }
    // custom actions come as "Name:Move next\nTarget:0x0\nSelector:(null)": keep one line
    return a.map { $0.replacingOccurrences(of: "\n", with: " ") }
}
func attributeNames(_ e: AXUIElement) -> [String] {
    var names: CFArray?
    guard AXUIElementCopyAttributeNames(e, &names) == .success, let a = names as? [String] else { return [] }
    return a
}
func point(_ e: AXUIElement) -> CGPoint? {
    guard let v = attr(e, kAXPositionAttribute), CFGetTypeID(v) == AXValueGetTypeID() else { return nil }
    var p = CGPoint.zero
    return AXValueGetValue(v as! AXValue, .cgPoint, &p) ? p : nil
}
func size(_ e: AXUIElement) -> CGSize? {
    guard let v = attr(e, kAXSizeAttribute), CFGetTypeID(v) == AXValueGetTypeID() else { return nil }
    var s = CGSize.zero
    return AXValueGetValue(v as! AXValue, .cgSize, &s) ? s : nil
}
// AXValue can be a string, number, bool, AXValue struct, element, array or attributed string.
func describeValue(_ v: AnyObject?) -> Any? {
    guard let v else { return nil }
    if let s = v as? String { return redactText(s) }
    if let n = v as? NSNumber { return CFGetTypeID(n) == CFBooleanGetTypeID() ? (n.boolValue as Any) : (n as Any) }
    if let a = v as? NSAttributedString { return redactText(a.string) }
    if let u = v as? URL { return redactText(u.absoluteString) }
    if CFGetTypeID(v) == AXValueGetTypeID() {
        let ax = v as! AXValue
        switch AXValueGetType(ax) {
        case .cgPoint: var p = CGPoint.zero; AXValueGetValue(ax, .cgPoint, &p); return ["x": p.x, "y": p.y]
        case .cgSize: var s = CGSize.zero; AXValueGetValue(ax, .cgSize, &s); return ["w": s.width, "h": s.height]
        case .cgRect: var r = CGRect.zero; AXValueGetValue(ax, .cgRect, &r); return [r.origin.x, r.origin.y, r.width, r.height]
        case .cfRange: var r = CFRange(); AXValueGetValue(ax, .cfRange, &r); return ["location": r.location, "length": r.length]
        default: return "<AXValue>"
        }
    }
    if CFGetTypeID(v) == AXUIElementGetTypeID() { return "<element \(str(v as! AXUIElement, kAXRoleAttribute) ?? "?")>" }
    if let arr = v as? [AnyObject] { return "<array of \(arr.count)>" }
    return redactText(String(describing: v))
}

func frontmost() -> String {
    let f = NSWorkspace.shared.frontmostApplication
    var s = "\(redactText(f?.localizedName) ?? "?") pid=\(f?.processIdentifier ?? 0)"
    if let w = attr(axApp, kAXFocusedWindowAttribute) { s += " focusedWindow='\(redactText(str(w as! AXUIElement, kAXTitleAttribute)) ?? "")'" }
    if let fe = attr(axApp, kAXFocusedUIElementAttribute) {
        let e = fe as! AXUIElement
        s += " focusedElement=\(str(e, kAXRoleAttribute) ?? "?")#\(str(e, "AXIdentifier") ?? "")"
    }
    return s
}

func windows() -> [AXUIElement] { elements(axApp, kAXWindowsAttribute) }
func mainWindow() -> AXUIElement? {
    let ws = windows()
    if let n = opt("window").flatMap(Int.init), n < ws.count { return ws[n] }
    return (attr(axApp, kAXMainWindowAttribute).map { $0 as! AXUIElement }) ?? ws.first
}
func children(_ e: AXUIElement) -> [AXUIElement] { elements(e, kAXChildrenAttribute) }
func resolve(path: String, from root: AXUIElement) -> AXUIElement? {
    var cur = root
    for part in path.split(separator: "/") {
        guard let i = Int(part) else { return nil }
        let c = children(cur)
        guard i < c.count else { return nil }
        cur = c[i]
    }
    return cur
}

func short(_ e: AXUIElement) -> String {
    var s = str(e, kAXRoleAttribute) ?? "?"
    if let sr = str(e, kAXSubroleAttribute) { s += "[\(sr)]" }
    if let id = str(e, "AXIdentifier"), !id.isEmpty { s += " #\(id)" }
    if let t = str(e, kAXTitleAttribute), !t.isEmpty { s += " title='\(redactText(t)!)'" }
    if let d = str(e, kAXDescriptionAttribute), !d.isEmpty { s += " desc='\(redactText(d)!)'" }
    if let v = describeValue(attr(e, kAXValueAttribute)) { s += " value='\(trunc("\(v)"))'" }
    if let p = point(e), let z = size(e) { s += " (\(Int(p.x)),\(Int(p.y)) \(Int(z.width))x\(Int(z.height)))" }
    let a = actions(e)
    if !a.isEmpty { s += " actions=\(a.joined(separator: ","))" }
    if let en = attr(e, kAXEnabledAttribute) as? Bool, !en { s += " disabled" }
    if let sel = attr(e, kAXSelectedAttribute) as? Bool, sel { s += " selected" }
    return s
}
func trunc(_ s: String) -> String {
    let t = s.replacingOccurrences(of: "\n", with: "⏎").replacingOccurrences(of: "\r", with: " ")
    return t.count > 120 ? String(t.prefix(120)) + "…" : t
}

// MARK: find

struct Match { let element: AXUIElement; let path: String }
func matches(_ e: AXUIElement) -> Bool {
    if let id = opt("id"), str(e, "AXIdentifier") != id { return false }
    if let r = opt("role"), str(e, kAXRoleAttribute) != r { return false }
    if let r = opt("subrole"), str(e, kAXSubroleAttribute) != r { return false }
    if let t = opt("title"), str(e, kAXTitleAttribute) != t { return false }
    if let t = opt("title-contains"), !(str(e, kAXTitleAttribute) ?? "").localizedCaseInsensitiveContains(t) { return false }
    if let t = opt("desc-contains"), !(str(e, kAXDescriptionAttribute) ?? "").localizedCaseInsensitiveContains(t) { return false }
    if let t = opt("value-contains") {
        let v = describeValue(attr(e, kAXValueAttribute)).map { "\($0)" } ?? ""
        if !v.localizedCaseInsensitiveContains(t) { return false }
    }
    return true
}
func find(max: Int) -> [Match] {
    guard var root = mainWindow() else { eprint("no window"); return [] }
    var rootPath = ""
    if let p = opt("path") { return resolve(path: p, from: root).map { [Match(element: $0, path: p)] } ?? [] }
    if let p = opt("within-path") { guard let r = resolve(path: p, from: root) else { return [] }; root = r; rootPath = p }
    if let wid = opt("within-id") {
        var found: Match?
        bfs(root, rootPath) { e, path in if str(e, "AXIdentifier") == wid { found = Match(element: e, path: path); return false }; return true }
        guard let f = found else { eprint("within-id not found"); return [] }
        root = f.element; rootPath = f.path
    }
    var list: [Match] = []
    bfs(root, rootPath) { e, path in
        if matches(e) { list.append(Match(element: e, path: path)) }
        return list.count < max
    }
    return list
}
// Breadth-first over AXChildren; the visitor returns false to stop.
func bfs(_ root: AXUIElement, _ rootPath: String, maxNodes: Int = 300_000, _ visit: (AXUIElement, String) -> Bool) {
    var queue: [(AXUIElement, String)] = [(root, rootPath)]
    var i = 0
    while i < queue.count && i < maxNodes {
        let (e, p) = queue[i]; i += 1
        if !visit(e, p) { return }
        for (k, c) in children(e).enumerated() { queue.append((c, p.isEmpty ? "\(k)" : "\(p)/\(k)")) }
    }
}
func target() -> Match? {
    let idx = optInt("index", 0)
    let m = find(max: idx + 1)
    return idx < m.count ? m[idx] : nil
}

// MARK: dump

let dumpAttrs = [kAXRoleAttribute, kAXSubroleAttribute, kAXRoleDescriptionAttribute, kAXTitleAttribute, kAXDescriptionAttribute,
                 kAXValueAttribute, "AXIdentifier", kAXHelpAttribute, kAXEnabledAttribute, kAXFocusedAttribute, kAXSelectedAttribute,
                 kAXExpandedAttribute, kAXPositionAttribute, kAXSizeAttribute, kAXPlaceholderValueAttribute, "AXDOMIdentifier",
                 "AXDOMClassList", kAXValueDescriptionAttribute]
var nodeCount = 0
var truncated = false
var slowest: (Double, String) = (0, "")
var errorCounts: [String: Int] = [:]

func node(_ e: AXUIElement, path: String, depth: Int, maxDepth: Int, maxNodes: Int, deadline: Date) -> [String: Any] {
    nodeCount += 1
    let t0 = Date()
    var n: [String: Any] = ["path": path]
    var values: CFArray?
    let err = AXUIElementCopyMultipleAttributeValues(e, dumpAttrs as CFArray, [], &values)
    if err != .success { errorCounts["copyMultiple:\(err.rawValue)", default: 0] += 1 }
    let vals = (values as? [AnyObject]) ?? []
    for (i, name) in dumpAttrs.enumerated() where i < vals.count {
        let v = vals[i]
        if CFGetTypeID(v) == AXValueGetTypeID(), AXValueGetType(v as! AXValue) == .axError { continue }
        let key = name.hasPrefix("AX") ? String(name.dropFirst(2)) : name
        switch name {
        case kAXPositionAttribute, kAXSizeAttribute: n[key] = describeValue(v)
        case "AXDOMClassList": if let a = v as? [String] { n[key] = a }
        default: if let d = describeValue(v) { n[key] = d }
        }
    }
    let a = actions(e)
    if !a.isEmpty { n["actions"] = a }
    let names = attributeNames(e)
    // list-like elements: what the tree shows vs what the element says it has
    for listAttr in ["AXVisibleChildren", "AXRows", "AXVisibleRows", "AXSelectedRows", "AXColumns", "AXVisibleColumns", "AXSelectedChildren", "AXTabs", "AXContents"] where names.contains(listAttr) {
        if let c = count(e, listAttr) { n[String(listAttr.dropFirst(2)) + "Count"] = c }
    }
    for extra in ["AXMinValue", "AXMaxValue", "AXOrientation", "AXIndex", "AXDisclosing", "AXDisclosureLevel", "AXURL", "AXNumberOfCharacters", "AXEdited", "AXElementBusy", "AXMenuItemMarkChar"] where names.contains(extra) {
        if let d = describeValue(attr(e, extra)) { n[String(extra.dropFirst(2))] = d }
    }
    let kids = children(e)
    n["childCount"] = kids.count
    let ms = Date().timeIntervalSince(t0) * 1000
    if ms > slowest.0 { slowest = (ms, path) }
    if ms > 1000 { n["slowMs"] = Int(ms) }
    if depth >= maxDepth || nodeCount >= maxNodes || Date() > deadline {
        if !kids.isEmpty { truncated = true; n["truncated"] = true }
        return n
    }
    var out: [[String: Any]] = []
    for (i, c) in kids.enumerated() {
        if nodeCount >= maxNodes || Date() > deadline { truncated = true; n["truncated"] = true; break }
        out.append(node(c, path: path.isEmpty ? "\(i)" : "\(path)/\(i)", depth: depth + 1, maxDepth: maxDepth, maxNodes: maxNodes, deadline: deadline))
    }
    if !out.isEmpty { n["children"] = out }
    return n
}

func textLine(_ n: [String: Any]) -> String {
    var s = (n["Role"] as? String) ?? "?"
    if let sr = n["Subrole"] as? String { s += "[\(sr)]" }
    if let id = n["Identifier"] as? String, !id.isEmpty { s += " #\(id)" }
    if let id = n["DOMIdentifier"] as? String, !id.isEmpty { s += " dom#\(id)" }
    if let t = n["Title"] as? String, !t.isEmpty { s += " title='\(trunc(t))'" }
    if let d = n["Description"] as? String, !d.isEmpty { s += " desc='\(trunc(d))'" }
    if let v = n["Value"] { let vs = "\(v)"; if !vs.isEmpty { s += " value='\(trunc(vs))'" } }
    if let h = n["Help"] as? String, !h.isEmpty { s += " help='\(trunc(h))'" }
    if let p = n["Placeholder"] as? String, !p.isEmpty { s += " placeholder='\(trunc(p))'" }
    if let p = n["Position"] as? [String: Any], let z = n["Size"] as? [String: Any],
       let x = p["x"] as? CGFloat, let y = p["y"] as? CGFloat, let w = z["w"] as? CGFloat, let h = z["h"] as? CGFloat {
        s += " (\(Int(x)),\(Int(y)) \(Int(w))x\(Int(h)))"
    }
    if let a = n["actions"] as? [String] { s += " actions=\(a.map { $0.hasPrefix("AX") ? String($0.dropFirst(2)) : $0 }.joined(separator: ","))" }
    if (n["Enabled"] as? Bool) == false { s += " disabled" }
    if (n["Focused"] as? Bool) == true { s += " focused" }
    if (n["Selected"] as? Bool) == true { s += " selected" }
    if let x = n["Expanded"] as? Bool { s += x ? " expanded" : " collapsed" }
    for k in ["VisibleChildrenCount", "RowsCount", "VisibleRowsCount", "SelectedRowsCount", "ColumnsCount"] { if let c = n[k] { s += " \(k)=\(c)" } }
    if let c = n["childCount"] as? Int, c > 0 { s += " children=\(c)" }
    if n["truncated"] != nil { s += " [truncated]" }
    s += "  @\(n["path"] ?? "")"
    return s
}
func writeText(_ n: [String: Any], _ depth: Int, _ out: inout String) {
    out += String(repeating: "  ", count: depth) + textLine(n) + "\n"
    for c in (n["children"] as? [[String: Any]]) ?? [] { writeText(c, depth + 1, &out) }
}

func dump() -> Int32 {
    guard let outBase = opt("out") else { eprint("--out required"); return 2 }
    let base = outBase.hasSuffix(".json") ? String(outBase.dropLast(5)) : outBase
    guard let win = mainWindow() else { eprint("no window"); return 1 }
    var root = win
    var rootPath = ""
    if let p = opt("root-path") { guard let r = resolve(path: p, from: win) else { eprint("root-path not found"); return 1 }; root = r; rootPath = p }
    if let id = opt("root-id") {
        var found: Match?
        bfs(win, "") { e, p in if str(e, "AXIdentifier") == id { found = Match(element: e, path: p); return false }; return true }
        guard let f = found else { eprint("root-id not found"); return 1 }
        root = f.element; rootPath = f.path
    }
    let fgBefore = frontmost()
    let started = Date()
    let deadline = started.addingTimeInterval(Double(optInt("timeout", 180)))
    let tree = node(root, path: rootPath, depth: 0, maxDepth: optInt("max-depth", 200), maxNodes: optInt("max-nodes", 200_000), deadline: deadline)
    let ms = Int(Date().timeIntervalSince(started) * 1000)
    var roles: [String: Int] = [:]
    var withId = 0
    func tally(_ n: [String: Any]) {
        roles[(n["Role"] as? String) ?? "?", default: 0] += 1
        if let id = n["Identifier"] as? String, !id.isEmpty { withId += 1 }
        for c in (n["children"] as? [[String: Any]]) ?? [] { tally(c) }
    }
    tally(tree)
    let meta: [String: Any] = [
        "tool": "scripts/probes/ax-dump.swift (AXUIElement, AXChildren walk)",
        "takenAtUtc": ISO8601DateFormatter().string(from: started),
        "app": [
            "name": redactText(app.localizedName) ?? "", "bundleId": app.bundleIdentifier ?? "",
            "version": (app.bundleURL.flatMap { Bundle(url: $0)?.infoDictionary?["CFBundleShortVersionString"] as? String }) ?? "",
            "build": (app.bundleURL.flatMap { Bundle(url: $0)?.infoDictionary?["CFBundleVersion"] as? String }) ?? "",
        ],
        "macOS": ProcessInfo.processInfo.operatingSystemVersionString,
        "rootPath": rootPath,
        "root": short(root),
        "windowCount": windows().count,
        "redacted": redact,
        "nodes": nodeCount,
        "nodesWithIdentifier": withId,
        "roles": roles,
        "truncated": truncated,
        "totalMs": ms,
        "slowestNodeMs": Int(slowest.0), "slowestNodePath": slowest.1,
        "axErrors": errorCounts,
        "frontmostBefore": fgBefore,
        "frontmostAfter": frontmost(),
    ]
    let doc: [String: Any] = ["meta": meta, "tree": tree]
    let data = try! JSONSerialization.data(withJSONObject: doc, options: [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes])
    try! data.write(to: URL(fileURLWithPath: base + ".json"))
    var text = "# \(base) | \(meta["takenAtUtc"]!) | \(redactText(app.localizedName) ?? "") \(((meta["app"] as! [String: Any])["version"])!) (\(((meta["app"] as! [String: Any])["build"])!)) | \(nodeCount) nodes, \(withId) with AXIdentifier, \(ms) ms\(truncated ? ", TRUNCATED" : "")\n"
    writeText(tree, 0, &text)
    try! text.write(toFile: base + ".txt", atomically: true, encoding: .utf8)
    print("\(base).json: \(nodeCount) nodes (\(withId) with AXIdentifier) in \(ms) ms; slowest node \(Int(slowest.0)) ms at @\(slowest.1); truncated=\(truncated); errors=\(errorCounts)")
    print("frontmost before: \(fgBefore)\nfrontmost after:  \(meta["frontmostAfter"]!)")
    return 0
}

// MARK: actions

func report(_ m: Match) { print("target: \(short(m.element))  @\(m.path)") }
func settle() { Thread.sleep(forTimeInterval: Double(optInt("settle-ms", 800)) / 1000) }

func clickAt(_ p: CGPoint, right: Bool = false) {
    let src = CGEventSource(stateID: .hidSystemState)
    let (down, up, button): (CGEventType, CGEventType, CGMouseButton) = right ? (.rightMouseDown, .rightMouseUp, .right) : (.leftMouseDown, .leftMouseUp, .left)
    CGEvent(mouseEventSource: src, mouseType: .mouseMoved, mouseCursorPosition: p, mouseButton: button)?.post(tap: .cghidEventTap)
    Thread.sleep(forTimeInterval: 0.08)
    CGEvent(mouseEventSource: src, mouseType: down, mouseCursorPosition: p, mouseButton: button)?.post(tap: .cghidEventTap)
    Thread.sleep(forTimeInterval: 0.05)
    CGEvent(mouseEventSource: src, mouseType: up, mouseCursorPosition: p, mouseButton: button)?.post(tap: .cghidEventTap)
}

func act() -> Int32 {
    guard let m = target() else { eprint("no match"); return 1 }
    report(m)
    print("frontmost before: \(frontmost())")
    var result: String
    switch command {
    case "press": result = "AXPress -> \(AXUIElementPerformAction(m.element, kAXPressAction as CFString).rawValue)"
    case "action":
        let name = opt("name") ?? "AXPress"
        result = "\(name) -> \(AXUIElementPerformAction(m.element, name as CFString).rawValue)"
    case "scrollto": result = "AXScrollToVisible -> \(AXUIElementPerformAction(m.element, "AXScrollToVisible" as CFString).rawValue)"
    case "select":
        var settable: DarwinBoolean = false
        AXUIElementIsAttributeSettable(m.element, kAXSelectedAttribute as CFString, &settable)
        result = "set AXSelected=true (settable=\(settable.boolValue)) -> \(AXUIElementSetAttributeValue(m.element, kAXSelectedAttribute as CFString, kCFBooleanTrue).rawValue)"
    case "set":
        // set --attr AXDisclosing --bool true|false (view state only: expand a row, never a parameter)
        let name = opt("attr") ?? "AXDisclosing"
        let value: CFBoolean = opt("bool") == "false" ? kCFBooleanFalse : kCFBooleanTrue
        var settable: DarwinBoolean = false
        AXUIElementIsAttributeSettable(m.element, name as CFString, &settable)
        result = "set \(name)=\(opt("bool") ?? "true") (settable=\(settable.boolValue)) -> \(AXUIElementSetAttributeValue(m.element, name as CFString, value).rawValue)"
    case "setvalue":
        // setvalue --text "..." : set AXValue of a text field (only for the probe's own new algo name)
        result = "set AXValue -> \(AXUIElementSetAttributeValue(m.element, kAXValueAttribute as CFString, (opt("text") ?? "") as CFString).rawValue)"
    case "focus":
        result = "set AXFocused=true -> \(AXUIElementSetAttributeValue(m.element, kAXFocusedAttribute as CFString, kCFBooleanTrue).rawValue)"
    case "click", "rclick":
        guard let p = point(m.element), let z = size(m.element) else { eprint("no frame"); return 1 }
        if flag("activate") { app.activate(); Thread.sleep(forTimeInterval: 0.5) }
        let c = CGPoint(x: p.x + z.width / 2 + CGFloat(optInt("dx", 0)), y: p.y + z.height / 2 + CGFloat(optInt("dy", 0)))
        clickAt(c, right: command == "rclick")
        result = "CGEvent \(command) at \(Int(c.x)),\(Int(c.y))"
    default: return 2
    }
    settle()
    print("used: \(result)  (0 = success; -25200 failure, -25202 invalid element, -25204 cannot complete, -25205 attribute unsupported, -25206 action unsupported)")
    print("after: \(short(m.element))")
    print("frontmost after: \(frontmost())")
    return 0
}

func virt() -> Int32 {
    guard let m = target() else { eprint("no match"); return 1 }
    report(m)
    let e = m.element
    let names = attributeNames(e)
    print("attributes: \(names.joined(separator: ","))")
    for a in ["AXChildren", "AXVisibleChildren", "AXRows", "AXVisibleRows", "AXSelectedRows", "AXColumns"] where names.contains(a) {
        let t0 = Date(); let c = count(e, a); print("\(a): \(c.map(String.init) ?? "n/a") (\(Int(Date().timeIntervalSince(t0) * 1000)) ms)")
    }
    let rows = names.contains("AXRows") ? elements(e, "AXRows") : children(e)
    let onScreen = rows.filter { (size($0)?.height ?? 0) > 0 }
    print("rows with a non-empty frame: \(onScreen.count) of \(rows.count)")
    if let first = rows.first { print("first: \(short(first))") }
    if let last = rows.last { print("last:  \(short(last))") }
    if flag("scroll-last"), let last = rows.last {
        print("AXScrollToVisible on last -> \(AXUIElementPerformAction(last, "AXScrollToVisible" as CFString).rawValue)")
        settle()
        let rows2 = names.contains("AXRows") ? elements(e, "AXRows") : children(e)
        print("after: rows=\(rows2.count) last=\(rows2.last.map(short) ?? "-")")
        if let first = rows2.first { print("AXScrollToVisible on first -> \(AXUIElementPerformAction(first, "AXScrollToVisible" as CFString).rawValue)") }
    }
    return 0
}

switch command {
case "windows":
    for (i, w) in windows().enumerated() { print("[\(i)] \(short(w))") }
    print("main: \(mainWindow().map(short) ?? "-")\nfrontmost: \(frontmost())")
    exit(0)
case "dump": exit(dump())
case "find":
    let t0 = Date()
    let ms = find(max: optInt("max", 50))
    for m in ms { print("\(short(m.element))  @\(m.path)") }
    print("# \(ms.count) match(es) in \(Int(Date().timeIntervalSince(t0) * 1000)) ms")
    exit(ms.isEmpty ? 1 : 0)
case "press", "select", "set", "setvalue", "action", "scrollto", "focus", "click", "rclick": exit(act())
case "virt": exit(virt())
case "shot":
    guard let out = opt("out") else { eprint("--out required"); exit(2) }
    // CGWindowID of the main window via the window list (same pid, largest on-screen window)
    let list = (CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String: Any]]) ?? []
    let mine = list.filter { ($0[kCGWindowOwnerPID as String] as? Int32) == pid && ($0[kCGWindowLayer as String] as? Int) == 0 }
    guard let wid = mine.first?[kCGWindowNumber as String] as? Int else { eprint("no on-screen window"); exit(1) }
    let p = Process(); p.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture"); p.arguments = ["-x", "-o", "-l", "\(wid)", out]
    try! p.run(); p.waitUntilExit()
    print("saved \(out) (window \(wid), status \(p.terminationStatus))")
    exit(p.terminationStatus)
default:
    eprint("unknown command \(command)"); exit(2)
}
