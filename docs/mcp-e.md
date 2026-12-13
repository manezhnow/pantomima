# MCP server and socket transport (Pantomima E, phase 3)

ADR 0006, "Входной порт и сессии". The driver serves the same engine three ways:

| Command | stdio | socket |
| --- | --- | --- |
| `pantomima-driver` (or `rpc`) | JSON-RPC | — |
| `pantomima-driver --socket PATH` | JSON-RPC | JSON-RPC, any number of clients |
| `pantomima-driver mcp [--socket PATH]` | MCP (official C# SDK) | JSON-RPC |

The process lives as long as its stdin. Apps belong to the driver (every client sees them, the driver
closes the ones it launched when it ends); snapshot refs belong to the client that took the snapshot:
one session per JSON-RPC connection and per MCP session. Calls from all clients take turns on the
engine.

For Claude Code: `claude mcp add pantomima -- /path/to/pantomima-driver mcp`.

## Cancellation

`{"jsonrpc":"2.0","method":"$/cancel","params":{"id":N}}` cancels request N of the same connection. A
running call stops before its next OS call (a call into UIA or AX is never cut midway); a queued one
is not started. Both answer `-32800` with `data.kind` `cancelled`. A socket client that hangs up
cancels its open requests; on stdio, requests sent before stdin closed still finish. MCP's
`notifications/cancelled` cancels the tool call the same way.

## Tools

Built from the protocol registry (`Pantomima.Mcp/McpCatalog.cs`): every method is a tool named with
`_` for `.` (`locator.click` is `locator_click`), its params are the input schema, and it runs through
the same bindings as JSON-RPC (`Pantomima.Rpc.Bindings`). Exceptions are explicit:

- overrides: `snapshot` returns indented text with refs (at most 2000 nodes by default, marked when
  truncated), `window_screenshot` returns an image;
- MCP-only: `ref_click` and `ref_fill` act on a ref of this session's latest snapshot;
- excluded: `driver.stats` (a perf-test instrument).

`McpCatalogTests` fails when a registry method is neither a tool nor excluded with a reason. Not in
0.1.0: record, inspect, codegen. When a selector matches several elements, the tool error lists each
on-screen candidate with a selector that picks it alone (testId, role and name, or the same within a
uniquely named ancestor), computed by the engine on a full read (`Decisions.UniqueSelector`).

CI runs `scripts/e/mcp-smoke.py` on the NativeAOT Windows driver against the WPF scene.

## Clicks: the agent path

ADR 0009 (two paths for the same scenarios): a UI test clicks with the real pointer and types with
real keys, like a user; an agent over MCP acts through the accessibility API and leaves the user's
cursor, focus and foreground alone. So `locator_click` and `ref_click` default to `via: semantic` here,
while JSON-RPC keeps `auto`. An element without a semantic route fails with `no_semantic_route`; the
driver never swaps in a pointer click on its own. The agent may ask for `via: pointer` (or `auto`)
when moving the cursor is acceptable.
