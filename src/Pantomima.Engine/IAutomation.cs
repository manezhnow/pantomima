using Pantomima.Model;

namespace Pantomima.Engine;

/// What the inbound adapters (JSON-RPC, MCP) call. Only model types cross it, so rpc and mcp never
/// see the platform port. Calls are synchronous and must not overlap: the adapters run one request at
/// a time (ADR 0001-E).
public interface IAutomation
{
    HelloResult Hello();

    LaunchResult Launch(string path, IReadOnlyList<string> args, int? timeoutMs);

    AttachResult Attach(int pid);

    void Close(string appId, int? timeoutMs);

    SnapshotResult Snapshot(string appId, int? depth = null, Prop props = Prop.All, int? maxNodes = null);

    CountResult Count(string appId, Selector selector);

    ActionResult Click(string appId, Selector selector, int? timeoutMs, ClickVia via = ClickVia.Auto);

    ActionResult Fill(string appId, Selector selector, string value, int? timeoutMs);

    ExpectResult Expect(string appId, Selector selector, Condition condition, string? expected, int? timeoutMs);

    /// Click the element behind a ref of the app's latest snapshot (MCP): the same path as
    /// <see cref="Click"/>, the pointer fallback and repeat included.
    ActionResult ClickRef(string appId, string reference, ClickVia via = ClickVia.Auto);

    /// Fill the element behind a ref of the app's latest snapshot (MCP).
    ActionResult FillRef(string appId, string reference, string value);

    ScreenshotResult Screenshot(string appId);

    ForegroundResult Foreground();

    StatsResult Stats();

    /// Closes every app this driver launched (graceful, then kill). Called when stdin closes.
    void Shutdown();
}
