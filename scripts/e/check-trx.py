#!/usr/bin/env python3
"""Rule 13 (ADR 0006): a test run is green only if tests actually ran.

Usage: check-trx.py <dir with .trx files> <test assembly name>...

Fails when a named test assembly has no TRX file, when any TRX reports zero executed tests, or when
any TRX reports failures. A skipped-only run is a failure: "no platform" must not read as green.
"""
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def main() -> int:
    if len(sys.argv) < 3:
        print(__doc__)
        return 2
    root = Path(sys.argv[1])
    expected = sys.argv[2:]
    files = sorted(root.glob("**/*.trx"))
    seen: dict[str, tuple[int, int, int]] = {}
    for f in files:
        tree = ET.parse(f)
        counters = tree.find(".//t:ResultSummary/t:Counters", NS)
        storage = {u.get("storage", "") for u in tree.findall(".//t:UnitTest", NS)}
        name = next((Path(s).stem for s in storage if s), f.stem)
        executed = int(counters.get("executed", "0")) if counters is not None else 0
        passed = int(counters.get("passed", "0")) if counters is not None else 0
        failed = int(counters.get("failed", "0")) if counters is not None else 0
        seen[name.lower()] = (executed, passed, failed)
        print(f"{name}: executed {executed}, passed {passed}, failed {failed}")

    problems = []
    for name in expected:
        got = seen.get(name.lower())
        if got is None:
            problems.append(f"{name}: no TRX file (the project did not run)")
        elif got[0] == 0 or got[1] == 0:
            problems.append(f"{name}: no test was executed")
        elif got[2] > 0:
            problems.append(f"{name}: {got[2]} failed")
    for p in problems:
        print(f"::error::rule 13: {p}")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
