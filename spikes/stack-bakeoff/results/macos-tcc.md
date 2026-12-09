# macOS permissions (TCC): who gets Accessibility trust

Run 2026-12-09 in a throwaway Tart VM (clone of `pantomima-ctrader-mac`, deleted after the run): macOS 26.6.2,
4 vCPU, 8 GB, SIP disabled in the VM (Cirrus image). Nothing was installed, signed or granted on the host.
Both drivers were built in the VM from `1be297c` (R: `cargo build --release`, N: `dotnet publish -r osx-arm64
--self-contained -p:PublishSingleFile=true`). Both binaries are ad-hoc signed by the toolchain (R: linker
signature, identifier `pantomima_spike`; N: apphost signature, identifier `pantomima-spike`).

Method: each driver attached to Finder and took a snapshot (needs Accessibility). The subject that TCC judged
was read from `tccd` debug logs (`Handling access request to kTCCServiceAccessibility, from Sub:{...}`).
Grants were written to the system TCC.db inside the VM with the code requirement of the client, the same
record System Settings writes. Scripts: `vm-macos/tcc/scripts/`, raw outputs: `vm-macos/tcc/raw/`.

## Who is asked

| How the driver is started | Subject TCC checks | R | N |
| --- | --- | --- | --- |
| `tart exec` (guest agent, pre-granted in the image) | `tart-guest-agent` | trusted | trusted |
| Terminal.app: plain child of a script | `com.apple.Terminal` | denied, then trusted after Terminal was granted | same |
| Terminal.app: bench (`dotnet Bakeoff.Bench.dll ... ctrader`) | `com.apple.Terminal` | same | same |
| Terminal.app: `dotnet test` (testhost spawns the driver) | `com.apple.Terminal` | same | same |
| Terminal.app: MCP client (python, stdio) spawns `<driver> mcp` | `com.apple.Terminal` | same | same |
| launchd job whose program is the driver itself | the driver binary (by path) | denied, trusted after the binary was granted | same |
| launchd job running an MCP client (`/usr/bin/python3`) that spawns `<driver> mcp` | the driver binary (by path) | denied (not granted) | same |

So the grant goes to the app the user started things from (Terminal, an IDE, an MCP host app), never to
`dotnet`, `testhost` or the bench. Only when no app is above it (a launchd job) does TCC ask about the driver
binary itself. In the last row `org.python.python` was granted in the image and still did not count:
TCC checked the driver, not the python client. Both stacks behave the same here: this is the OS, not the stack.

No permission prompt appeared in any case (screenshot checked): both drivers call `AXIsProcessTrusted`
without the prompt option and fail with a hint. The error kinds differ: R reports `platform`, N reports
`unsupported` (`AXWindows: this process is not trusted for Accessibility`). Both hints name the terminal or IDE.

## Does a rebuild or re-sign drop a grant on the driver binary

A grant on an ad-hoc signed binary is pinned to its cdhash (`designated => cdhash H"..."`).

| Change | R | N |
| --- | --- | --- |
| Same source rebuilt (`touch` + build/publish) | same cdhash, grant kept | same cdhash, grant kept |
| One string literal changed, rebuilt | new cdhash, grant dropped | new cdhash, grant dropped |
| `codesign -f -s -` on the built binary | new cdhash (codesign signature differs from the linker one), grant dropped | new cdhash, grant dropped |

Both builds were reproducible in the VM: rebuilding unchanged source gave back the same cdhash. Any real code
change drops a per-binary grant for both stacks equally. Grants on Terminal or an IDE (the common case above)
are not affected by rebuilding the driver.

## Side finding

From `tart exec`, `app.launch` of Calculator or TextEdit timed out waiting for a window on both stacks (R after
20 s, N after 5 s in MCP and 20 s in RPC), while the same launch from Terminal.app worked on both (MCP
snapshot of Calculator: R 1666 chars, N 1671 chars). Attach to an already running app works from `tart exec`.
So in Tart VMs the fixture should be started from a GUI context, or attached to.
