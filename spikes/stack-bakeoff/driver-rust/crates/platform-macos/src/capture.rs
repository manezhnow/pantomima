//! Window screenshots with ScreenCaptureKit (macOS 14+): `SCScreenshotManager` captures one window
//! even when others cover it, without raising it. Needs the Screen Recording permission.

use std::ffi::c_void;
use std::sync::mpsc;
use std::time::Duration;

use block2::RcBlock;
use objc2::rc::Retained;
use objc2::AnyThread;
use objc2_core_foundation::{CGPoint, CGRect, CGSize};
use objc2_core_graphics::{CGColorSpace, CGContext, CGImage, CGMainDisplayID, CGPreflightScreenCaptureAccess};
use objc2_foundation::NSError;
use objc2_screen_capture_kit::{
    SCContentFilter, SCScreenshotManager, SCShareableContent, SCStreamConfiguration, SCWindow,
};
use spike_ports::{PResult, Pid, PlatformError, PlatformErrorKind, Png};

#[link(name = "CoreGraphics", kind = "framework")]
extern "C" {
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

/// An Objective-C object handed from ScreenCaptureKit's queue to the calling thread.
struct FromQueue<T>(T);
// SAFETY: once the completion handler has sent it, the receiving thread is its only user.
unsafe impl<T> Send for FromQueue<T> {}

fn failed(what: &str, reason: String) -> PlatformError {
    let allowed = CGPreflightScreenCaptureAccess();
    let e = PlatformError::new(
        if allowed { PlatformErrorKind::Failed } else { PlatformErrorKind::NotPermitted },
        format!("ScreenCaptureKit {what}: {reason}"),
    );
    if allowed {
        e
    } else {
        e.with_hint(
            "allow the process that runs pantomima-spike in System Settings > Privacy & Security > \
             Screen & System Audio Recording",
        )
    }
}

fn describe(error: *mut NSError) -> String {
    // SAFETY: ScreenCaptureKit passes a valid NSError or null.
    match unsafe { error.as_ref() } {
        Some(e) => e.localizedDescription().to_string(),
        None => "no reason given".into(),
    }
}

/// Wait for a completion handler's answer, at most `budget`. Not an effect wait: the API answers
/// asynchronously by design.
fn answer<T>(rx: &mpsc::Receiver<Result<T, String>>, budget: Duration, what: &str) -> PResult<T> {
    // api-reply: ScreenCaptureKit has no synchronous form; this blocks on its reply, bounded.
    match rx.recv_timeout(budget) {
        Ok(Ok(v)) => Ok(v),
        Ok(Err(reason)) => Err(failed(what, reason)),
        Err(_) => {
            Err(PlatformError::new(PlatformErrorKind::Busy, format!("ScreenCaptureKit {what}: no answer in time")))
        }
    }
}

fn shareable_windows(budget: Duration) -> PResult<Retained<SCShareableContent>> {
    // A command-line process must touch CoreGraphics before ScreenCaptureKit works.
    let _ = CGMainDisplayID();
    let (tx, rx) = mpsc::channel();
    let handler = RcBlock::new(move |content: *mut SCShareableContent, error: *mut NSError| {
        // SAFETY: a valid object or null, retained before the handler returns.
        let reply = match unsafe { Retained::retain(content) } {
            Some(c) => Ok(FromQueue(c)),
            None => Err(describe(error)),
        };
        let _ = tx.send(reply);
    });
    // SAFETY: the handler is a valid block that outlives the call (ScreenCaptureKit copies it).
    unsafe {
        SCShareableContent::getShareableContentExcludingDesktopWindows_onScreenWindowsOnly_completionHandler(
            true, true, &handler,
        )
    };
    answer(&rx, budget, "cannot list windows").map(|c| c.0)
}

/// The window to capture: the one with `window_id` (the app's frontmost, from AX), else the app's
/// first normal-layer window on screen.
fn find(content: &SCShareableContent, pid: Pid, window_id: Option<u32>) -> PResult<Retained<SCWindow>> {
    // SAFETY: plain getters on live objects.
    unsafe {
        let windows = content.windows();
        let by_id = window_id.and_then(|id| windows.iter().find(|w| w.windowID() == id));
        let of_app = || {
            windows.iter().find(|w| {
                w.windowLayer() == 0
                    && w.isOnScreen()
                    && w.owningApplication().is_some_and(|a| a.processID() as u32 == pid)
            })
        };
        by_id.or_else(of_app).ok_or_else(|| {
            PlatformError::new(
                PlatformErrorKind::NotActionable,
                "the app has no window on screen (minimized, or on another Space)",
            )
        })
    }
}

/// The app's frontmost window as a PNG.
pub fn window_png(pid: Pid, window_id: Option<u32>, budget: Duration) -> PResult<Png> {
    if objc2::runtime::AnyClass::get(c"SCScreenshotManager").is_none() {
        return Err(PlatformError::new(PlatformErrorKind::Unsupported, "screenshots need macOS 14 or later"));
    }
    let content = shareable_windows(budget)?;
    let window = find(&content, pid, window_id)?;
    // SAFETY: plain ScreenCaptureKit calls on live objects.
    let (filter, config) = unsafe {
        let frame = window.frame();
        let filter = SCContentFilter::initWithDesktopIndependentWindow(SCContentFilter::alloc(), &window);
        let scale = f64::from(SCShareableContent::infoForFilter(&filter).pointPixelScale()).max(1.0);
        let config = SCStreamConfiguration::new();
        config.setSourceRect(CGRect { origin: CGPoint { x: 0.0, y: 0.0 }, size: frame.size });
        config.setWidth((frame.size.width * scale).round().max(1.0) as usize);
        config.setHeight((frame.size.height * scale).round().max(1.0) as usize);
        config.setShowsCursor(false);
        config.setIgnoreShadowsSingleWindow(true);
        (filter, config)
    };
    let (tx, rx) = mpsc::channel();
    let handler = RcBlock::new(move |image: *mut CGImage, error: *mut NSError| {
        // SAFETY: a valid image or null, used only within the handler.
        let reply = match unsafe { image.as_ref() } {
            Some(image) => to_rgba(image),
            None => Err(describe(error)),
        };
        let _ = tx.send(reply);
    });
    // SAFETY: the handler is a valid block; ScreenCaptureKit copies it.
    unsafe {
        SCScreenshotManager::captureImageWithFilter_configuration_completionHandler(&filter, &config, Some(&handler))
    };
    let (width, height, rgba) = answer(&rx, budget, "cannot capture the window")?;
    encode(width, height, &rgba)
}

/// Draw the image into an RGBA bitmap.
fn to_rgba(image: &CGImage) -> Result<(u32, u32, Vec<u8>), String> {
    let (w, h) = (CGImage::width(Some(image)), CGImage::height(Some(image)));
    if w == 0 || h == 0 {
        return Err("the screenshot is empty".into());
    }
    let mut rgba = vec![0u8; w * h * 4];
    let space = CGColorSpace::new_device_rgb().ok_or("cannot create an RGB colour space")?;
    // SAFETY: the buffer holds h rows of w * 4 bytes; the context is released below.
    let context = unsafe { CGBitmapContextCreate(rgba.as_mut_ptr().cast(), w, h, 8, w * 4, &*space, RGBA) };
    // SAFETY: a context from CGBitmapContextCreate, or null.
    let Some(c) = (unsafe { context.as_ref() }) else {
        return Err("cannot create a bitmap context".into());
    };
    let rect = CGRect { origin: CGPoint { x: 0.0, y: 0.0 }, size: CGSize { width: w as f64, height: h as f64 } };
    CGContext::draw_image(Some(c), rect, Some(image));
    // SAFETY: released once, after its last use.
    unsafe { CGContextRelease(context) };
    Ok((w as u32, h as u32, rgba))
}

fn encode(width: u32, height: u32, rgba: &[u8]) -> PResult<Png> {
    let fail = |e: png::EncodingError| PlatformError::new(PlatformErrorKind::Failed, format!("PNG encoding: {e}"));
    let mut bytes = Vec::new();
    let mut encoder = png::Encoder::new(&mut bytes, width, height);
    encoder.set_color(png::ColorType::Rgba);
    encoder.set_depth(png::BitDepth::Eight);
    let mut writer = encoder.write_header().map_err(fail)?;
    writer.write_image_data(rgba).map_err(fail)?;
    writer.finish().map_err(fail)?;
    Ok(Png { bytes, width, height })
}
