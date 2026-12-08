//! Window screenshots: `PrintWindow` with `PW_RENDERFULLCONTENT` renders the window into a bitmap
//! even when other windows cover it, without bringing it forward.

use spike_ports::{PResult, PlatformError, PlatformErrorKind, Png};
use windows::Win32::Foundation::{HWND, RECT};
use windows::Win32::Graphics::Gdi::{
    CreateCompatibleBitmap, CreateCompatibleDC, DeleteDC, DeleteObject, GetDC, GetDIBits, ReleaseDC, SelectObject,
    BITMAPINFO, BITMAPINFOHEADER, BI_RGB, DIB_RGB_COLORS,
};
use windows::Win32::Storage::Xps::{PrintWindow, PRINT_WINDOW_FLAGS};
use windows::Win32::UI::WindowsAndMessaging::{GetWindowRect, IsIconic};

/// Also capture DirectComposition content (WPF, WinUI): Windows 8.1+.
const PW_RENDERFULLCONTENT: PRINT_WINDOW_FLAGS = PRINT_WINDOW_FLAGS(2);

fn failed(message: impl Into<String>) -> PlatformError {
    PlatformError::new(PlatformErrorKind::Failed, message)
}

/// The window's pixels as a PNG.
pub fn window_png(hwnd: HWND) -> PResult<Png> {
    let (width, height, bgra) = print_window(hwnd)?;
    let mut rgba = Vec::with_capacity(bgra.len());
    for px in bgra.chunks_exact(4) {
        rgba.extend_from_slice(&[px[2], px[1], px[0], 255]);
    }
    let mut bytes = Vec::new();
    let mut encoder = png::Encoder::new(&mut bytes, width, height);
    encoder.set_color(png::ColorType::Rgba);
    encoder.set_depth(png::BitDepth::Eight);
    let fail = |e: png::EncodingError| failed(format!("PNG encoding: {e}"));
    let mut writer = encoder.write_header().map_err(fail)?;
    writer.write_image_data(&rgba).map_err(fail)?;
    writer.finish().map_err(fail)?;
    Ok(Png { bytes, width, height })
}

/// Top-down BGRA rows of the whole window.
fn print_window(hwnd: HWND) -> PResult<(u32, u32, Vec<u8>)> {
    // SAFETY: GDI objects are created, used and released within this block, in order; the
    // buffer GetDIBits writes into has room for every row it is asked for.
    unsafe {
        if IsIconic(hwnd).as_bool() {
            return Err(PlatformError::new(PlatformErrorKind::NotActionable, "the window is minimized"));
        }
        let mut r = RECT::default();
        GetWindowRect(hwnd, &mut r).map_err(|e| failed(format!("GetWindowRect: {e}")))?;
        let (w, h) = (r.right - r.left, r.bottom - r.top);
        if w <= 0 || h <= 0 {
            return Err(failed(format!("the window has no area ({w}x{h})")));
        }
        let screen = GetDC(None);
        let memory = CreateCompatibleDC(Some(screen));
        let bitmap = CreateCompatibleBitmap(screen, w, h);
        let previous = SelectObject(memory, bitmap.into());
        let printed = PrintWindow(hwnd, memory, PW_RENDERFULLCONTENT).as_bool();
        // The bitmap must not be selected into a DC while GetDIBits reads it.
        SelectObject(memory, previous);
        let mut bgra = vec![0u8; w as usize * h as usize * 4];
        let mut info = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: w,
                // Negative: rows top to bottom.
                biHeight: -h,
                biPlanes: 1,
                biBitCount: 32,
                biCompression: BI_RGB.0,
                ..Default::default()
            },
            ..Default::default()
        };
        let rows = if printed {
            GetDIBits(memory, bitmap, 0, h as u32, Some(bgra.as_mut_ptr().cast()), &mut info, DIB_RGB_COLORS)
        } else {
            0
        };
        let _ = DeleteObject(bitmap.into());
        let _ = DeleteDC(memory);
        ReleaseDC(None, screen);
        if !printed {
            return Err(failed("PrintWindow failed"));
        }
        if rows != h {
            return Err(failed(format!("GetDIBits copied {rows} of {h} rows")));
        }
        Ok((w as u32, h as u32, bgra))
    }
}
