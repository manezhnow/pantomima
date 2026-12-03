//! Experiments E1 and E2 (see experiments/README.md): what the macOS backend does when a press
//! opens a modal, a sheet, a menu or a window, and while the app does not answer. They print
//! `EXP {json}` lines and assert nothing, so they report the behaviour of the code as it is.
//! Run with `PANTOMIMA_MACOS_E2E=1 cargo test -p pantomima-backend-macos --test experiments -- --nocapture --test-threads=1`.
#![cfg(target_os = "macos")]

use std::path::PathBuf;
use std::process::{Child, Command};
use std::sync::OnceLock;
use std::time::{Duration, Instant};

use pantomima_core::{Action, Session, WaitState};

const WINDOW: &str = r#"window="Pantomima Experiments""#;
const RUNS: usize = 5;

struct App(Child);
impl Drop for App {
    fn drop(&mut self) {
        let _ = self.0.kill();
        let _ = self.0.wait();
    }
}

fn enabled() -> bool {
    std::env::var("PANTOMIMA_MACOS_E2E").as_deref() == Ok("1")
}

fn binary() -> &'static PathBuf {
    static B: OnceLock<PathBuf> = OnceLock::new();
    B.get_or_init(|| {
        let src = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../fixtures/apps/appkit_experiments_app.swift");
        let bin = PathBuf::from(env!("CARGO_TARGET_TMPDIR")).join("appkit_experiments_app");
        assert!(Command::new("swiftc").arg("-O").arg("-o").arg(&bin).arg(&src).status().unwrap().success());
        bin
    })
}

fn start() -> (App, Session) {
    let app = App(Command::new(binary()).spawn().unwrap());
    let mut s = Session::new(pantomima_backend_macos::connect().unwrap());
    s.wait_for(WINDOW, WaitState::Visible, Duration::from_secs(30)).unwrap();
    std::thread::sleep(Duration::from_millis(300));
    (app, s)
}

fn within(sel: &str) -> String {
    format!("{WINDOW} >> {sel}")
}

fn presses(s: &mut Session) -> i64 {
    for n in 0..5 {
        if s.count(&within(&format!(r#"text="Presses: {n}""#))).unwrap_or(0) > 0 {
            return n;
        }
    }
    -1
}

fn esc(s: &str) -> String {
    s.replace('\\', "\\\\").replace('"', "\\\"").replace('\n', " ")
}

fn outcome<T: std::fmt::Debug>(r: &Result<T, pantomima_core::EngineError>) -> String {
    match r {
        Ok(v) => format!(r#""ok":true,"result":"{}""#, esc(&format!("{v:?}"))),
        Err(e) => format!(r#""ok":false,"kind":"{:?}","message":"{}""#, e.kind, esc(&e.message)),
    }
}

/// E1: a press that opens something modal. Pass: the press reports success, and one press
/// happened (an agent that retries a failed press would open a second one).
#[test]
fn e1_press_that_opens_a_modal() {
    if !enabled() {
        return;
    }
    for button in ["Open alert", "Open sheet", "Open menu", "Open window"] {
        for run in 0..RUNS {
            let (_app, mut s) = start();
            let t = Instant::now();
            let r = s.act(&within(&format!(r#"role=button[name="{button}"]"#)), &Action::Click, Duration::from_secs(5));
            let ms = t.elapsed().as_millis();
            std::thread::sleep(Duration::from_millis(800));
            let after = presses(&mut s);
            // What an agent does next when told the press failed: press again.
            let retried = if r.is_err() {
                let _ =
                    s.act(&within(&format!(r#"role=button[name="{button}"]"#)), &Action::Click, Duration::from_secs(3));
                std::thread::sleep(Duration::from_millis(800));
                presses(&mut s)
            } else {
                after
            };
            println!(
                r#"EXP {{"exp":"E1","button":"{button}","run":{run},"ms":{ms},{},"presses":{after},"presses_after_retry":{retried}}}"#,
                outcome(&r)
            );
        }
    }
}

/// E2: reads and actions while the app does not answer for 5 s. Pass: waits outlast the hang,
/// and reads during it do not report the window as gone.
#[test]
fn e2_app_that_does_not_answer() {
    if !enabled() {
        return;
    }
    for run in 0..RUNS {
        let (_app, mut s) = start();
        s.act(&within(r#"role=button[name="Hang"]"#), &Action::Click, Duration::from_secs(5)).unwrap();
        std::thread::sleep(Duration::from_millis(800)); // the hang has started
        let t = Instant::now();
        let count = s.count(WINDOW);
        let count_ms = t.elapsed().as_millis();
        let t = Instant::now();
        let count2 = s.count(WINDOW);
        let count2_ms = t.elapsed().as_millis();
        let t = Instant::now();
        let info = s.info(&within(r#"role=button[name="Open window"]"#), Duration::from_millis(500));
        let info_ms = t.elapsed().as_millis();
        let t = Instant::now();
        let wait = s.wait_for(&within(r#"text="Recovered""#), WaitState::Visible, Duration::from_secs(10));
        let wait_ms = t.elapsed().as_millis();
        println!(
            r#"EXP {{"exp":"E2","run":{run},"count_during_hang":{{{},"ms":{count_ms}}},"count_again":{{{},"ms":{count2_ms}}},"info_during_hang":{{{},"ms":{info_ms}}},"wait_past_hang":{{{},"ms":{wait_ms}}}}}"#,
            outcome(&count),
            outcome(&count2),
            outcome(&info.map(|i| i.name)),
            outcome(&wait)
        );
    }
}
