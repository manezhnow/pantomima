#!/usr/bin/env python3
"""Scene parity: does an implementation of the scene show what scene.json says?

    check.py lint                             checks scene.json itself
    check.py compare <impl> <dump dir>        compares <dump dir>/<impl>-<screen>.json with scene.json

A dump is what uia-dump (Windows) or ax-dump.swift (macOS) read from a running implementation: every
element with a test id, with its native role and raw name attributes. This file maps them onto the
shared role vocabulary (ADR 0008) and the accessible name the same way Pantomima D did, so a
mismatch here is a mismatch an E test would hit. Exit code 1 on any mismatch, missing dump or failed probe.
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

SCENE = Path(__file__).resolve().parent.parent / "scene.json"

# The role vocabulary of ADR 0008 (crates/pantomima-protocol Role in D).
ROLES = {
    "application", "window", "dialog", "button", "checkbox", "radio", "textbox", "combobox", "list",
    "listitem", "menu", "menubar", "menuitem", "tab", "tablist", "tree", "treeitem", "table", "row",
    "cell", "slider", "progressbar", "scrollbar", "statusbar", "toolbar", "text", "image", "link",
    "group", "pane", "unknown",
}

# UIA control type id to role, as crates/pantomima-backend-windows/src/roles.rs in D.
UIA_ROLES = {
    50000: "button", 50031: "button", 50002: "checkbox", 50003: "combobox", 50004: "textbox",
    50016: "textbox", 50005: "link", 50006: "image", 50007: "listitem", 50029: "row", 50008: "list",
    50009: "menu", 50010: "menubar", 50011: "menuitem", 50012: "progressbar", 50013: "radio",
    50014: "scrollbar", 50015: "slider", 50017: "statusbar", 50018: "tablist", 50019: "tab",
    50020: "text", 50021: "toolbar", 50023: "tree", 50024: "treeitem", 50026: "group", 50034: "group",
    50035: "group", 50028: "table", 50036: "table", 50030: "pane", 50033: "pane", 50032: "window",
    50037: "text",
}


def ax_role(role: str | None, subrole: str | None) -> str:
    """AX role and subrole to role, as crates/pantomima-backend-macos/src/roles.rs in D."""
    if role == "AXWindow" and subrole in ("AXDialog", "AXSystemDialog", "AXFloatingWindow") or role == "AXSheet":
        return "dialog"
    if role == "AXRadioButton" and subrole == "AXTabButton":
        return "tab"
    if role == "AXRow" and subrole == "AXOutlineRow":
        return "treeitem"
    table = {
        "AXWindow": "window", "AXDrawer": "window", "AXApplication": "application",
        "AXPopUpButton": "combobox", "AXButton": "button", "AXMenuButton": "button",
        "AXDisclosureTriangle": "button", "AXCheckBox": "checkbox", "AXRadioButton": "radio",
        "AXTextField": "textbox", "AXTextArea": "textbox", "AXSecureTextField": "textbox",
        "AXComboBox": "combobox", "AXList": "list", "AXOutline": "tree", "AXTable": "table",
        "AXGrid": "table", "AXRow": "row", "AXCell": "cell", "AXMenu": "menu", "AXMenuBar": "menubar",
        "AXMenuItem": "menuitem", "AXMenuBarItem": "menuitem", "AXTabGroup": "tablist",
        "AXSlider": "slider", "AXIncrementor": "slider", "AXLevelIndicator": "slider",
        "AXProgressIndicator": "progressbar", "AXBusyIndicator": "progressbar",
        "AXScrollBar": "scrollbar", "AXToolbar": "toolbar", "AXStaticText": "text", "AXHeading": "text",
        "AXImage": "image", "AXLink": "link", "AXGroup": "group", "AXRadioGroup": "group",
        "AXLayoutArea": "group", "AXBox": "group", "AXScrollArea": "pane", "AXSplitGroup": "pane",
        "AXWebArea": "pane", "AXBrowser": "pane",
    }
    return table.get(role or "", "unknown")


def ax_item_role(role: str | None, subrole: str | None, parent_role: str | None = None, list_table: bool = False) -> str:
    """Fact mac.role.listitem: a direct child of an AXList is a listitem, and so is a row of a table with one
    column and no header (a plain list drawn by NSTableView); a row of any other table stays a row."""
    if parent_role == "AXList":
        return "listitem"
    if role == "AXRow" and subrole != "AXOutlineRow" and list_table:
        return "listitem"
    return ax_role(role, subrole)


def role_of(platform: str, e: dict) -> str:
    if platform == "uia":
        return UIA_ROLES.get(e.get("controlType"), "unknown")
    return ax_item_role(e.get("role"), e.get("subrole"), e.get("parentRole"))


def name_of(platform: str, e: dict) -> str:
    """UIA: Name. AX: AXTitle, else AXDescription, else the AXValue of a static text (D's name_of)."""
    if platform == "uia":
        return e.get("name") or ""
    for v in (e.get("title"), e.get("description")):
        if v:
            return v
    if e.get("role") == "AXStaticText":
        return e.get("value") or ""
    return ""


def load_scene(path: Path = SCENE) -> dict:
    return json.loads(path.read_text(encoding="utf-8"))


def lint(scene: dict) -> list[str]:
    errors = []
    screens = {s["id"]: s for s in scene["screens"]}
    if len(screens) != len(scene["screens"]):
        errors.append("two screens share an id")
    for s in scene["screens"]:
        if s.get("title") != f"{scene['app']['windowTitlePrefix']}: {s['id']}":
            errors.append(f"screen {s['id']}: title must be '{scene['app']['windowTitlePrefix']}: {s['id']}'")
        if "opensFrom" in s and s["opensFrom"] not in screens:
            errors.append(f"screen {s['id']}: opensFrom names no screen")
        seen = set()
        for e in s["elements"]:
            where = f"screen {s['id']}, {e.get('testid')}"
            for field in ("testid", "role", "name"):
                if not isinstance(e.get(field), str) or not e[field]:
                    errors.append(f"{where}: needs a non-empty {field}")
            if e.get("testid") in seen:
                errors.append(f"{where}: test id used twice on one screen")
            seen.add(e.get("testid"))
            if e.get("role") not in ROLES:
                errors.append(f"{where}: role {e.get('role')} is not in the vocabulary of ADR 0008")
            rows = e.get("rows")
            if rows is not None:
                if e.get("role") != "table" or rows.get("role") not in ROLES:
                    errors.append(f"{where}: rows belong to a table and need a known row role")
                n = rows.get("count")
                fmt = rows.get("cellFormat", "")
                if not isinstance(n, int) or n < 1:
                    errors.append(f"{where}: rows.count must be a positive number")
                elif fmt != "Row {n:D5}" or rows.get("firstCell") != f"Row {1:05}" or rows.get("lastCell") != f"Row {n:05}":
                    errors.append(f"{where}: firstCell and lastCell must follow cellFormat")
    for name, impl in scene["implementations"].items():
        for sid in impl["screens"]:
            if sid not in screens:
                errors.append(f"implementation {name}: unknown screen {sid}")
            elif "opensFrom" in screens[sid]:
                errors.append(f"implementation {name}: {sid} is not a launch screen")
        if "form" not in impl["screens"]:
            errors.append(f"implementation {name}: every implementation has the form screen")
        if not Path(SCENE.parent.parent.parent, impl["path"]).is_dir():
            errors.append(f"implementation {name}: no directory {impl['path']}")
    return errors


def compare_screen(scene: dict, screen_id: str, dump: dict, probes_required: bool) -> list[str]:
    """Mismatches between one screen of scene.json and one dump of it."""
    errors = []
    if "error" in dump:
        return [f"the dump failed: {dump['error'].splitlines()[0]}"]
    platform = dump.get("platform")
    if platform not in ("uia", "ax"):
        return [f"unknown platform {platform!r}"]
    screens = {s["id"]: s for s in scene["screens"]}
    screen = screens[screen_id]
    window = dump.get("window") or {}
    if window.get("name") != screen["title"]:
        errors.append(f"window title is {window.get('name')!r}, want {screen['title']!r}")

    found: dict[str, list[dict]] = {}
    for e in dump.get("elements", []):
        found.setdefault(e["testid"], []).append(e)

    for want in screen["elements"]:
        tid = want["testid"]
        got = found.get(tid, [])
        if not got:
            errors.append(f"{tid}: missing")
            continue
        if len(got) > 1:
            errors.append(f"{tid}: {len(got)} elements have this test id")
        e = got[0]
        role = role_of(platform, e)
        if role != want["role"]:
            errors.append(f"{tid}: role {role} (native {e.get('native')}), want {want['role']}")
        name = name_of(platform, e)
        if name != want["name"]:
            errors.append(f"{tid}: name {name!r}, want {want['name']!r} ({raw_names(platform, e)})")
        if "enabled" in want and e.get("enabled") != want["enabled"]:
            errors.append(f"{tid}: enabled is {e.get('enabled')}, want {want['enabled']}")
        if "rows" in want:
            errors += [f"{tid}: {m}" for m in compare_rows(platform, want["rows"], e.get("table") or {})]

    # Screens a launch screen opens (the overlay) are checked by the probes, not here.
    if probes_required:
        probes = dump.get("probes")
        if not probes:
            errors.append("no probe results: the faults screen is dumped with --probe")
        else:
            for name in PROBES:
                p = probes.get(name)
                if p is None:
                    errors.append(f"probe {name}: missing")
                elif not p.get("ok"):
                    errors.append(f"probe {name}: failed: {p.get('detail')}")
    return errors


PROBES = ("slow", "input", "layout", "input-after-layout", "overlay", "hang")


def compare_rows(platform: str, want: dict, got: dict) -> list[str]:
    if "error" in got:
        return [f"rows could not be read: {got['error']}"]
    errors = []
    if got.get("count") != want["count"]:
        errors.append(f"{got.get('count')} rows, want {want['count']}")
    for key in ("firstCell", "lastCell"):
        if got.get(key) != want[key]:
            errors.append(f"{key} {got.get(key)!r}, want {want[key]!r}")
    if platform == "uia":
        row_role = UIA_ROLES.get(got.get("rowControlType"), "unknown")
    else:
        list_table = got.get("header") is False and got.get("columns") == 1
        row_role = ax_item_role(got.get("rowRole"), got.get("rowSubrole"), list_table=list_table)
    if row_role != want["role"]:
        errors.append(f"row role {row_role}, want {want['role']}")
    return errors


def raw_names(platform: str, e: dict) -> str:
    if platform == "uia":
        return f"Name {e.get('name')!r}"
    return f"AXTitle {e.get('title')!r}, AXDescription {e.get('description')!r}, AXValue {e.get('value')!r}"


def compare(scene: dict, impl: str, dump_dir: Path) -> list[str]:
    errors = []
    for screen_id in scene["implementations"][impl]["screens"]:
        path = dump_dir / f"{impl}-{screen_id}.json"
        if not path.is_file():
            errors.append(f"{impl}/{screen_id}: no dump at {path}")
            continue
        dump = json.loads(path.read_text(encoding="utf-8"))
        errors += [f"{impl}/{screen_id}: {m}" for m in compare_screen(scene, screen_id, dump, screen_id == "faults")]
    return errors


def main(argv: list[str]) -> int:
    scene = load_scene()
    if argv[:1] == ["lint"]:
        errors = lint(scene)
    elif len(argv) == 3 and argv[0] == "compare":
        if argv[1] not in scene["implementations"]:
            print(f"unknown implementation {argv[1]}", file=sys.stderr)
            return 2
        errors = lint(scene) + compare(scene, argv[1], Path(argv[2]))
    else:
        print(__doc__, file=sys.stderr)
        return 2
    for m in errors:
        print(f"FAIL {m}")
    if not errors:
        print("ok: " + " ".join(argv))
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
