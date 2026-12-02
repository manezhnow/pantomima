//! Screenshots with ScreenCaptureKit (macOS 14+): `SCScreenshotManager` captures one window,
//! even when other windows cover it, and crops it to the element.
//!
//! Needs the Screen Recording permission (System Settings > Privacy & Security > Screen &
//! System Audio Recording) for the process that runs the driver.

use std::ffi::c_void;
use std::sync::mpsc;
use std::time::Duration;

use block2::RcBlock;
use objc2::rc::Retained;
use objc2::AnyThread;
use objc2_core_foundation::{CGPoint, CGRect, CGSize};
use objc2_core_graphics::{CGColorSpace, CGContext, CGImage};
use objc2_foundation::NSError;
use objc2_screen_capture_kit::{
    SCContentFilter, SCScreenshotManager, SCShareableContent, SCStreamConfiguration, SCWindow,
};
use pantomima_core::{BackendError, Image};
use pantomima_protocol::Rect;

/// ScreenCaptureKit answers on its own queue; a capture that takes longer has failed.
const TIMEOUT: Duration = Duration::from_secs(10);

#[link(name = "CoreGraphics", kind = "framework")]
extern "C" {
    fn CGMainDisplayID() -> u32;
    fn CGPreflightScreenCaptureAccess() -> bool;
    fn CGBitmapContextCreate(
        data: *mut c_void,
        width: usize,
        height: usize,
        bits_per_component: usize,
        bytes_per_row: usize,
        space: *const CGColorSpace,
        bitmap_info: u32,
    ) -> *mut CGContext;
    fn CGContextRelease(c: *mut CGContext);
}

/// kCGImageAlphaPremultipliedLast | kCGBitmapByteOrder32Big: bytes in R, G, B, A order.
const RGBA: u32 = 1 | (4 << 12);

/// Objective-C objects handed from ScreenCaptureKit's queue to the driver's thread.
struct FromQueue<T>(T);
// The receiving thread is the only user once the completion handler has sent it.
unsafe impl<T> Send for FromQueue<T> {}

fn describe(error: *mut NSError) -> String {
    match unsafe { error.as_ref() } {
        Some(e) => e.localizedDescription().to_string(),
        None => "no reason given".into(),
    }
}

fn failed(what: &str, reason: String) -> BackendError {
    let hint = if unsafe { CGPreflightScreenCaptureAccess() } {
        String::new()
    } else {
        "; this process may not record the screen: allow your terminal (or the app running pantomima-driver) in \
         System Settings > Privacy & Security > Screen & System Audio Recording"
            .into()
    };
    BackendError::Other(format!("ScreenCaptureKit {what}: {reason}{hint}"))
}

fn on_screen_windows() -> Result<Retained<SCShareableContent>, BackendError> {
    // Command-line processes must touch CoreGraphics before ScreenCaptureKit works.
    unsafe { CGMainDisplayID() };
    let (tx, rx) = mpsc::channel();
    let handler = RcBlock::new(move |content: *mut SCShareableContent, error: *mut NSError| {
        let reply = match unsafe { Retained::retain(content) } {
            Some(c) => Ok(FromQueue(c)),
            None => Err(describe(error)),
        };
        let _ = tx.send(reply);
    });
    unsafe {
        SCShareableContent::getShareableContentExcludingDesktopWindows_onScreenWindowsOnly_completionHandler(
            true, true, &handler,
        )
    };
    match rx.recv_timeout(TIMEOUT) {
        Ok(Ok(content)) => Ok(content.0),
        Ok(Err(reason)) => Err(failed("cannot list windows", reason)),
        Err(_) => Err(failed("cannot list windows", "timed out".into())),
    }
}

/// The on-screen window with this CGWindowID, or else the one of this process at `frame`.
fn find_window(window_id: Option<u32>, pid: Option<u32>, frame: Rect) -> Result<Retained<SCWindow>, BackendError> {
    let content = on_screen_windows()?;
    let windows = unsafe { content.windows() };
    let by_id = window_id.and_then(|id| windows.iter().find(|w| unsafe { w.windowID() } == id));
    let near = |a: f64, b: f64| (a - b).abs() <= 1.0;
    by_id
        .or_else(|| {
            windows.iter().find(|w| unsafe {
                let f = w.frame();
                let owner = w.owningApplication().map(|a| a.processID() as u32);
                owner.is_some()
                    && owner == pid
                    && near(f.origin.x, frame.x)
                    && near(f.origin.y, frame.y)
                    && near(f.size.width, frame.width)
                    && near(f.size.height, frame.height)
            })
        })
        .ok_or_else(|| BackendError::Other("the window is not on screen (minimized, or on another Space)".into()))
}

/// Capture `area` (screen points) of `window`, cut down to the part inside it.
pub fn capture(
    window_id: Option<u32>,
    pid: Option<u32>,
    window_frame: Rect,
    area: Rect,
) -> Result<Image, BackendError> {
    if objc2::runtime::AnyClass::get(c"SCScreenshotManager").is_none() {
        return Err(BackendError::Unsupported("screenshots need macOS 14 or later (SCScreenshotManager)".into()));
    }
    let window = find_window(window_id, pid, window_frame)?;
    let frame = unsafe { window.frame() };
    let x0 = area.x.max(frame.origin.x);
    let y0 = area.y.max(frame.origin.y);
    let x1 = (area.x + area.width).min(frame.origin.x + frame.size.width);
    let y1 = (area.y + area.height).min(frame.origin.y + frame.size.height);
    if x1 <= x0 || y1 <= y0 {
        return Err(BackendError::Other(format!("the element is outside its window (bounds {area:?})")));
    }
    let filter = unsafe { SCContentFilter::initWithDesktopIndependentWindow(SCContentFilter::alloc(), &window) };
    let scale = unsafe { SCShareableContent::infoForFilter(&filter).pointPixelScale() } as f64;
    let scale = if scale > 0.0 { scale } else { 1.0 };
    let (width, height) = (((x1 - x0) * scale).round() as usize, ((y1 - y0) * scale).round() as usize);
    let config = unsafe { SCStreamConfiguration::new() };
    unsafe {
        config.setSourceRect(CGRect {
            origin: CGPoint { x: x0 - frame.origin.x, y: y0 - frame.origin.y },
            size: CGSize { width: x1 - x0, height: y1 - y0 },
        });
        config.setWidth(width);
        config.setHeight(height);
        config.setShowsCursor(false);
        config.setIgnoreShadowsSingleWindow(true);
    }

    let (tx, rx) = mpsc::channel();
    let handler = RcBlock::new(move |image: *mut CGImage, error: *mut NSError| {
        let reply = match unsafe { image.as_ref() } {
            Some(image) => to_rgba(image),
            None => Err(describe(error)),
        };
        let _ = tx.send(reply);
    });
    unsafe {
        SCScreenshotManager::captureImageWithFilter_configuration_completionHandler(&filter, &config, Some(&handler))
    };
    let (w, h, rgba) = match rx.recv_timeout(TIMEOUT) {
        Ok(Ok(pixels)) => pixels,
        Ok(Err(reason)) => return Err(failed("cannot capture the window", reason)),
        Err(_) => return Err(failed("cannot capture the window", "timed out".into())),
    };
    Ok(Image {
        width: w as u32,
        height: h as u32,
        rgba,
        scale,
        bounds: Rect { x: x0, y: y0, width: x1 - x0, height: y1 - y0 },
    })
}

/// Draw the image into an RGBA bitmap.
fn to_rgba(image: &CGImage) -> Result<(usize, usize, Vec<u8>), String> {
    let (w, h) = (CGImage::width(Some(image)), CGImage::height(Some(image)));
    if w == 0 || h == 0 {
        return Err("the screenshot is empty".into());
    }
    let mut rgba = vec![0u8; w * h * 4];
    let space = CGColorSpace::new_device_rgb().ok_or("cannot create an RGB colour space")?;
    let context = unsafe { CGBitmapContextCreate(rgba.as_mut_ptr().cast(), w, h, 8, w * 4, &*space, RGBA) };
    let Some(c) = (unsafe { context.as_ref() }) else {
        return Err("cannot create a bitmap context".into());
    };
    let rect = CGRect { origin: CGPoint { x: 0.0, y: 0.0 }, size: CGSize { width: w as f64, height: h as f64 } };
    CGContext::draw_image(Some(c), rect, Some(image));
    unsafe { CGContextRelease(context) };
    Ok((w, h, rgba))
}
