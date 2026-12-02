//! Screenshots with GDI: `PrintWindow` renders a top-level window into a bitmap, even
//! when other windows cover it; `BitBlt` from the screen is the fallback.

use pantomima_core::{BackendError, Image};
use pantomima_protocol::Rect;
use windows::Win32::Foundation::{HWND, RECT};
use windows::Win32::Graphics::Gdi::{
    BitBlt, CreateCompatibleBitmap, CreateCompatibleDC, DeleteDC, DeleteObject, GetDC, GetDIBits, ReleaseDC,
    SelectObject, BITMAPINFO, BITMAPINFOHEADER, BI_RGB, CAPTUREBLT, DIB_RGB_COLORS, SRCCOPY,
};
use windows::Win32::Storage::Xps::{PrintWindow, PRINT_WINDOW_FLAGS};
use windows::Win32::UI::WindowsAndMessaging::{GetWindowRect, IsIconic};

/// Also capture DirectComposition and DirectX content (Windows 8.1+).
const PW_RENDERFULLCONTENT: PRINT_WINDOW_FLAGS = PRINT_WINDOW_FLAGS(2);

/// The pixels of `area` (screen coordinates), taken from the top-level window `hwnd` and cut
/// down to the part inside that window.
pub fn capture(hwnd: HWND, area: Rect) -> Result<Image, BackendError> {
    unsafe {
        if IsIconic(hwnd).as_bool() {
            return Err(BackendError::Other("the window is minimized".into()));
        }
        let mut wr = RECT::default();
        GetWindowRect(hwnd, &mut wr).map_err(|e| BackendError::Other(format!("GetWindowRect: {e}")))?;
        let (ww, wh) = (wr.right - wr.left, wr.bottom - wr.top);
        let (x0, y0) = ((area.x.round() as i32).max(wr.left), (area.y.round() as i32).max(wr.top));
        let x1 = ((area.x + area.width).round() as i32).min(wr.right);
        let y1 = ((area.y + area.height).round() as i32).min(wr.bottom);
        if ww <= 0 || wh <= 0 || x1 <= x0 || y1 <= y0 {
            return Err(BackendError::Other(format!("the element is outside its window (bounds {area:?})")));
        }

        let screen = GetDC(None);
        let memory = CreateCompatibleDC(Some(screen));
        let bitmap = CreateCompatibleBitmap(screen, ww, wh);
        let previous = SelectObject(memory, bitmap.into());
        let mut ok = PrintWindow(hwnd, memory, PW_RENDERFULLCONTENT).as_bool();
        if !ok {
            ok = BitBlt(memory, 0, 0, ww, wh, Some(screen), wr.left, wr.top, SRCCOPY | CAPTUREBLT).is_ok();
        }
        let mut bgra = vec![0u8; ww as usize * wh as usize * 4];
        let mut info = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: ww,
                // Negative: rows top to bottom.
                biHeight: -wh,
                biPlanes: 1,
                biBitCount: 32,
                biCompression: BI_RGB.0,
                ..Default::default()
            },
            ..Default::default()
        };
        // The bitmap must not be selected into a DC while GetDIBits reads it.
        SelectObject(memory, previous);
        let rows = if ok {
            GetDIBits(memory, bitmap, 0, wh as u32, Some(bgra.as_mut_ptr().cast()), &mut info, DIB_RGB_COLORS)
        } else {
            0
        };
        let _ = DeleteObject(bitmap.into());
        let _ = DeleteDC(memory);
        ReleaseDC(None, screen);
        if !ok {
            return Err(BackendError::Other("neither PrintWindow nor BitBlt could capture the window".into()));
        }
        if rows != wh {
            return Err(BackendError::Other(format!("GetDIBits copied {rows} of {wh} rows")));
        }

        let (w, h) = ((x1 - x0) as usize, (y1 - y0) as usize);
        let (dx, dy) = ((x0 - wr.left) as usize, (y0 - wr.top) as usize);
        let mut rgba = Vec::with_capacity(w * h * 4);
        for row in dy..dy + h {
            let start = (row * ww as usize + dx) * 4;
            for px in bgra[start..start + w * 4].as_chunks::<4>().0 {
                rgba.extend_from_slice(&[px[2], px[1], px[0], 255]);
            }
        }
        Ok(Image {
            width: w as u32,
            height: h as u32,
            rgba,
            scale: 1.0,
            bounds: Rect { x: x0 as f64, y: y0 as f64, width: w as f64, height: h as f64 },
        })
    }
}
