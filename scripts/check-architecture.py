#!/usr/bin/env python3
"""Check the module boundaries in ARCHITECTURE.md.

Rust: which workspace crates each crate may depend on (from `cargo metadata`).
TypeScript: the CLI, MCP server and assertions use the public `pantomima` API only.

Run from the repository root: `python3 scripts/check-architecture.py`.
"""

import json
import pathlib
import re
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent

# Workspace crates each crate may depend on (normal and build dependencies).
# Dev-dependencies are free: tests may pull in the mock backend, for example.
ALLOWED = {
    "pantomima-protocol": set(),
    "pantomima-core": {"pantomima-protocol"},
    "pantomima-driver": None,  # the composition root may use anything
}
BACKEND_ALLOWED = {"pantomima-core", "pantomima-protocol"}

# Front ends built on the TS client.
TS_SURFACES = ["packages/cli/src", "packages/mcp/src", "packages/test/src"]
TS_FORBIDDEN = [
    (re.compile(r"""from\s+['"](\.\./)+pantomima/"""), "imports the TS client by relative path"),
    (re.compile(r"""from\s+['"]pantomima/(src|dist)/"""), "imports TS client internals"),
    (re.compile(r"pantomima-driver"), "talks to the driver directly"),
    (re.compile(r"""['"]jsonrpc['"]"""), "speaks JSON-RPC directly"),
]


def rust_problems():
    meta = json.loads(
        subprocess.run(
            ["cargo", "metadata", "--format-version", "1", "--no-deps"],
            cwd=ROOT, check=True, capture_output=True, text=True,
        ).stdout
    )
    workspace = {p["name"] for p in meta["packages"]}
    for pkg in meta["packages"]:
        name = pkg["name"]
        if name.startswith("pantomima-backend-"):
            allowed = BACKEND_ALLOWED
        elif name in ALLOWED:
            allowed = ALLOWED[name]
        else:
            yield f"{name}: new crate; add its allowed dependencies to scripts/check-architecture.py and ARCHITECTURE.md"
            continue
        if allowed is None:
            continue
        for dep in pkg["dependencies"]:
            if dep["name"] in workspace and dep.get("kind") != "dev" and dep["name"] not in allowed:
                yield f"{name} depends on {dep['name']}; allowed: {', '.join(sorted(allowed)) or 'no workspace crates'}"


def ts_problems():
    for surface in TS_SURFACES:
        for path in sorted((ROOT / surface).rglob("*.ts")):
            text = path.read_text(encoding="utf-8")
            for pattern, why in TS_FORBIDDEN:
                for m in pattern.finditer(text):
                    line = text.count("\n", 0, m.start()) + 1
                    yield f"{path.relative_to(ROOT)}:{line} {why}; use the public `pantomima` API"


def main():
    problems = list(rust_problems()) + list(ts_problems())
    for p in problems:
        print(f"architecture: {p}", file=sys.stderr)
    if problems:
        print("See ARCHITECTURE.md (Modules and their jobs).", file=sys.stderr)
        return 1
    print("architecture: module boundaries OK")
    return 0


if __name__ == "__main__":
    sys.exit(main())
