#!/usr/bin/env python3
"""Check the module boundaries in ARCHITECTURE.md.

Rust: which workspace crates each crate may depend on (from `cargo metadata`).
TypeScript: the CLI, MCP server and assertions use the public `pantomima` API only.
ADR 0005: the engine reads trees only through `Backend::subtree`, a backend that overrides it
tests the override against `read_subtree`, and backends never parse key chord strings.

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


def non_test(text):
    """The source before its `#[cfg(test)]` module, which by convention comes last."""
    return text.split("#[cfg(test)]", 1)[0]


def adr_0005_problems():
    core = ROOT / "crates/pantomima-core/src"
    for path in sorted(core.rglob("*.rs")):
        # backend.rs defines the default subtree read.
        if path.name == "backend.rs":
            continue
        text = non_test(path.read_text(encoding="utf-8"))
        for m in re.finditer(r"\.children\(", text):
            line = text.count("\n", 0, m.start()) + 1
            # The tracing wrapper forwards `children` to the backend it wraps; that is not a walk.
            if path.name == "trace.rs" and "|b| b.children(node)" in text.splitlines()[line - 1]:
                continue
            yield f"{path.relative_to(ROOT)}:{line} walks the tree with `children`; read it with `Backend::subtree` (ADR 0005)"
    for crate in sorted((ROOT / "crates").glob("pantomima-backend-*")):
        sources = {p: non_test(p.read_text(encoding="utf-8")) for p in sorted((crate / "src").rglob("*.rs"))}
        for path, text in sources.items():
            for m in re.finditer(r"Chord::parse|\.split\('\+'\)", text):
                line = text.count("\n", 0, m.start()) + 1
                yield f"{path.relative_to(ROOT)}:{line} parses a key chord; core parses chords, backends map `Chord` to native keys (ADR 0005)"
        if any(re.search(r"fn subtree\s*\(", t) for t in sources.values()):
            tests = [p.read_text(encoding="utf-8") for p in (crate / "tests").rglob("*.rs")] if (crate / "tests").is_dir() else []
            if not any("read_subtree" in t for t in tests):
                yield f"{crate.name} overrides `subtree` without a test against `read_subtree` in tests/ (ADR 0005)"


def trait_methods(text, header):
    """Names of the `fn`s in the block that starts with `header` (a trait or an impl)."""
    start = text.find(header)
    if start < 0:
        return None
    depth, i = 0, text.index("{", start)
    for j in range(i, len(text)):
        depth += {"{": 1, "}": -1}.get(text[j], 0)
        if depth == 0:
            body = text[i:j]
            break
    # Only the block's own methods: those indented one level.
    return set(re.findall(r"^    fn (\w+)", body, re.M))


def trace_problems():
    """`Traced` must forward every `Backend` method, or a traced run times the trait default
    instead of the backend's override."""
    core = ROOT / "crates/pantomima-core/src"
    trait = trait_methods((core / "backend.rs").read_text(encoding="utf-8"), "pub trait Backend")
    traced = trait_methods(non_test((core / "trace.rs").read_text(encoding="utf-8")), "impl Backend for Traced")
    if trait is None or traced is None:
        yield "cannot find `trait Backend` or `impl Backend for Traced`"
        return
    for name in sorted(trait - traced):
        yield f"crates/pantomima-core/src/trace.rs: `Traced` does not forward `Backend::{name}`; add it so traced runs use the backend's override"


def main():
    problems = list(rust_problems()) + list(ts_problems()) + list(adr_0005_problems()) + list(trace_problems())
    for p in problems:
        print(f"architecture: {p}", file=sys.stderr)
    if problems:
        print("See ARCHITECTURE.md (Modules and their jobs) and docs/adr.", file=sys.stderr)
        return 1
    print("architecture: module boundaries and ADR 0005 rules OK")
    return 0


if __name__ == "__main__":
    sys.exit(main())
