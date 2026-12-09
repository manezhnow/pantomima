//! The MCP server (SPEC section 6), on the official Rust SDK (`rmcp`) over stdio.
//!
//! The async runtime stays in this crate. The engine is synchronous and runs on its own thread, which
//! also creates it (so a platform's thread affinity, such as COM's apartment, is that thread's): tool
//! calls send it closures and await the answer. Tools call the engine, never the RPC layer.

#![forbid(unsafe_code)]

use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::mpsc;
use std::time::Duration;

use rmcp::handler::server::router::tool::ToolRouter;
use rmcp::handler::server::wrapper::Parameters;
use rmcp::model::{CallToolResult, ContentBlock, Implementation, ServerCapabilities, ServerConfig};
use rmcp::{tool, tool_handler, tool_router, ErrorData, ServerHandler, ServiceExt};
use schemars::JsonSchema;
use serde::Deserialize;
use spike_engine::Engine;
use spike_model::{Failure, LaunchParams, Node, SnapshotParams, DEFAULT_TIMEOUT_MS};

type Job = Box<dyn FnOnce(&mut Engine) + Send>;

/// The engine thread's mailbox.
#[derive(Clone)]
struct EngineHandle(mpsc::Sender<Job>);

impl EngineHandle {
    async fn run<R: Send + 'static>(&self, f: impl FnOnce(&mut Engine) -> R + Send + 'static) -> Result<R, ErrorData> {
        let (tx, rx) = tokio::sync::oneshot::channel();
        self.0
            .send(Box::new(move |engine| {
                let _ = tx.send(f(engine));
            }))
            .map_err(|_| ErrorData::internal_error("the engine thread has stopped", None))?;
        rx.await.map_err(|_| ErrorData::internal_error("the engine failed while handling this call", None))
    }
}

#[derive(Debug, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct LaunchArgs {
    /// Windows: an .exe. macOS: an .app bundle or an executable.
    pub path: String,
}

#[derive(Debug, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct AppArgs {
    /// The appId that launch returned.
    pub app_id: String,
}

#[derive(Debug, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct RefArgs {
    pub app_id: String,
    /// A ref such as e12 from the latest snapshot of this app.
    #[serde(rename = "ref")]
    pub ref_: String,
}

#[derive(Debug, Deserialize, JsonSchema)]
#[serde(rename_all = "camelCase")]
pub struct FillArgs {
    pub app_id: String,
    /// A ref such as e12 from the latest snapshot of this app.
    #[serde(rename = "ref")]
    pub ref_: String,
    pub value: String,
}

/// A failed call as a tool error the model can read: the error kind, then the message.
fn tool_error(f: Failure) -> CallToolResult {
    let text = match f {
        Failure::InvalidParams(m) => format!("invalid_params: {m}"),
        Failure::Domain(d) => match d.hint {
            Some(h) => format!("{}: {} (hint: {h})", d.kind.as_str(), d.message),
            None => format!("{}: {}", d.kind.as_str(), d.message),
        },
    };
    CallToolResult::error(vec![ContentBlock::text(text)])
}

fn text_result<T>(r: Result<T, Failure>, render: impl FnOnce(T) -> String) -> CallToolResult {
    match r {
        Ok(v) => CallToolResult::success(vec![ContentBlock::text(render(v))]),
        Err(f) => tool_error(f),
    }
}

/// The snapshot as an indented outline, one node per line:
/// `- role "name" [testId=..] [value=..] [disabled] [checked] [ref=eN]`.
pub fn render_tree(root: &Node) -> String {
    let mut out = String::new();
    render_node(root, 0, &mut out);
    out
}

fn render_node(n: &Node, depth: usize, out: &mut String) {
    use std::fmt::Write;
    let _ = write!(out, "{:indent$}- {}", "", n.role, indent = depth * 2);
    if let Some(name) = n.name.as_deref().filter(|s| !s.is_empty()) {
        let _ = write!(out, " {name:?}");
    }
    if let Some(t) = &n.test_id {
        let _ = write!(out, " [testId={t}]");
    }
    if let Some(v) = n.value.as_deref().filter(|s| !s.is_empty()) {
        let _ = write!(out, " [value={v}]");
    }
    if n.enabled == Some(false) {
        out.push_str(" [disabled]");
    }
    if n.checked == Some(true) {
        out.push_str(" [checked]");
    }
    let _ = writeln!(out, " [ref={}]", n.ref_);
    for c in &n.children {
        render_node(c, depth + 1, out);
    }
}

#[derive(Clone)]
pub struct Tools {
    engine: EngineHandle,
    tool_router: ToolRouter<Self>,
}

#[tool_router]
impl Tools {
    fn new(engine: EngineHandle) -> Tools {
        Tools { engine, tool_router: Self::tool_router() }
    }

    #[tool(description = "Launch an app and wait until it shows a window. Returns its appId and pid.")]
    async fn launch(&self, Parameters(a): Parameters<LaunchArgs>) -> Result<CallToolResult, ErrorData> {
        let r =
            self.engine.run(move |e| e.launch(LaunchParams { path: a.path, args: vec![], timeout_ms: 20_000 })).await?;
        Ok(text_result(r, |l| format!("appId={} pid={}", l.app_id, l.pid)))
    }

    #[tool(description = "Read every window of the app as an indented outline with a ref per element. \
                          Refs stay valid until the next snapshot of the same app.")]
    async fn snapshot(&self, Parameters(a): Parameters<AppArgs>) -> Result<CallToolResult, ErrorData> {
        let r = self.engine.run(move |e| e.snapshot(SnapshotParams { app_id: a.app_id, ..Default::default() })).await?;
        Ok(text_result(r, |s| render_tree(&s.tree)))
    }

    #[tool(description = "Click the element with this ref through a semantic route (no pointer, no focus change).")]
    async fn click(&self, Parameters(a): Parameters<RefArgs>) -> Result<CallToolResult, ErrorData> {
        let r = self.engine.run(move |e| e.click_ref(&a.app_id, &a.ref_)).await?;
        Ok(text_result(r, |r| format!("route={} effect={}", r.route.as_str(), r.effect.as_str())))
    }

    #[tool(description = "Set the value of the element with this ref.")]
    async fn fill(&self, Parameters(a): Parameters<FillArgs>) -> Result<CallToolResult, ErrorData> {
        let r = self.engine.run(move |e| e.fill_ref(&a.app_id, &a.ref_, &a.value)).await?;
        Ok(text_result(r, |r| format!("route={} effect={}", r.route.as_str(), r.effect.as_str())))
    }

    #[tool(description = "A PNG of the app's frontmost window, taken without bringing it forward.")]
    async fn screenshot(&self, Parameters(a): Parameters<AppArgs>) -> Result<CallToolResult, ErrorData> {
        let r = self.engine.run(move |e| e.screenshot(spike_model::AppParams { app_id: a.app_id })).await?;
        Ok(match r {
            Ok(s) => CallToolResult::success(vec![ContentBlock::image(s.png_base64, "image/png")]),
            Err(f) => tool_error(f),
        })
    }
}

#[tool_handler(router = self.tool_router)]
impl ServerHandler for Tools {
    fn get_info(&self) -> ServerConfig {
        ServerConfig::new(ServerCapabilities::builder().enable_tools().build())
            .with_server_info(Implementation::new("pantomima-spike", env!("CARGO_PKG_VERSION")))
            .with_instructions(
                "Desktop UI automation. launch an app, snapshot it, then click or fill elements by the refs \
                 of the latest snapshot.",
            )
    }
}

/// Serve MCP on stdio until the client goes away, then close every launched app.
/// `make_engine` runs on the engine thread.
pub fn serve(make_engine: impl FnOnce() -> Engine + Send + 'static) -> Result<(), String> {
    let (tx, rx) = mpsc::channel::<Job>();
    let worker = std::thread::Builder::new()
        .name("engine".into())
        .spawn(move || {
            let mut engine = make_engine();
            while let Ok(job) = rx.recv() {
                // A panicking call drops its reply channel; the engine thread lives on.
                let _ = catch_unwind(AssertUnwindSafe(|| job(&mut engine)));
            }
            engine.shutdown();
        })
        .map_err(|e| format!("cannot start the engine thread: {e}"))?;

    let runtime = tokio::runtime::Builder::new_current_thread()
        .enable_all()
        .build()
        .map_err(|e| format!("cannot start the async runtime: {e}"))?;
    let served: Result<(), String> = runtime.block_on(async move {
        let service = Tools::new(EngineHandle(tx))
            .serve(rmcp::transport::stdio())
            .await
            .map_err(|e| format!("MCP initialization failed: {e}"))?;
        service.waiting().await.map_err(|e| format!("MCP service failed: {e}"))?;
        Ok(())
    });
    // Dropping the runtime drops every task, and with them the last sender: the engine thread then
    // shuts down (closing launched apps) and ends.
    runtime.shutdown_timeout(Duration::from_millis(DEFAULT_TIMEOUT_MS / 5));
    worker.join().map_err(|_| "the engine thread panicked".to_string())?;
    served
}

#[cfg(test)]
mod tests {
    use super::*;
    use spike_model::Role;

    fn node(r: &str, role: Role, name: Option<&str>, children: Vec<Node>) -> Node {
        Node {
            ref_: r.into(),
            role,
            name: name.map(Into::into),
            test_id: None,
            value: None,
            enabled: None,
            checked: None,
            bounds: None,
            focused: None,
            offscreen: None,
            children,
        }
    }

    #[test]
    fn tree_renders_one_line_per_node() {
        let mut save = node("e3", Role::Button, Some("Save"), vec![]);
        save.test_id = Some("save".into());
        save.enabled = Some(false);
        let mut wrap = node("e4", Role::Checkbox, Some("Word \"wrap\""), vec![]);
        wrap.checked = Some(true);
        let mut edit = node("e5", Role::Textbox, None, vec![]);
        edit.value = Some("hi".into());
        let root = node(
            "e1",
            Role::Application,
            Some("App"),
            vec![node("e2", Role::Window, Some("Main"), vec![save, wrap, edit])],
        );
        assert_eq!(
            render_tree(&root),
            "- application \"App\" [ref=e1]\n  - window \"Main\" [ref=e2]\n    - button \"Save\" [testId=save] [disabled] [ref=e3]\n    - checkbox \"Word \\\"wrap\\\"\" [checked] [ref=e4]\n    - textbox [value=hi] [ref=e5]\n"
        );
    }

    #[test]
    fn errors_name_their_kind() {
        let f = Failure::Domain(
            spike_model::DomainError::new(spike_model::ErrorKind::StaleRef, "e3 is old").with_hint("snapshot"),
        );
        let r = tool_error(f);
        assert_eq!(r.is_error, Some(true));
        let text = serde_json::to_value(&r.content[0]).unwrap()["text"].as_str().unwrap().to_string();
        assert_eq!(text, "stale_ref: e3 is old (hint: snapshot)");
    }
}
