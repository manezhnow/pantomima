//! Composition root: picks the platform adapter for this OS, the clock, and the inbound adapter.
//!
//! `pantomima-spike [rpc]` serves JSON-RPC on stdio; `pantomima-spike mcp` serves MCP on stdio.
//! On Linux there is no real adapter: `PANTOMIMA_SPIKE_PLATFORM=fake` selects the in-memory fake
//! (for the smoke tests); it is not linked into Windows or macOS builds.

#![forbid(unsafe_code)]

use std::process::ExitCode;
use std::time::{Duration, Instant};

use spike_engine::Engine;
use spike_ports::{Clock, Platform};

/// Real time, for the engine (and the fake). The only clock in the driver.
struct SystemClock(Instant);

impl Clock for SystemClock {
    fn now(&self) -> Duration {
        self.0.elapsed()
    }

    fn sleep(&self, d: Duration) {
        std::thread::sleep(d);
    }
}

fn clock() -> Box<dyn Clock> {
    Box::new(SystemClock(Instant::now()))
}

#[cfg(windows)]
fn platform() -> Result<Box<dyn Platform>, String> {
    Ok(Box::new(spike_platform_windows::WindowsPlatform::new()))
}

#[cfg(target_os = "macos")]
fn platform() -> Result<Box<dyn Platform>, String> {
    Ok(Box::new(spike_platform_macos::MacPlatform::new()))
}

#[cfg(not(any(windows, target_os = "macos")))]
fn platform() -> Result<Box<dyn Platform>, String> {
    match std::env::var("PANTOMIMA_SPIKE_PLATFORM").as_deref() {
        Ok("fake") => Ok(Box::new(spike_platform_fake::FakePlatform::new(clock()))),
        _ => Err("this OS has no platform adapter; set PANTOMIMA_SPIKE_PLATFORM=fake for the in-memory fake".into()),
    }
}

fn engine() -> Result<Engine, String> {
    Ok(Engine::new(platform()?, clock()))
}

fn main() -> ExitCode {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let mode = args.first().map(String::as_str).unwrap_or("rpc");
    let result = match (mode, args.len()) {
        ("rpc", 0 | 1) => engine().and_then(|mut e| {
            let stdin = std::io::stdin().lock();
            let stdout = std::io::stdout().lock();
            spike_rpc::serve(&mut e, stdin, stdout).map_err(|err| format!("stdio failed: {err}"))
        }),
        ("mcp", 1) => {
            // Fail before serving when there is no platform, rather than inside the engine thread.
            platform().and_then(|_| spike_mcp::serve(|| engine().expect("the platform was available a moment ago")))
        }
        ("--version", 1) => {
            println!("pantomima-spike {}", env!("CARGO_PKG_VERSION"));
            Ok(())
        }
        _ => {
            eprintln!("usage: pantomima-spike [rpc|mcp]");
            return ExitCode::from(2);
        }
    };
    match result {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            eprintln!("pantomima-spike: {e}");
            ExitCode::FAILURE
        }
    }
}
