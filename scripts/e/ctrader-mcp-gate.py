#!/usr/bin/env python3
"""Phase 3 gate through MCP: cTrader scenarios S05 and S11 the way an agent drives them, over `pantomima-driver mcp`.

    python scripts/e/ctrader-mcp-gate.py --pid PID [--out results.json] -- DRIVER [ARGS...]

Read-only, like the C# suite (clients/dotnet-e/tests/Pantomima.Client.CTrader): it attaches to a running cTrader,
stops unless the top-right account is the pinned demo account (--account or PANTOMIMA_CTRADER_ACCOUNT, see
docs/ctrader-stand.md), checks it again before every click or key older than 20 s, never clicks a control that trades
(DENY) or the account selector, and puts the chart period back.

- S05 (C229131): Sell and Buy prices of a visible chart read as numbers from the MCP snapshot text, Buy >= Sell.
- S11 (C219419): the period of one chart, picked by its symbol (within + has), changes from the chart's own list and is
  restored. The toolbar's quick periods act on the active chart, so they are never used.

Behaviour scenarios (clients/dotnet-e/tests/Pantomima.Client.CTrader/BEHAVIOURS.md), with --scenarios S16,S18,S23:

- S16 strict: a click on the period button without within fails with the candidates, each with a selector that
  picks it alone; nothing is clicked (the period list stays closed).
- S18 cancel: a 30 s locator_expect is cancelled by notifications/cancelled after 300 ms; the next tool answers at once.
- S23 popup: a chart's symbol button (pointer) opens the symbol list popup; it is read and closed by Escape.
"""
import argparse
import json
import re
import subprocess
import sys
import threading
import time

import ctrader_account

DENY = {
    "SellButton_AId", "BuyButton_AId", "SellLimitButton_AId", "BuyLimitButton_AId", "ClosePositionButton_AId",
    "CloseAllPositionsButton_AId", "ReversePositionButton_AId", "DoublePositionButton_AId", "CancelPendingOrderButton_AId",
    "TradeWatchModifyOrderOrPosition_AId", "PendingOrder_AId", "PlaceOrderButton_AId", "CreateOrderButton_AId",
    "Button_PlaceOrder_AId",
}
CHART = "cTrader.ViewModels.Charts.Detached.Container.ChartContainerViewModel"
LINE = re.compile(r'^(?P<indent> *)- (?P<role>\S+)(?: "(?P<name>(?:[^"\\]|\\.)*)")?(?P<rest>.*)$')


class Node:
    def __init__(self, depth, role, name, attrs):
        self.depth, self.role, self.name, self.attrs, self.children = depth, role, name, attrs, []

    @property
    def test_id(self):
        return self.attrs.get("testId")

    @property
    def offscreen(self):
        return "offscreen" in self.attrs

    def all(self):
        yield self
        for c in self.children:
            yield from c.all()


def parse(text):
    """The MCP snapshot text (indented `- role "name" [k=v] [flag]`) as a forest."""
    roots, stack = [], []
    for line in text.splitlines():
        m = LINE.match(line)
        if not m:
            continue
        attrs = {}
        for a in re.findall(r"\[([^\]]*)\]", m["rest"]):
            k, _, v = a.partition("=")
            attrs[k] = v if _ else True
        n = Node(len(m["indent"]) // 2, m["role"], (m["name"] or "").replace('\\"', '"'), attrs)
        while stack and stack[-1].depth >= n.depth:
            stack.pop()
        (stack[-1].children if stack else roots).append(n)
        stack.append(n)
    return roots


def nodes(forest):
    for r in forest:
        yield from r.all()


def money(text):
    s = re.sub(r"[^0-9.\-]", "", text or "")
    try:
        return float(s)
    except ValueError:
        return None


class Mcp:
    def __init__(self, cmd):
        self.p = subprocess.Popen(cmd + ["mcp"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                  text=True, encoding="utf-8")
        self.stderr = []
        threading.Thread(target=lambda: self.stderr.extend(self.p.stderr), daemon=True).start()
        self.next = 0
        self.calls = []
        self.guard = None  # called before every action; raises SystemExit when the account is not the pinned demo

    def request(self, method, params):
        self.next += 1
        self.p.stdin.write(json.dumps({"jsonrpc": "2.0", "id": self.next, "method": method, "params": params}) + "\n")
        self.p.stdin.flush()
        while True:
            line = self.p.stdout.readline()
            if not line:
                raise SystemExit(f"the driver closed stdout; stderr:\n{''.join(self.stderr)}")
            msg = json.loads(line)
            if msg.get("id") == self.next:
                if "error" in msg:
                    raise RuntimeError(f"{method}: {msg['error']}")
                return msg["result"]

    ACTS = ("locator_click", "locator_press", "locator_fill", "locator_focus", "keyboard_press", "keyboard_type",
            "ref_click", "ref_fill")

    def tool(self, name, args):
        sel = args.get("selector") or {}
        if name in self.ACTS and sel.get("testId") in DENY:
            raise SystemExit(f"refused: {name} on {sel['testId']} trades; the gate is read-only")
        if name in self.ACTS and sel.get("testId") in ctrader_account.ACCOUNT_CONTROLS:
            raise SystemExit(f"refused: {name} on {sel['testId']}: the stand stays on its pinned demo account")
        if name in self.ACTS and self.guard:
            self.guard()
        t0 = time.perf_counter()
        r = self.request("tools/call", {"name": name, "arguments": args})
        ms = (time.perf_counter() - t0) * 1000
        text = "".join(c.get("text", "") for c in r.get("content", []))
        self.calls.append({"tool": name, "ms": round(ms, 1), "error": bool(r.get("isError"))})
        if r.get("isError"):
            raise RuntimeError(f"{name} failed: {text}")
        return text

    def send(self, msg):
        self.p.stdin.write(json.dumps(msg) + "\n")
        self.p.stdin.flush()

    def cancelled_call(self, name, args, after_s):
        """Starts a tool call, cancels it after `after_s` with notifications/cancelled; returns (seconds to the
        cancel, seconds until the server answered the call or 0 when it sent nothing within 5 s)."""
        self.next += 1
        rid = self.next
        t0 = time.perf_counter()
        self.send({"jsonrpc": "2.0", "id": rid, "method": "tools/call", "params": {"name": name, "arguments": args}})
        time.sleep(after_s)
        self.send({"jsonrpc": "2.0", "method": "notifications/cancelled", "params": {"requestId": rid, "reason": "S18"}})
        return rid, time.perf_counter() - t0

    def close(self):
        self.p.stdin.close()
        self.p.wait(timeout=10)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--pid", type=int, required=True)
    ap.add_argument("--out", default="ctrader-mcp-gate.json")
    ap.add_argument("--scenarios", default="S05,S11", help="comma-separated: S05, S11, S16, S18, S23")
    ap.add_argument("--account", default=ctrader_account.pin_from_environment(),
                    help="the demo account number the stand is pinned to (default: $PANTOMIMA_CTRADER_ACCOUNT)")
    ap.add_argument("driver", nargs=argparse.REMAINDER)
    a = ap.parse_args()
    cmd = [c for c in a.driver if c != "--"]
    mcp = Mcp(cmd)
    results = {"scenarios": []}
    try:
        init = mcp.request("initialize", {"protocolVersion": "2025-06-18", "capabilities": {},
                                          "clientInfo": {"name": "ctrader-mcp-gate", "version": "1"}})
        mcp.p.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
        mcp.p.stdin.flush()
        results["server"] = init.get("serverInfo")
        app = json.loads(mcp.tool("app_attach", {"pid": a.pid}))["appId"]

        def snap():
            return parse(mcp.tool("snapshot", {"appId": app, "maxNodes": 50000}))

        def check():
            forest = snap()
            seen = ctrader_account.read(lambda i: [n.name for n in nodes(forest) if n.test_id == i])
            refusal = ctrader_account.refusal(seen, a.account)
            if refusal:
                raise SystemExit(f"{refusal}: nothing is clicked")
            checked[0] = time.monotonic()
            return seen

        checked = [0.0]
        seen = check()
        results["accountType"], results["account"] = seen[0], ctrader_account.mask(seen[1])

        def guard():
            if time.monotonic() - checked[0] > 20:
                check()

        mcp.guard = guard

        def run(sid, title, body):
            t0 = time.perf_counter()
            row = {"id": sid, "title": title}
            try:
                row.update(body() or {})
                row["outcome"] = "pass"
            except (AssertionError, RuntimeError) as e:
                row["outcome"], row["error"] = "fail", str(e)
            row["seconds"] = round(time.perf_counter() - t0, 3)
            results["scenarios"].append(row)
            print(f"{row['outcome']} {sid} {row['seconds']}s {row.get('error', '')}")

        def s05():
            t = snap()

            def price(button):
                for b in nodes(t):
                    if b.test_id == button and not b.offscreen:
                        p = money("".join(c.name for c in b.children
                                          if c.test_id == "Charts_QuickTrade_ChartQuickTradeButtonsStyles__TextBlock_QuickTradeViewModel_AId"))
                        if p is not None:
                            return p
                return None
            sell, buy = price("SellButton_AId"), price("BuyButton_AId")
            assert sell is not None and buy is not None, f"Sell {sell}, Buy {buy}"
            assert buy >= sell, f"Buy {buy} < Sell {sell}"
            return {"sell": sell, "buy": buy}

        def s11():
            def charts(t):
                return [c for c in nodes(t) if c.name == CHART and not c.offscreen]

            def symbol_of(c):
                return next((x.name for x in c.all() if x.test_id == "SymbolSelectorControlTextBlock_AId" and x.name), None)

            def frame(t, sym):
                for c in charts(t):
                    if symbol_of(c) == sym:
                        letter = next((x.name for x in c.all() if x.test_id == "LetterChartFrame_AId"), None)
                        number = next((x.name for x in c.all() if x.test_id == "NumericChartFrame_AId"), None)
                        return (letter, number)
                return (None, None)

            def label(l, n):
                if l == "m":
                    return "1 minute" if n == "1" else f"{n} minutes"
                if l == "h":
                    return "1 hour" if n == "1" else f"{n} hours"
                return None

            t = snap()
            sym = next((s for s in (symbol_of(c) for c in charts(t)) if s), None)
            assert sym, "a chart symbol"
            orig = frame(t, sym)
            if label(*orig) is None:
                return {"skipped": f"{sym} on {orig}, its list cannot restore it"}
            target = ("m", "15") if orig == ("h", "1") else ("h", "1")
            button = {"testId": "TimeframeSelectorButton_AId",
                      "within": {"name": CHART, "has": {"testId": "SymbolSelectorControlTextBlock_AId", "name": sym}}}

            def pick(l, n):
                if any(x.test_id == "TimeframeSelectorButton_AId" and "checked" in x.attrs
                       for c in charts(snap()) if symbol_of(c) == sym for x in c.all()):
                    mcp.tool("locator_click", {"appId": app, "selector": button, "via": "pointer", "timeoutMs": 5000})
                mcp.tool("locator_click", {"appId": app, "selector": button, "via": "pointer", "timeoutMs": 5000})
                mcp.tool("locator_expect", {"appId": app, "selector": {"testId": "StandartTimeframe_AId"}, "condition": "visible", "timeoutMs": 5000})
                mcp.tool("locator_click", {"appId": app, "timeoutMs": 5000, "selector": {
                    "testId": "ChangeFrameButton", "name": label(l, n), "within": {"testId": "StandartTimeframe_AId"}}})
                end = time.time() + 10
                while time.time() < end:
                    if frame(snap(), sym) == (l, n):
                        return True
                    time.sleep(0.2)
                return False

            try:
                assert pick(*target), f"{sym}: period did not become {target}"
            finally:
                restored = pick(*orig)
                try:
                    mcp.tool("keyboard_press", {"appId": app, "key": "Escape"})
                except RuntimeError:
                    pass
                assert restored, f"{sym}: period not restored to {orig}"
            return {"symbol": sym, "period": "".join(orig), "via": "chart list"}

        def s16():
            t = snap()
            shown = [x for x in nodes(t) if x.test_id == "TimeframeSelectorButton_AId" and not x.offscreen]
            assert len(shown) >= 2, f"{len(shown)} visible period buttons; two charts needed"
            try:
                mcp.tool("locator_click", {"appId": app, "selector": {"testId": "TimeframeSelectorButton_AId"}, "timeoutMs": 5000})
            except RuntimeError as e:
                text = str(e)
                assert "strict" in text, f"not a strict error: {text[:300]}"
                listed = text.count("TimeframeSelectorButton_AId")
                assert listed >= 2, f"candidates in the error: {listed}"
            else:
                raise AssertionError("the ambiguous click went through")
            after = snap()
            assert not any(x.test_id == "StandartTimeframe_AId" and not x.offscreen for x in nodes(after)), "the period list opened"
            return {"candidatesMentioned": listed}

        def s18():
            rid, cancel_s = mcp.cancelled_call("locator_expect", {"appId": app, "selector": {"testId": "PantomimaNoSuchControl_AId"},
                                                                  "condition": "visible", "timeoutMs": 30000}, 0.3)
            t0 = time.perf_counter()
            mcp.tool("locator_count", {"appId": app, "selector": {"testId": "TradeTab_AId"}})
            next_s = time.perf_counter() - t0
            assert next_s < 3, f"the next call took {next_s:.1f} s: the cancelled wait held it"
            return {"cancelSentAfterS": round(cancel_s, 3), "nextCallS": round(next_s, 3)}

        def s23():
            t = snap()
            sym = next((x.name for c in nodes(t) if c.name == CHART and not c.offscreen for x in c.all()
                        if x.test_id == "SymbolSelectorControlTextBlock_AId" and x.name), None)
            assert sym, "a chart symbol"
            button = {"testId": "SymbolSelectorControlButton_AId",
                      "within": {"name": CHART, "has": {"testId": "SymbolSelectorControlTextBlock_AId", "name": sym}}}
            mcp.tool("locator_click", {"appId": app, "selector": button, "via": "pointer", "timeoutMs": 5000})
            try:
                mcp.tool("locator_expect", {"appId": app, "selector": {"testId": "SymbolSelectorTextBox_AId"}, "condition": "visible", "timeoutMs": 5000})
                names = [x.name for x in nodes(snap()) if x.test_id == "LightSymbolName_AId" and not x.offscreen]
                assert len(names) >= 3 and sym in names, f"popup symbols: {names}"
            finally:
                mcp.tool("locator_press", {"appId": app, "selector": {"testId": "SymbolSelectorTextBox_AId"}, "key": "Escape", "timeoutMs": 5000})
                mcp.tool("locator_expect", {"appId": app, "selector": {"testId": "SymbolSelectorTextBox_AId"}, "condition": "hidden", "timeoutMs": 5000})
            return {"symbol": sym, "popupSymbols": len(names)}

        table = {
            "S05": ("C229131", "S05 Sell and Buy prices read as numbers (no order)", s05),
            "S11": ("C219419", "S11 change the chart period from its own list, then restore", s11),
            "S16": ("S16", "S16 strict: an ambiguous click fails with candidates, nothing clicked", s16),
            "S18": ("S18", "S18 cancel: a 30 s expect cancelled after 300 ms, the next call answers", s18),
            "S23": ("S23", "S23 popup: the chart's symbol list opens, is read and closes", s23),
        }
        for key in a.scenarios.split(","):
            run(*table[key.strip()])
    finally:
        results["calls"] = mcp.calls
        results["stderrTail"] = "".join(mcp.stderr)[-2000:]
        with open(a.out, "w", encoding="utf-8") as f:
            json.dump(results, f, indent=2, ensure_ascii=False)
        try:
            mcp.close()
        except Exception:
            pass
    return 0 if all(s["outcome"] == "pass" for s in results["scenarios"]) else 1


if __name__ == "__main__":
    sys.exit(main())
