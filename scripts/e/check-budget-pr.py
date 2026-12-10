#!/usr/bin/env python3
"""Rule 11 of ADR 0006 and ADR 0009: a perf budget is loosened, or a release gate changed, only by a PR of its own.

    check-budget-pr.py <base ref>

Compares `budgets` of docs/benchmark/gates.json at <base ref> and in the working tree. When any budget
number grew (or a budget went away), the PR may change no file other than gates.json; otherwise it
fails with the list of loosened budgets. Tightening a budget is fine in any PR.

Any change to `gates`, `scenarios` or `measurement` (ADR 0009), in either direction, needs a PR that changes
only gates.json and files under docs/.
"""

from __future__ import annotations

import json
import subprocess
import sys

GATES = "docs/benchmark/gates.json"
GATE_KEYS = ("gates", "scenarios", "measurement")


def numbers(node, path=""):
    """Every number under `node`, by its dotted path ($comment and status skipped)."""
    if isinstance(node, dict):
        for k, v in node.items():
            if not k.startswith("$"):
                yield from numbers(v, f"{path}.{k}" if path else k)
    elif isinstance(node, (int, float)) and not isinstance(node, bool):
        yield path, float(node)


def loosened(base: dict, head: dict) -> list[str]:
    old = dict(numbers(base.get("budgets", {})))
    new = dict(numbers(head.get("budgets", {})))
    out = []
    for path, value in old.items():
        if path not in new:
            out.append(f"budgets.{path}: removed (was {value:g})")
        elif new[path] > value:
            out.append(f"budgets.{path}: {value:g} -> {new[path]:g}")
    return out


def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__, file=sys.stderr)
        return 2
    base_ref = sys.argv[1]
    base = json.loads(subprocess.run(["git", "show", f"{base_ref}:{GATES}"], check=True, capture_output=True, text=True, encoding="utf-8").stdout)
    with open(GATES, encoding="utf-8") as f:
        head = json.load(f)
    changed = subprocess.run(["git", "diff", "--name-only", base_ref, "--"], check=True, capture_output=True, text=True, encoding="utf-8").stdout.split()
    gates = [k for k in GATE_KEYS if base.get(k) != head.get(k)]
    if gates:
        code = [f for f in changed if f != GATES and not f.startswith("docs/")]
        print("ADR 0009: this PR changes " + ", ".join(gates) + " of gates.json")
        if code:
            print("::error::a release gate changes only by a PR of its own (gates.json and docs/); this one also changes:\n  " + "\n  ".join(code))
            return 1
    loose = loosened(base, head)
    if not loose:
        print("rule 11: no budget loosened")
        return 0
    others = [f for f in changed if f != GATES]
    print("rule 11: this PR loosens budgets:\n  " + "\n  ".join(loose))
    if others:
        print("::error::a budget is loosened only by a PR of its own; this one also changes:\n  " + "\n  ".join(others))
        return 1
    print("rule 11: the PR changes gates.json only, as the rule asks")
    return 0


if __name__ == "__main__":
    sys.exit(main())
