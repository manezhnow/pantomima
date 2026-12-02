# @pantomima/mcp

A [Model Context Protocol](https://modelcontextprotocol.io) server that lets AI agents drive
native desktop apps through Pantomima. It speaks MCP over stdio and starts a
`pantomima-driver` on the first tool call.

```console
$ claude mcp add pantomima -- node packages/mcp/dist/src/main.js
$ pantomima-mcp --backend mock --fixture fixtures/notepad.json   # try it without a desktop
```

## Tools

| Tool | What it does |
| --- | --- |
| `desktop_snapshot` | YAML outline of the visible tree with refs (`s1e7`); `scope` keeps it short |
| `desktop_windows` | Top-level windows and dialogs with their pids |
| `desktop_launch` | Start an app, wait for its window, return its pid |
| `desktop_close_app` | Stop an app started with `desktop_launch` |
| `desktop_click` / `desktop_fill` / `desktop_press` | Act on a `target`; `desktop_click` takes `button` and `clickCount` |
| `desktop_hover` / `desktop_scroll` / `desktop_drag` | Pointer gestures: hover, wheel notches, drag onto a `dropTarget` |
| `desktop_wait_for` | Wait for a target to be visible, hidden, attached or detached |
| `desktop_inspect` | Role, name, value, states, bounds and pid of one element |
| `desktop_screenshot` | A PNG image of one element, or with `window: true` of its whole window |

A `target` is a ref from the latest snapshot or any selector, such as
`app=4242 >> role=button[name="Save"]`. Failures come back as tool errors that name the
error kind and list candidates and a hint, so the agent can correct itself.

Apps started with `desktop_launch` are closed when the server stops.
