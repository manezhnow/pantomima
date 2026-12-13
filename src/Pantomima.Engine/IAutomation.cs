using Pantomima.Model;

namespace Pantomima.Engine;

/// What the inbound adapters (JSON-RPC, MCP) call. Only model types cross it, so rpc and mcp never
/// see the platform port. Calls are synchronous and must not overlap: the adapters run one request at
/// a time (ADR 0001-E), whatever session it comes from.
public interface IAutomation
{
    /// A new client: its snapshot refs are its own (one per JSON-RPC connection, one per MCP session).
    /// Safe from any thread, also while a call runs: unlike the calls, it does not wait for its turn.
    Session OpenSession();

    /// The client is gone: its refs are dropped and their read generation can be released.
    void CloseSession(Session session);

    /// The same engine, calling in `session` (its refs) with `cancel` checked between OS calls: a
    /// cancelled call fails with <c>cancelled</c> before its next OS call.
    IAutomation Within(Session session, CancellationToken cancel = default);

    HelloResult Hello();

    LaunchResult Launch(string path, IReadOnlyList<string> args, int? timeoutMs);

    /// Starts a packaged app by its AUMID (needs <c>IProcesses.Packaged</c>); never takes a running copy.
    LaunchResult Activate(string appUserModelId, IReadOnlyList<string> args, int? timeoutMs);

    AttachResult Attach(int pid);

    void Close(string appId, int? timeoutMs);

    SnapshotResult Snapshot(string appId, int? depth = null, Prop props = Prop.All, int? maxNodes = null);

    CountResult Count(string appId, Selector selector);

    ActionResult Click(string appId, Selector selector, int? timeoutMs, ClickVia via = ClickVia.Auto);

    ActionResult Fill(string appId, Selector selector, string value, int? timeoutMs);

    ExpectResult Expect(string appId, Selector selector, Condition condition, string? expected, int? timeoutMs);

    /// Give the single match the keyboard focus and confirm it (its window comes to the front).
    ActionResult Focus(string appId, Selector selector, int? timeoutMs);

    /// Press a chord (<see cref="Chord.Parse"/>). With a selector, the match gets the focus first;
    /// without one, the keys go to the app's focused element, and an app without the keyboard focus
    /// is refused (rule 16).
    ActionResult Press(string appId, Selector? selector, string key, int? timeoutMs);

    /// Type text through the current keyboard layout; focus as in <see cref="Press"/>.
    ActionResult Type(string appId, Selector? selector, string text, int? timeoutMs);

    /// Click the element behind a ref of the app's latest snapshot (MCP): the same path as
    /// <see cref="Click"/>, the pointer fallback and repeat included.
    ActionResult ClickRef(string appId, string reference, ClickVia via = ClickVia.Auto);

    /// Fill the element behind a ref of the app's latest snapshot (MCP).
    ActionResult FillRef(string appId, string reference, string value);

    /// The on-screen matches of an ambiguous selector (at most five), each with a selector that picks
    /// it alone, read from the whole tree (MCP: candidates get a unique selector, ADR 0006).
    IReadOnlyList<CandidateSelector> UniqueSelectors(string appId, Selector selector);

    ScreenshotResult Screenshot(string appId);

    ForegroundResult Foreground();

    StatsResult Stats();

    /// Closes every app this driver launched (graceful, then kill) and returns how many. Called when
    /// stdin closes and on SIGINT, SIGTERM and SIGHUP.
    int Shutdown();
}
