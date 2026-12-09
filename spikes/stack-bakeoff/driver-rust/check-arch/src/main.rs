//! `check-arch`: fails (exit 1) when this workspace breaks a ring rule of SPEC section 2.
//!
//! 1. Dependencies follow the ring table (from `cargo metadata`, every dependency kind and target).
//! 2. model, ports and engine read no clock, sleep, do no I/O and no OS interop.
//! 3. platform-* adapters do not sleep or poll, except lines marked `// pacing:` (input pacing) or
//!    `// api-reply:` (blocking, with a bound, on an OS API's asynchronous reply).
//! 4. `unsafe`, `extern` blocks and `#[link]` appear only in platform-*; the other rings also carry
//!    `#![forbid(unsafe_code)]`, so the compiler enforces it too.
//! 5. The composition root stays small (≤ 150 lines).
//!
//! Run: `cargo run -p check-arch` (also runs as a test: `cargo test -p check-arch`).

use std::collections::BTreeSet;
use std::path::{Path, PathBuf};
use std::process::{Command, ExitCode};

use serde_json::Value;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Ring {
    Model,
    Ports,
    Engine,
    Platform,
    Inbound,
    Driver,
    Tool,
}

/// Which ring each workspace package is in. A package not listed here fails the check.
fn ring_of(package: &str) -> Option<Ring> {
    Some(match package {
        "spike-model" => Ring::Model,
        "spike-ports" => Ring::Ports,
        "spike-engine" => Ring::Engine,
        "spike-platform-windows" | "spike-platform-macos" | "spike-platform-fake" => Ring::Platform,
        "spike-rpc" | "spike-mcp" => Ring::Inbound,
        "pantomima-spike" => Ring::Driver,
        "check-arch" => Ring::Tool,
        _ => return None,
    })
}

/// The rings a ring may depend on (SPEC section 2 table).
fn may_use(ring: Ring) -> &'static [Ring] {
    match ring {
        Ring::Model => &[],
        Ring::Ports => &[Ring::Model],
        Ring::Engine => &[Ring::Model, Ring::Ports],
        Ring::Platform => &[Ring::Model, Ring::Ports],
        Ring::Inbound => &[Ring::Model, Ring::Engine],
        Ring::Driver => &[Ring::Model, Ring::Ports, Ring::Engine, Ring::Platform, Ring::Inbound],
        Ring::Tool => &[],
    }
}

/// Third-party crates a ring may use in normal and build dependencies; `None`: any.
/// model: "serialization library only"; ports and engine: nothing but the inner rings.
fn external_allowed(ring: Ring) -> Option<&'static [&'static str]> {
    match ring {
        Ring::Model => Some(&["serde", "serde_json"]),
        Ring::Ports | Ring::Engine => Some(&[]),
        Ring::Inbound => Some(&["serde", "serde_json", "rmcp", "tokio", "schemars"]),
        Ring::Platform | Ring::Driver | Ring::Tool => None,
    }
}

/// Rule 2: what the pure rings must not touch. Matched on code with comments removed.
const IMPURE: &[&str] = &[
    "Instant",
    "SystemTime",
    "thread::sleep",
    "std::thread",
    "std::fs",
    "std::net",
    "std::io",
    "std::process",
    "std::env",
    "File::",
    "Command::",
    "stdin(",
    "stdout(",
    "stderr(",
    "println!",
    "eprintln!",
    "print!(",
    "dbg!",
    "libc",
    "windows::",
    "objc2",
    "core_foundation",
    "extern \"",
    "#[link",
];

/// Rule 3: waiting and polling in adapters.
const WAITS: &[&str] =
    &["sleep(", "park_timeout(", "recv_timeout(", "wait_timeout(", "Instant::now", "SystemTime::now"];
const WAIT_MARKERS: &[&str] = &["// pacing:", "// api-reply:"];

/// Rule 4.
const UNSAFE: &[&str] = &["unsafe", "extern \"", "#[link", "#[no_mangle]"];

const DRIVER_MAX_LINES: usize = 150;

struct Package {
    name: String,
    ring: Ring,
    dir: PathBuf,
    deps: Vec<(String, String)>, // (name, kind)
}

fn metadata(root: &Path) -> Result<Value, String> {
    let out = Command::new(std::env::var("CARGO").unwrap_or_else(|_| "cargo".into()))
        .args(["metadata", "--format-version", "1", "--no-deps", "--offline", "--manifest-path"])
        .arg(root.join("Cargo.toml"))
        .output()
        .map_err(|e| format!("cannot run cargo metadata: {e}"))?;
    if !out.status.success() {
        return Err(format!("cargo metadata failed: {}", String::from_utf8_lossy(&out.stderr)));
    }
    serde_json::from_slice(&out.stdout).map_err(|e| format!("cargo metadata output: {e}"))
}

fn packages(meta: &Value, problems: &mut Vec<String>) -> Vec<Package> {
    let mut out = Vec::new();
    for p in meta["packages"].as_array().into_iter().flatten() {
        let name = p["name"].as_str().unwrap_or_default().to_string();
        let Some(ring) = ring_of(&name) else {
            problems.push(format!("rule 1: package {name} is in no ring; add it to check-arch's ring table"));
            continue;
        };
        let dir = Path::new(p["manifest_path"].as_str().unwrap_or_default()).parent().unwrap().to_path_buf();
        let deps = p["dependencies"]
            .as_array()
            .into_iter()
            .flatten()
            .map(|d| {
                (d["name"].as_str().unwrap_or_default().to_string(), d["kind"].as_str().unwrap_or("normal").to_string())
            })
            .collect();
        out.push(Package { name, ring, dir, deps });
    }
    out
}

/// Rule 1.
fn check_rings(pkgs: &[Package], problems: &mut Vec<String>) {
    let members: BTreeSet<&str> = pkgs.iter().map(|p| p.name.as_str()).collect();
    for p in pkgs {
        for (dep, kind) in &p.deps {
            if members.contains(dep.as_str()) || ring_of(dep).is_some() {
                let target = ring_of(dep).expect("workspace packages have rings");
                if !may_use(p.ring).contains(&target) {
                    problems.push(format!(
                        "rule 1: {} ({:?}) depends on {dep} ({target:?}) [{kind}], which its ring may not use",
                        p.name, p.ring
                    ));
                }
            } else if kind != "dev" {
                if let Some(allowed) = external_allowed(p.ring) {
                    if !allowed.contains(&dep.as_str()) {
                        problems.push(format!(
                            "rule 1: {} ({:?}) depends on the third-party crate {dep}; its ring allows only {allowed:?}",
                            p.name, p.ring
                        ));
                    }
                }
            }
        }
    }
}

fn rust_files(dir: &Path) -> Vec<PathBuf> {
    let mut out = Vec::new();
    let mut stack = vec![dir.to_path_buf()];
    while let Some(d) = stack.pop() {
        let Ok(entries) = std::fs::read_dir(&d) else { continue };
        for e in entries.flatten() {
            let path = e.path();
            if path.is_dir() {
                if path.file_name().is_some_and(|n| n != "target") {
                    stack.push(path);
                }
            } else if path.extension().is_some_and(|x| x == "rs") {
                out.push(path);
            }
        }
    }
    out.sort();
    out
}

/// The code of a line without its `//` comment (doc comments included). Naive about `//` inside
/// string literals, which these crates do not use where it matters.
fn code_of(line: &str) -> &str {
    line.find("//").map_or(line, |i| &line[..i])
}

fn scan(p: &Package, root: &Path, problems: &mut Vec<String>) {
    for file in rust_files(&p.dir) {
        let Ok(text) = std::fs::read_to_string(&file) else { continue };
        let rel = file.strip_prefix(root).unwrap_or(&file).display().to_string();
        let lines: Vec<&str> = text.lines().collect();
        for (i, line) in lines.iter().enumerate() {
            let code = code_of(line);
            let at = |rule: &str, token: &str| format!("{rule}: {rel}:{}: `{token}` in {:?}", i + 1, line.trim());
            if matches!(p.ring, Ring::Model | Ring::Ports | Ring::Engine) {
                for t in IMPURE {
                    if code.contains(t) {
                        problems.push(at("rule 2 (no clock, sleep, I/O or OS interop in model/ports/engine)", t));
                    }
                }
            }
            if p.ring == Ring::Platform {
                let marked = WAIT_MARKERS.iter().any(|m| line.contains(m) || i > 0 && lines[i - 1].contains(m));
                for t in WAITS {
                    if code.contains(t) && !marked {
                        problems.push(at("rule 3 (adapters never wait; mark input pacing with `// pacing:`)", t));
                    }
                }
            }
            if !matches!(p.ring, Ring::Platform | Ring::Tool) {
                for t in UNSAFE {
                    let hit = if *t == "unsafe" { has_word(code, "unsafe") } else { code.contains(t) };
                    if hit {
                        problems.push(at("rule 4 (unsafe and FFI only in platform-*)", t));
                    }
                }
            }
        }
    }
    if !matches!(p.ring, Ring::Platform | Ring::Tool) {
        let root_file = ["src/lib.rs", "src/main.rs"].iter().map(|f| p.dir.join(f)).find(|f| f.is_file());
        let forbids = root_file
            .and_then(|f| std::fs::read_to_string(f).ok())
            .is_some_and(|t| t.contains("#![forbid(unsafe_code)]"));
        if !forbids {
            problems.push(format!("rule 4: {} must carry #![forbid(unsafe_code)] at its crate root", p.name));
        }
    }
    if p.ring == Ring::Driver {
        let lines = rust_files(&p.dir.join("src"))
            .iter()
            .filter_map(|f| std::fs::read_to_string(f).ok())
            .map(|t| t.lines().count())
            .sum::<usize>();
        if lines > DRIVER_MAX_LINES {
            problems.push(format!(
                "rule 5: the composition root {} has {lines} lines of src (at most {DRIVER_MAX_LINES})",
                p.name
            ));
        }
    }
}

fn has_word(code: &str, word: &str) -> bool {
    code.match_indices(word).any(|(i, _)| {
        let before = code[..i].chars().next_back();
        let after = code[i + word.len()..].chars().next();
        let ident = |c: Option<char>| c.is_some_and(|c| c.is_alphanumeric() || c == '_');
        !ident(before) && !ident(after)
    })
}

/// Every rule over the workspace at `root`; empty when it is clean.
pub fn check(root: &Path) -> Result<Vec<String>, String> {
    let meta = metadata(root)?;
    let mut problems = Vec::new();
    let pkgs = packages(&meta, &mut problems);
    check_rings(&pkgs, &mut problems);
    for p in &pkgs {
        scan(p, root, &mut problems);
    }
    Ok(problems)
}

fn workspace_root() -> PathBuf {
    std::env::args_os()
        .nth(1)
        .map(PathBuf::from)
        .unwrap_or_else(|| Path::new(env!("CARGO_MANIFEST_DIR")).parent().unwrap().to_path_buf())
}

fn main() -> ExitCode {
    let root = workspace_root();
    match check(&root) {
        Ok(problems) if problems.is_empty() => {
            println!("check-arch: ok ({})", root.display());
            ExitCode::SUCCESS
        }
        Ok(problems) => {
            for p in &problems {
                eprintln!("{p}");
            }
            eprintln!("check-arch: {} problem(s)", problems.len());
            ExitCode::FAILURE
        }
        Err(e) => {
            eprintln!("check-arch: {e}");
            ExitCode::from(2)
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_workspace_keeps_its_rings() {
        let root = Path::new(env!("CARGO_MANIFEST_DIR")).parent().unwrap();
        let problems = check(root).expect("cargo metadata works");
        assert!(problems.is_empty(), "{}", problems.join("\n"));
    }

    #[test]
    fn words_and_comments() {
        assert!(has_word("unsafe { x }", "unsafe"));
        assert!(!has_word("forbid(unsafe_code)", "unsafe"));
        assert_eq!(code_of("let x = 1; // Instant::now"), "let x = 1; ");
    }

    #[test]
    fn ring_table() {
        assert!(may_use(Ring::Engine).contains(&Ring::Ports));
        assert!(!may_use(Ring::Inbound).contains(&Ring::Ports));
        assert!(!may_use(Ring::Platform).contains(&Ring::Engine));
        assert!(may_use(Ring::Model).is_empty());
    }
}
