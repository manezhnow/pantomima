#!/usr/bin/env python3
"""The agent path (ADR 0009, gate G15): the 15 cTrader gate scenarios the way an agent drives them, over
`pantomima-driver mcp`, next to the UI-test path of the C# suite (clients/dotnet-e/tests/Pantomima.Client.CTrader).

    python scripts/e/ctrader-mcp-gate.py --pid PID [--out results.json] [--scenarios S01,...] -- DRIVER [ARGS...]

An agent clicks through the semantic route only (locator_click without `via`, the MCP default): no pointer, so the
user's cursor stays put. Where cTrader has no route the driver says no_semantic_route; where its route answers and
does nothing (XT-19738: the side menu's Trade and Algo, the chart's period button) the scenario cannot pass and is
reported `known` with the issue, a fact test: the day it passes, XT-19738 is fixed. Keys need the focus, so S04 and
S15 bring cTrader to the front; every row records whether the foreground and the cursor changed (G7).

Read-only, like the C# suite (clients/dotnet-e/tests/Pantomima.Client.CTrader): it attaches to a running cTrader,
stops unless the top-right account is the pinned demo account (--account or PANTOMIMA_CTRADER_ACCOUNT, see
docs/ctrader-stand.md), checks it again before every click or key older than 20 s, never clicks a control that trades
(DENY) or the account selector, and puts the chart period back.

- S05 (C229131): Sell and Buy prices of a visible chart read as numbers from the MCP snapshot text, Buy >= Sell.
- S11 (C219419): the period of one chart, picked by its symbol (within + has), changes from the chart's own list and is
  restored. The toolbar's quick periods act on the active chart, so they are never used.
- S01-S04, S06-S10, S12-S15: as in GateScenarios.cs, read from the snapshot text; S12 compares the mean luminance of
  window_screenshot.

Behaviour scenarios (clients/dotnet-e/tests/Pantomima.Client.CTrader/BEHAVIOURS.md), with --scenarios S16,S18,S23:

- S16 strict: a click on the period button without within fails with the candidates, each with a selector that
  picks it alone; nothing is clicked (the period list stays closed).
- S18 cancel: a 30 s locator_expect is cancelled by notifications/cancelled after 300 ms; the next tool answers at once.
- S23 popup: a chart's symbol button (pointer) opens the symbol list popup; it is read and closed by Escape.
"""
import argparse
import base64
import json
import re
import struct
import zlib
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
# Scenarios the agent path cannot pass until cTrader fixes its accessibility routes (ADR 0009): fact tests.
KNOWN = {"S02": "XT-19738", "S11": "XT-19738", "S13": "XT-19738"}


class Blocked(Exception):
    """The stand lacks what the scenario reads (S07 without an open position): neither a pass nor a fail."""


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


def luminance(png):
    """Mean luminance, 0..255, of window_screenshot's PNG: RGBA, 8 bits, every row with filter 0 (Pantomima.Ports
    PngEncoder writes no other), sampled at every 4th pixel of every 4th row."""
    assert png[:8] == b"\x89PNG\r\n\x1a\n", "not a PNG"
    pos, idat = 8, b""
    while pos < len(png):
        n, kind = struct.unpack(">I4s", png[pos:pos + 8])
        data = png[pos + 8:pos + 8 + n]
        if kind == b"IHDR":
            width, height, depth, color = struct.unpack(">IIBB", data[:10])
            assert (depth, color) == (8, 6), f"PNG depth {depth}, colour type {color}: not the driver's RGBA"
        elif kind == b"IDAT":
            idat += data
        pos += 12 + n
    raw, stride = zlib.decompress(idat), width * 4 + 1
    total, count = 0.0, 0
    for y in range(0, height, 4):
        row = raw[y * stride:(y + 1) * stride]
        assert row[0] == 0, f"row {y} has PNG filter {row[0]}"
        r, g, b = row[1::16], row[2::16], row[3::16]
        total += 0.299 * sum(r) + 0.587 * sum(g) + 0.114 * sum(b)
        count += len(r)
    return total / max(count, 1)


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
        self.content = r.get("content", [])
        text = "".join(c.get("text", "") for c in self.content)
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
    ap.add_argument("--scenarios", default=",".join(f"S{i:02}" for i in range(1, 16)),
                    help="comma-separated, default S01-S15 (G15); also S16, S18, S23")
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

        def foreground():
            return json.loads(mcp.tool("system_foreground", {}))

        def back_to_trade():
            # As the C# suite's tear-down, by the semantic route: Watchlists and Positions. Trade itself is not clicked:
            # its Invoke does nothing (XT-19738), and no scenario here can leave Trade.
            for tab in ("MarketWatchWatchlistTab_AId", "PositionsTab_AId"):
                try:
                    mcp.tool("locator_click", {"appId": app, "selector": {"testId": tab}, "timeoutMs": 5000})
                except RuntimeError as e:
                    print(f"teardown: {e}")

        def run(sid, title, body, known=None):
            before = foreground()
            t0 = time.perf_counter()
            row = {"id": sid, "title": title}
            try:
                row.update(body() or {})
                row["outcome"] = "pass"
                if known:
                    row["note"] = f"passes on the agent path: {known} looks fixed, drop it from KNOWN"
            except Blocked as e:
                row["outcome"], row["error"] = "blocked", str(e)
            except (AssertionError, RuntimeError) as e:
                row["outcome"], row["error"] = ("known" if known else "fail"), str(e)
                if known:
                    row["issue"] = known
            row["seconds"] = round(time.perf_counter() - t0, 3)
            back_to_trade()
            after = foreground()
            row["foregroundBefore"], row["foregroundAfter"] = f"{before['pid']} {before['title']}", f"{after['pid']} {after['title']}"
            row["focusStolen"] = before["pid"] != after["pid"]
            row["cursorMoved"] = (before["cursorX"], before["cursorY"]) != (after["cursorX"], after["cursorY"])
            results["scenarios"].append(row)
            print(f"{row['outcome']} {sid} {row['seconds']}s {row.get('error', '')}")

        def click(test_id, name=None, timeout=5000):
            sel = {"testId": test_id} if name is None else {"testId": test_id, "name": name}
            return json.loads(mcp.tool("locator_click", {"appId": app, "selector": sel, "timeoutMs": timeout}))

        def expect(test_id, condition, expected=None, timeout=5000):
            args = {"appId": app, "selector": {"testId": test_id}, "condition": condition, "timeoutMs": timeout}
            if expected is not None:
                args["expected"] = expected
            mcp.tool("locator_expect", args)

        def until(ok, timeout=5.0):
            """Snapshots until ok(tree) holds or the timeout passes; the last tree."""
            end = time.monotonic() + timeout
            while True:
                t = snap()
                if ok(t) or time.monotonic() >= end:
                    return t
                time.sleep(0.1)

        def by_id(t, test_id):
            return [n for n in nodes(t) if n.test_id == test_id]

        def shown(t, test_id):
            return [n for n in by_id(t, test_id) if not n.offscreen]

        def text(t, test_id):
            return next((n.name or n.attrs.get("value") for n in by_id(t, test_id) if n.name or n.attrs.get("value")), None)

        def tab_count(t, tab):
            return int(next((c.name for n in by_id(t, tab)[:1] for c in n.children
                             if c.test_id == "Resources_CTraderDictionary__TextBlock_Number_AId"), None) or 0)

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
            syms = [s for s in (symbol_of(c) for c in charts(t)) if s]
            assert syms, "a chart symbol"
            # Only a chart on a minutes or hours period: the list's Standard group can put it back (as in the C# S11).
            sym = next((s for s in syms if label(*frame(t, s)) is not None), None)
            if sym is None:
                raise Blocked(f"no chart on a minutes or hours period ({', '.join(f'{s} {frame(t, s)}' for s in syms)}): nothing to restore to")
            orig = frame(t, sym)
            target = ("m", "15") if orig == ("h", "1") else ("h", "1")
            button = {"testId": "TimeframeSelectorButton_AId",
                      "within": {"name": CHART, "has": {"testId": "SymbolSelectorControlTextBlock_AId", "name": sym}}}

            def pick(l, n):
                if any(x.test_id == "TimeframeSelectorButton_AId" and "checked" in x.attrs
                       for c in charts(snap()) if symbol_of(c) == sym for x in c.all()):
                    mcp.tool("locator_click", {"appId": app, "selector": button, "timeoutMs": 5000})
                mcp.tool("locator_click", {"appId": app, "selector": button, "timeoutMs": 5000})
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

        def s01():
            t = snap()
            kind, number = ctrader_account.type_of(text(t, ctrader_account.TYPE_ID)), text(t, ctrader_account.NUMBER_ID)
            details = money((text(t, "CTraderAccountDetailsTextBlock_AId") or "").split("•")[0])
            assert kind == "Demo", f"account type {kind}"
            assert number, "account number"
            assert details is not None, "balance in the account selector"
            return {"balance": details}

        def s02():
            click("AlgoTab_AId")
            expect("PositionsTab_AId", "hidden")

        def s03():
            def hits(t):
                return sum(1 for n in shown(t, "FinderSymbolViewSymbolName_AId") if n.name == "EURUSD")
            before = hits(snap())
            try:
                mcp.tool("locator_fill", {"appId": app, "selector": {"testId": "MarketWatchSearchTextBox_AId"}, "value": "EURUSD", "timeoutMs": 5000})
                expect("MarketWatchSearchTextBox_AId", "text", "EURUSD")
                after = hits(until(lambda t: hits(t) > before))
                assert after > before, f"visible EURUSD rows: {before} -> {after}"
            finally:
                mcp.tool("locator_fill", {"appId": app, "selector": {"testId": "MarketWatchSearchTextBox_AId"}, "value": "", "timeoutMs": 5000})
            return {"rows": after}

        def s04():
            def open_(t):
                # The order window by its title: a "Place order" button alone also matches the side panel's New order
                # in the main window. A closed order window stays in the tree hidden, so offscreen.
                return any(n.role == "window" and n.name.startswith("Place order - ") and not n.offscreen for n in nodes(t))
            click("CreateNewMarketOrderButton_AId")
            try:
                assert open_(until(open_)), "the order window shows Place order"
            finally:
                # Escape needs the focus: the order window has it when it opened in front; otherwise this fails honestly.
                mcp.tool("keyboard_press", {"appId": app, "key": "Escape"})
            assert not open_(until(lambda t: not open_(t))), "Escape closed the order window"

        def s06():
            click("PositionsTab_AId")
            t = until(lambda x: shown(x, "PositionListDataGrid_AId"))
            grids = shown(t, "PositionListDataGrid_AId")
            assert len(grids) == 1, f"{len(grids)} visible position grids"
            headers = {n.name for n in grids[0].all() if n.role != "row"}
            assert {"SL", "TP"} <= headers, "SL and TP column headers"
            n = tab_count(t, "PositionsTab_AId")
            if n > 0:
                assert any(x.role == "row" for x in grids[0].all()), f"the tab says {n} positions; rows in the grid"
            return {"positions": n}

        def s07():
            click("PositionsTab_AId")
            t = snap()
            n = tab_count(t, "PositionsTab_AId")
            if n == 0:
                raise Blocked("no open positions on the demo account; nothing to read")
            closes = len(by_id(t, "ClosePositionButton_AId"))
            assert closes >= n, f"{closes} close buttons for {n} positions"
            return {"positions": n}

        def s08():
            t = snap()
            flat = list(nodes(t))

            def value(label):
                i = next((k for k, x in enumerate(flat) if x.name == label and x.test_id ==
                          "TradeWatch_BalanceLine_BalanceLineElementResources__TextBlockWithAutomationPeerSupport_Label_AId"), None)
                if i is None:
                    return None
                return money(next((x.name for x in flat[i + 1:] if x.test_id ==
                                   "TradeWatch_BalanceLine_BalanceLineTextElement__TextBlockWithAutomationPeerSupport_Value_AId"), None))
            balance, equity = value("Balance"), value("Equity")
            selector = money((text(t, "CTraderAccountDetailsTextBlock_AId") or "").split("•")[0])
            assert balance is not None and equity is not None, f"Balance {balance}, Equity {equity}"
            assert selector == balance, f"the account selector shows {selector}, Balance {balance}"
            return {"balance": balance, "equity": equity}

        def s09():
            click("HistoryTab_AId")

            def rows(t):
                return sum(1 for g in shown(t, "DealListDataGrid_AId") for r in g.all() if r.role == "row" and not r.offscreen)
            n = rows(until(lambda t: rows(t) > 0))
            assert n > 0, "visible rows in the History grid"
            return {"rows": n}

        def s10():
            t = snap()
            sell = next(iter(shown(t, "SellLimitButton_AId")), None)
            assert sell is not None, "a visible Sell limit control"
            assert shown(t, "BuyLimitButton_AId"), "a visible Buy limit control"
            lots = next((x.name for x in sell.all() if "Lots" in (x.name or "")), None)
            assert (money(lots) or 0) > 0, f"volume on the limit button: {lots!r}"
            return {"lots": lots}

        def s12():
            def lum():
                mcp.tool("window_screenshot", {"appId": app})
                png = next(c for c in mcp.content if c.get("type") == "image")
                return luminance(base64.b64decode(png["data"]))
            before = lum()
            click("SwitchThemeButton_AId")
            after = before
            try:
                for _ in range(10):
                    if abs(after - before) >= 20:
                        break
                    time.sleep(0.2)
                    after = lum()
                assert abs(after - before) >= 20, f"mean luminance {before:.0f} -> {after:.0f}"
            finally:
                click("SwitchThemeButton_AId")
            return {"luminance": [round(before), round(after)]}

        def s13():
            click("AlgoTab_AId")
            expect("PositionsTab_AId", "hidden")
            t = until(lambda x: shown(x, "RootWebArea") and not shown(x, "PositionsTab_AId"))
            assert shown(t, "RootWebArea"), "a visible web root in Algo"

        forex = "Forex (Spot)"

        def s14():
            def header(t):
                return any(n.name == forex for n in shown(t, "WatchlistToggleButton_AId"))

            def opened(t):
                return sum(1 for n in by_id(t, "WatchlistToggleButton_AId") if n.name == forex and "checked" in n.attrs)
            click("MarketWatchAllSymbolsTab_AId")
            t = until(header)
            assert header(t), f"no visible '{forex}' under All symbols"
            closed = opened(t)
            click("WatchlistToggleButton_AId", forex)
            try:
                assert opened(until(lambda x: opened(x) > closed)) > closed, f"{forex} is expanded"
            finally:
                click("WatchlistToggleButton_AId", forex)
            assert opened(until(lambda x: opened(x) == closed)) == closed, f"{forex} is collapsed again"

        def s15():
            def toggle(t):
                return text(t, "MainWindow_TitleBar_SidebarToggle_AId")
            start = toggle(snap())
            assert start in ("Collapse sidebar", "Expand sidebar"), f"sidebar toggle: {start}"
            flipped = "Expand sidebar" if start == "Collapse sidebar" else "Collapse sidebar"
            # locator_press gives the Positions tab the focus (UIA SetFocus brings cTrader to the front), then presses.
            mcp.tool("locator_press", {"appId": app, "selector": {"testId": "PositionsTab_AId"}, "key": "Control+Q", "timeoutMs": 5000})
            try:
                assert toggle(until(lambda t: toggle(t) == flipped)) == flipped, "Ctrl+Q flipped the sidebar"
            finally:
                if toggle(snap()) == flipped:
                    mcp.tool("keyboard_press", {"appId": app, "key": "Control+Q"})
            assert toggle(until(lambda t: toggle(t) == start)) == start, "Ctrl+Q flipped it back"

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
            "S01": ("C218453", "S01 cTID account is signed in (read-only)", s01),
            "S02": ("C289876", "S02 Trade -> Algo -> Trade", s02),
            "S03": ("C238847", "S03 search a symbol in Market Watch", s03),
            "S04": ("C218710", "S04 order window opens and closes without an order", s04),
            "S05": ("C229131", "S05 Sell and Buy prices read as numbers (no order)", s05),
            "S06": ("C218661", "S06 positions grid has SL/TP columns and rows (no modify)", s06),
            "S07": ("C218664", "S07 close button per position is present (not pressed)", s07),
            "S08": ("C219628", "S08 balance and equity read as numbers", s08),
            "S09": ("SRE_History", "S09 History tab shows rows", s09),
            "S10": ("SRE_LimitViaChart", "S10 chart limit-order controls and volume read (no order)", s10),
            "S11": ("C219419", "S11 change the chart period from its own list, then restore", s11),
            "S12": ("C218896", "S12 switch colour theme, then back", s12),
            "S13": ("C219044", "S13 Algo opens its cBots page", s13),
            "S14": ("C239439", "S14 All symbols: a category expands and collapses", s14),
            "S15": ("C249043", "S15 Ctrl+Q collapses and expands the main menu", s15),
            "S16": ("S16", "S16 strict: an ambiguous click fails with candidates, nothing clicked", s16),
            "S18": ("S18", "S18 cancel: a 30 s expect cancelled after 300 ms, the next call answers", s18),
            "S23": ("S23", "S23 popup: the chart's symbol list opens, is read and closes", s23),
        }
        for key in a.scenarios.split(","):
            run(*table[key.strip()], known=KNOWN.get(key.strip()))
    finally:
        results["calls"] = mcp.calls
        results["stderrTail"] = "".join(mcp.stderr)[-2000:]
        with open(a.out, "w", encoding="utf-8") as f:
            json.dump(results, f, indent=2, ensure_ascii=False)
        try:
            mcp.close()
        except Exception:
            pass
    return 0 if all(s["outcome"] != "fail" for s in results["scenarios"]) else 1


if __name__ == "__main__":
    sys.exit(main())
