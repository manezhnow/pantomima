"""Tests of check.py on made-up dumps: run with python3 -m unittest discover fixtures/scene/parity"""

import copy
import json
import tempfile
import unittest
from pathlib import Path

import check

SCENE = check.load_scene()
UIA_TYPES = {"list": 50008, "listitem": 50007, "button": 50000, "checkbox": 50002, "combobox": 50003, "textbox": 50004, "slider": 50015, "text": 50020, "table": 50028}
AX_ROLES = {"list": "AXList", "listitem": "AXGroup", "button": "AXButton", "checkbox": "AXCheckBox", "combobox": "AXPopUpButton", "textbox": "AXTextField", "slider": "AXSlider", "text": "AXStaticText", "table": "AXTable"}
ALL_OK = {p: {"ok": True, "detail": "", "ms": 1} for p in check.PROBES}


def perfect(platform: str, screen_id: str) -> dict:
    """A dump of a screen that matches scene.json exactly."""
    screen = next(s for s in SCENE["screens"] if s["id"] == screen_id)
    elements = []
    for want in screen["elements"]:
        if platform == "uia":
            e = {"testid": want["testid"], "controlType": UIA_TYPES[want["role"]], "name": want["name"], "enabled": want.get("enabled", True)}
        elif want["role"] == "text":
            e = {"testid": want["testid"], "role": "AXStaticText", "title": None, "description": None, "value": want["name"], "enabled": True}
        else:
            e = {"testid": want["testid"], "role": AX_ROLES[want["role"]], "title": None, "description": want["name"], "value": None, "enabled": want.get("enabled", True)}
            if want["role"] == "listitem":
                e["parentRole"] = "AXList"
        if "rows" in want:
            rows = want["rows"]
            e["table"] = {"count": rows["count"], "firstCell": rows["firstCell"], "lastCell": rows["lastCell"]}
            if platform == "uia":
                e["table"]["rowControlType"] = 50007 if rows["role"] == "listitem" else 50029
            else:
                # One column without a header gives listitem rows, with a header row rows (fact mac.role.listitem).
                e["table"].update(rowRole="AXRow", rowSubrole="AXTableRow", columns=1, header=rows["role"] != "listitem")
        elements.append(e)
    dump = {"platform": platform, "screen": screen_id, "window": {"name": screen["title"]}, "elements": elements}
    if screen_id == "faults":
        dump["probes"] = copy.deepcopy(ALL_OK)
    return dump


def errors(platform: str, screen_id: str, change=lambda d: None) -> list[str]:
    dump = perfect(platform, screen_id)
    change(dump)
    return check.compare_screen(SCENE, screen_id, dump, screen_id == "faults")


def element(dump: dict, testid: str) -> dict:
    return next(e for e in dump["elements"] if e["testid"] == testid)


class LintTest(unittest.TestCase):
    def test_scene_json_is_clean(self):
        self.assertEqual(check.lint(SCENE), [])

    def test_unknown_role_and_duplicate_test_id(self):
        scene = copy.deepcopy(SCENE)
        form = scene["screens"][0]["elements"]
        form[0]["role"] = "textfield"
        form.append(dict(form[1]))
        msgs = check.lint(scene)
        self.assertTrue(any("textfield" in m for m in msgs), msgs)
        self.assertTrue(any("twice" in m for m in msgs), msgs)

    def test_row_cells_follow_the_count(self):
        scene = copy.deepcopy(SCENE)
        rows = next(s for s in scene["screens"] if s["id"] == "rows")["elements"][0]["rows"]
        rows["count"] = 500
        self.assertTrue(any("cellFormat" in m for m in check.lint(scene)))


class CompareTest(unittest.TestCase):
    def test_perfect_dumps_pass_on_both_platforms(self):
        for platform in ("uia", "ax"):
            for screen in ("form", "rows", "faults", "effects", "list"):
                with self.subTest(platform=platform, screen=screen):
                    self.assertEqual(errors(platform, screen), [])

    def test_ax_name_prefers_title_then_description(self):
        def titled(d):
            element(d, "save").update(title="Save", description="Something else")
        self.assertEqual(errors("ax", "form", titled), [])

        def popup_title_is_selected_option(d):
            element(d, "size").update(title="Small")
        msgs = errors("ax", "form", popup_title_is_selected_option)
        self.assertEqual(len(msgs), 1)
        self.assertIn("size: name 'Small'", msgs[0])

    def test_wrong_role_name_and_state(self):
        def break_it(d):
            element(d, "wrap")["controlType"] = 50000
            element(d, "save")["name"] = "Save!"
            element(d, "cancel")["enabled"] = True
        msgs = errors("uia", "form", break_it)
        self.assertEqual(len(msgs), 3, msgs)
        self.assertTrue(any(m.startswith("wrap: role button") for m in msgs), msgs)

    def test_missing_and_duplicate_elements(self):
        def break_it(d):
            d["elements"] = [e for e in d["elements"] if e["testid"] != "editor"]
            d["elements"].append(dict(element(d, "save")))
        msgs = errors("uia", "form", break_it)
        self.assertIn("editor: missing", msgs)
        self.assertIn("save: 2 elements have this test id", msgs)

    def test_extra_test_ids_are_allowed(self):
        self.assertEqual(errors("uia", "form", lambda d: d["elements"].append({"testid": "PART_ContentHost", "controlType": 50033})), [])

    def test_rows(self):
        def break_it(d):
            element(d, "rows")["table"].update(count=37, lastCell=None, rowControlType=50007)
        msgs = errors("uia", "rows", break_it)
        self.assertEqual(len(msgs), 3, msgs)

    def test_ax_list_items_take_their_role_from_the_parent(self):
        self.assertTrue(any(m.startswith("pick-alpha: role group") for m in errors("ax", "effects", lambda d: element(d, "pick-alpha").pop("parentRole"))))
        self.assertEqual(check.ax_item_role("AXRow", "AXTableRow", list_table=True), "listitem")
        self.assertEqual(check.ax_item_role("AXRow", "AXTableRow", list_table=False), "row")
        self.assertEqual(check.ax_item_role("AXRow", "AXOutlineRow", list_table=True), "treeitem")

        def headed(d):
            element(d, "list")["table"]["header"] = True
        self.assertEqual(errors("ax", "list", headed), ["list: row role row, want listitem"])

    def test_probes(self):
        def fail_hang(d):
            d["probes"]["hang"] = {"ok": False, "detail": "a read took 3 ms"}
            del d["probes"]["overlay"]
        msgs = errors("ax", "faults", fail_hang)
        self.assertIn("probe hang: failed: a read took 3 ms", msgs)
        self.assertIn("probe overlay: missing", msgs)
        self.assertIn("no probe results", errors("ax", "faults", lambda d: d.pop("probes"))[0])

    def test_failed_dump_and_window_title(self):
        self.assertIn("the dump failed", errors("uia", "form", lambda d: d.update(error="TimeoutException: no window\n at ..."))[0])
        self.assertIn("window title", errors("uia", "form", lambda d: d.update(window={"name": "MainWindow"}))[0])

    def test_every_screen_of_an_implementation_needs_a_dump(self):
        with tempfile.TemporaryDirectory() as tmp:
            Path(tmp, "avalonia-form.json").write_text(json.dumps(perfect("uia", "form")), encoding="utf-8")
            self.assertEqual(check.compare(SCENE, "avalonia", Path(tmp)), [])
            msgs = check.compare(SCENE, "wpf", Path(tmp))
            self.assertEqual(len(msgs), len(SCENE["implementations"]["wpf"]["screens"]), msgs)
            self.assertTrue(all("no dump" in m for m in msgs))


if __name__ == "__main__":
    unittest.main()
