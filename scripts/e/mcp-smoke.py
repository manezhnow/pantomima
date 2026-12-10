#!/usr/bin/env python3
"""MCP smoke test of a driver binary: `pantomima-driver mcp` over stdio, as an agent would use it.

    python3 scripts/e/mcp-smoke.py --app PATH -- DRIVER [ARGS...]

Initializes, lists the tools, launches the app, takes a snapshot, counts buttons by selector, clicks the
given button by its snapshot ref, and closes the app. Exits non-zero with the reason on the first failure. Run on the
NativeAOT driver in CI, so trimming cannot silently break the MCP SDK's serialization.
"""
import argparse
import json
import subprocess
import sys
import threading


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--app", required=True, help="the app to launch (app_launch path)")
    ap.add_argument("--button", default=None, help="testId of a button to click by its snapshot ref (default: click nothing)")
    ap.add_argument("driver", nargs=argparse.REMAINDER)
    a = ap.parse_args()
    cmd = [c for c in a.driver if c != "--"]
    if not cmd:
        ap.error("give the driver command after --")

    p = subprocess.Popen(cmd + ["mcp"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding="utf-8")
    stderr: list[str] = []
    threading.Thread(target=lambda: stderr.extend(p.stderr), daemon=True).start()
    next_id = [0]

    def send(obj):
        p.stdin.write(json.dumps(obj) + "\n")
        p.stdin.flush()

    def request(method, params):
        next_id[0] += 1
        send({"jsonrpc": "2.0", "id": next_id[0], "method": method, "params": params})
        while True:
            line = p.stdout.readline()
            if not line:
                raise SystemExit(f"the driver closed stdout; stderr:\n{''.join(stderr)}")
            msg = json.loads(line)
            if msg.get("id") == next_id[0]:
                if "error" in msg:
                    raise SystemExit(f"{method}: {msg['error']}")
                return msg["result"]

    def tool(name, args):
        r = request("tools/call", {"name": name, "arguments": args})
        text = "".join(c.get("text", "") for c in r.get("content", []))
        if r.get("isError"):
            raise SystemExit(f"{name} failed: {text}")
        print(f"ok {name}")
        return text

    try:
        init = request("initialize", {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "mcp-smoke", "version": "1"}})
        print(f"ok initialize: {init['serverInfo']}")
        send({"jsonrpc": "2.0", "method": "notifications/initialized"})
        names = [t["name"] for t in request("tools/list", {})["tools"]]
        for want in ("app_launch", "snapshot", "locator_click", "locator_count", "ref_click", "app_close"):
            if want not in names:
                raise SystemExit(f"tools/list has no {want}: {names}")
        print(f"ok tools/list: {len(names)} tools")

        app = json.loads(tool("app_launch", {"path": a.app}))["appId"]
        snapshot = tool("snapshot", {"appId": app})
        buttons = [l for l in snapshot.splitlines() if l.lstrip().startswith("- button")]
        if not buttons:
            raise SystemExit(f"no button in the snapshot:\n{snapshot}")
        count = json.loads(tool("locator_count", {"appId": app, "selector": {"role": "button"}}))["count"]
        if count < 1:
            raise SystemExit(f"locator_count found {count} buttons, the snapshot shows {len(buttons)}")
        if a.button:
            line = next((l for l in buttons if f"[testId={a.button}]" in l), None)
            if line is None:
                # Past the snapshot's node limit: the same button by selector (never a random one: it may hang the app).
                tool("locator_click", {"appId": app, "selector": {"testId": a.button}})
            else:
                tool("ref_click", {"appId": app, "ref": line[line.index("[ref=") + 5:line.rindex("]")]})
        tool("app_close", {"appId": app})
    finally:
        p.stdin.close()
        try:
            code = p.wait(timeout=30)
        except subprocess.TimeoutExpired:
            p.kill()
            raise SystemExit("the driver did not exit after stdin closed")
    if code != 0:
        print("".join(stderr), file=sys.stderr)
        raise SystemExit(f"the driver exited with {code}")
    print("mcp smoke: ok")
    return 0


if __name__ == "__main__":
    sys.exit(main())
