"""python3 -m unittest discover -s scripts/e -p 'test_*.py'"""
import unittest

import ctrader_account as a


def seen(types, numbers):
    by_id = {a.TYPE_ID: types, a.NUMBER_ID: numbers}
    return a.read(lambda i: by_id.get(i, []))


class AccountRule(unittest.TestCase):
    def test_pinned_demo_passes(self):
        self.assertIsNone(a.refusal(seen(["Demo • "], ["5123456"]), "5123456"))

    def test_live_is_refused(self):
        self.assertIn("'Live'", a.refusal(seen(["Live • "], ["5123456"]), "5123456"))

    def test_other_types_are_refused(self):
        for t in ["Real", "Демо", "demo", ""]:
            self.assertIsNotNone(a.refusal(seen([t], ["5123456"]), "5123456"), t)

    def test_other_demo_is_refused_masked(self):
        r = a.refusal(seen(["Demo"], ["5123456"]), "5999999")
        self.assertIn("…456", r)
        self.assertNotIn("5123456", r)

    def test_no_pin_names_the_variable(self):
        self.assertIn(a.PIN, a.refusal(seen(["Demo"], ["5123456"]), None))

    def test_missing_or_disagreeing_copies_are_refused(self):
        self.assertIsNotNone(a.refusal(seen([], []), "5123456"))
        self.assertIn("disagree", a.refusal(seen(["Demo • ", "Live • "], ["5123456"]), "5123456"))

    def test_labels(self):
        self.assertEqual(a.label_of("5 123 456"), "5123456")
        self.assertEqual(a.label_of("5\u00a0123\u202f456 • "), "5123456")
        self.assertIsNone(a.label_of(" • "))

    def test_free_and_hidden_number_are_refused(self):
        self.assertIsNotNone(a.refusal(seen(["Free • "], ["5123456"]), "5123456"))
        self.assertIn("unreadable", a.refusal(seen(["Demo • "], [""]), "5123456"))


if __name__ == "__main__":
    unittest.main()
