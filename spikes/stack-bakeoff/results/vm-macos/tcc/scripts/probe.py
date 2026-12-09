#!/usr/bin/python3 -I
# probe.py <driver> <tag> [mode=rpc|mcp]: starts the driver as a child, attaches to Finder, takes a snapshot,
# writes one result line to ~/tcc/out/<tag>.txt. Also records who the responsible process is.
import json, os, subprocess, sys, time
drv, tag = sys.argv[1], sys.argv[2]
mode = sys.argv[3] if len(sys.argv) > 3 else "rpc"
out = os.path.expanduser(f"~/tcc/out/{tag}.txt"); os.makedirs(os.path.dirname(out), exist_ok=True)
finder = subprocess.check_output(["pgrep", "-x", "Finder"], text=True).split()[0]
p = subprocess.Popen([drv, mode], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
def call(i, method, params):
    p.stdin.write(json.dumps({"jsonrpc": "2.0", "id": i, "method": method, "params": params}) + "\n"); p.stdin.flush()
    return json.loads(p.stdout.readline())
res = {}
try:
    if mode == "rpc":
        a = call(1, "app.attach", {"pid": int(finder)})
        res["attach"] = a.get("result") or a.get("error")
        if "result" in a:
            s = call(2, "snapshot", {"appId": a["result"]["appId"], "depth": 3})
            res["snapshot"] = {"nodeCount": s["result"]["nodeCount"]} if "result" in s else s.get("error")
    else:
        i = call(1, "initialize", {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "tcc-probe", "version": "1"}})
        p.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n"); p.stdin.flush()
        # MCP has launch only; launch TextEdit and snapshot it.
        l = call(2, "tools/call", {"name": "launch", "arguments": {"path": "/System/Applications/Calculator.app"}})
        txt = l.get("result", {}).get("content", [{}])[0].get("text", "") if "result" in l else json.dumps(l.get("error"))
        res["launch"] = txt[:200]
        import re
        m = re.search(r'(app[-_A-Za-z0-9:]*\d+|[A-Za-z0-9_-]+)', txt)
        appid = None
        try: appid = json.loads(txt).get("appId")
        except Exception:
            m = re.search(r'appId\W+([A-Za-z0-9_:-]+)', txt); appid = m.group(1) if m else None
        if appid:
            s = call(3, "tools/call", {"name": "snapshot", "arguments": {"appId": appid}})
            st = s.get("result", {}).get("content", [{}])[0].get("text", "") if "result" in s else json.dumps(s.get("error"))
            res["snapshot"] = {"isError": s.get("result", {}).get("isError"), "chars": len(st), "head": st[:160]}
except Exception as e:
    res["exception"] = repr(e)
p.stdin.close()
try: p.wait(10)
except Exception: p.kill()
res["stderr"] = p.stderr.read()[-300:]
res["probe_pid"], res["driver_pid"], res["ppid"] = os.getpid(), p.pid, os.getppid()
open(out, "w").write(json.dumps(res) + "\n")
print(json.dumps(res))
