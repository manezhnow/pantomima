//! Screenshots on X11: `GetImage` of a rectangle of the root window.
//!
//! AT-SPI gives screen extents but no X window ids, so windows and elements alike are cut
//! out of the screen. Without a compositor, X keeps no pixels for covered windows, so what
//! covers the window shows in the picture.

use pantomima_core::{BackendError, Image};
use pantomima_protocol::Rect;
use x11rb::connection::Connection;
use x11rb::protocol::xproto::{ConnectionExt, ImageFormat, ImageOrder};
use x11rb::rust_connection::RustConnection;

pub struct Screen {
    conn: RustConnection,
    screen: usize,
}

impl Screen {
    pub fn connect() -> Result<Self, BackendError> {
        if std::env::var_os("DISPLAY").is_none() {
            let wayland = std::env::var_os("WAYLAND_DISPLAY").is_some();
            return Err(BackendError::Unsupported(if wayland {
                "screenshots need X11 (DISPLAY); Wayland is not supported yet".into()
            } else {
                "screenshots need an X11 display, and DISPLAY is not set".into()
            }));
        }
        let (conn, screen) =
            x11rb::connect(None).map_err(|e| BackendError::Other(format!("cannot connect to the X server: {e}")))?;
        Ok(Screen { conn, screen })
    }

    /// The pixels of `bounds` (screen coordinates), cut down to the part on the screen.
    pub fn capture(&self, bounds: Rect) -> Result<Image, BackendError> {
        let setup = self.conn.setup();
        let screen = &setup.roots[self.screen];
        let area = clip(bounds, screen.width_in_pixels, screen.height_in_pixels)
            .ok_or_else(|| BackendError::Other(format!("the element is off-screen (bounds {bounds:?})")))?;
        let x_err = |e: &dyn std::fmt::Display| BackendError::Other(format!("X11 GetImage: {e}"));
        let reply = self
            .conn
            .get_image(ImageFormat::Z_PIXMAP, screen.root, area.0, area.1, area.2, area.3, !0)
            .map_err(|e| x_err(&e))?
            .reply()
            .map_err(|e| x_err(&e))?;
        let bits_per_pixel =
            setup.pixmap_formats.iter().find(|f| f.depth == reply.depth).map(|f| f.bits_per_pixel).unwrap_or_default();
        let visual = screen
            .allowed_depths
            .iter()
            .flat_map(|d| d.visuals.iter())
            .find(|v| v.visual_id == reply.visual || (reply.visual == 0 && v.visual_id == screen.root_visual));
        let masks = visual.map(|v| (v.red_mask, v.green_mask, v.blue_mask));
        let lsb_first = setup.image_byte_order == ImageOrder::LSB_FIRST;
        let rgba = to_rgba(&reply.data, area.2 as usize, area.3 as usize, bits_per_pixel, masks, lsb_first)?;
        Ok(Image {
            width: area.2 as u32,
            height: area.3 as u32,
            rgba,
            scale: 1.0,
            bounds: Rect { x: area.0 as f64, y: area.1 as f64, width: area.2 as f64, height: area.3 as f64 },
        })
    }
}

/// `bounds` rounded to whole pixels and cut to a `width` x `height` screen, as
/// (x, y, width, height); `None` when nothing is left.
pub fn clip(bounds: Rect, width: u16, height: u16) -> Option<(i16, i16, u16, u16)> {
    let x0 = bounds.x.round().max(0.0);
    let y0 = bounds.y.round().max(0.0);
    let x1 = (bounds.x + bounds.width).round().min(width as f64);
    let y1 = (bounds.y + bounds.height).round().min(height as f64);
    (x1 > x0 && y1 > y0).then_some((x0 as i16, y0 as i16, (x1 - x0) as u16, (y1 - y0) as u16))
}

/// ZPixmap data of 24- or 32-bit TrueColor pixels to RGBA.
pub fn to_rgba(
    data: &[u8],
    width: usize,
    height: usize,
    bits_per_pixel: u8,
    masks: Option<(u32, u32, u32)>,
    lsb_first: bool,
) -> Result<Vec<u8>, BackendError> {
    let unsupported = || {
        BackendError::Unsupported(format!(
            "screenshots support 32-bit TrueColor X displays; this one has {bits_per_pixel} bits per pixel and masks {masks:x?}"
        ))
    };
    let (r, g, b) = masks.ok_or_else(unsupported)?;
    if bits_per_pixel != 32 || (r, g, b) != (0xff0000, 0xff00, 0xff) {
        return Err(unsupported());
    }
    // Rows of 32-bit pixels need no padding.
    let stride = width * 4;
    if data.len() < stride * height {
        return Err(BackendError::Other(format!("X11 GetImage returned {} bytes for {width}x{height}", data.len())));
    }
    let mut out = Vec::with_capacity(width * height * 4);
    for px in data[..stride * height].as_chunks::<4>().0 {
        let p = if lsb_first {
            u32::from_le_bytes([px[0], px[1], px[2], px[3]])
        } else {
            u32::from_be_bytes([px[0], px[1], px[2], px[3]])
        };
        out.extend_from_slice(&[(p >> 16) as u8, (p >> 8) as u8, p as u8, 255]);
    }
    Ok(out)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn clips_to_the_screen() {
        let r = |x, y, width, height| Rect { x, y, width, height };
        assert_eq!(clip(r(10.0, 20.0, 30.0, 40.0), 100, 100), Some((10, 20, 30, 40)));
        assert_eq!(clip(r(-10.0, 90.0, 30.0, 40.0), 100, 100), Some((0, 90, 20, 10)));
        assert_eq!(clip(r(200.0, 0.0, 30.0, 40.0), 100, 100), None);
    }

    #[test]
    fn converts_bgrx_pixels() {
        let data = [0x30, 0x20, 0x10, 0x00, 0xff, 0x00, 0x00, 0x00];
        let rgba = to_rgba(&data, 2, 1, 32, Some((0xff0000, 0xff00, 0xff)), true).unwrap();
        assert_eq!(rgba, vec![0x10, 0x20, 0x30, 255, 0, 0, 0xff, 255]);
        assert!(to_rgba(&data, 2, 1, 16, Some((0xf800, 0x7e0, 0x1f)), true).is_err());
    }
}
