//! Screenshots on X11: `GetImage` of a rectangle of the root window.
//!
//! AT-SPI gives screen extents but no X window ids, so windows and elements alike are cut
//! out of the screen. Without a compositor, X keeps no pixels for covered windows, so what
//! covers the window shows in the picture.

use pantomima_core::{BackendError, Image};
use pantomima_protocol::Rect;
use x11rb::connection::Connection;
use x11rb::protocol::xproto::{
    AtomEnum, ClientMessageEvent, ConfigureWindowAux, ConnectionExt, EventMask, ImageFormat, ImageOrder, InputFocus,
    StackMode, Window,
};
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

    /// Where the content of a top-level window of process `pid` starts on the screen: the
    /// client window's origin plus GTK's client-side shadow (`_GTK_FRAME_EXTENTS`). Several
    /// windows of the process are told apart by `title`, then by `size` (without the shadow).
    pub fn content_origin(&self, pid: u32, title: &str, size: (i32, i32)) -> Option<(i32, i32)> {
        self.find_window(pid, title, size).map(|(_, at)| at)
    }

    /// Make a top-level window of process `pid` the active one, as a pager asks the window
    /// manager to (`_NET_ACTIVE_WINDOW`), or without a window manager, by giving it the input
    /// focus. The window is picked as in [`Screen::content_origin`].
    pub fn activate(&self, pid: u32, title: &str, size: (i32, i32)) -> Result<(), BackendError> {
        let x = |e: String| BackendError::Other(format!("X11: {e}"));
        let (window, _) = self
            .find_window(pid, title, size)
            .ok_or_else(|| BackendError::NotActionable("cannot find the element's X11 window".into()))?;
        let root = self.conn.setup().roots[self.screen].root;
        let active = self.atom("_NET_ACTIVE_WINDOW");
        let managed = self.atom("_NET_SUPPORTING_WM_CHECK").is_some_and(|check| {
            self.conn
                .get_property(false, root, check, AtomEnum::WINDOW, 0, 1)
                .ok()
                .and_then(|c| c.reply().ok())
                .is_some_and(|r| r.value_len > 0)
        });
        match active {
            Some(active) if managed => {
                // Source 2: a pager, which window managers obey without focus-stealing checks.
                let event = ClientMessageEvent::new(32, window, active, [2, 0, 0, 0, 0]);
                self.conn
                    .send_event(false, root, EventMask::SUBSTRUCTURE_REDIRECT | EventMask::SUBSTRUCTURE_NOTIFY, event)
                    .map_err(|e| x(e.to_string()))?;
            }
            _ => {
                self.conn
                    .configure_window(window, &ConfigureWindowAux::new().stack_mode(StackMode::ABOVE))
                    .map_err(|e| x(e.to_string()))?;
                self.conn
                    .set_input_focus(InputFocus::PARENT, window, x11rb::CURRENT_TIME)
                    .map_err(|e| x(e.to_string()))?;
            }
        }
        self.conn.flush().map_err(|e| x(e.to_string()))
    }

    /// Whether the X input focus is in a top-level window of process `pid` (picked as in
    /// [`Screen::content_origin`]) or in one of its subwindows. `None` when the window is not
    /// found.
    pub fn has_focus(&self, pid: u32, title: &str, size: (i32, i32)) -> Option<bool> {
        let (window, _) = self.find_window(pid, title, size)?;
        let root = self.conn.setup().roots[self.screen].root;
        let mut focus = self.conn.get_input_focus().ok()?.reply().ok()?.focus;
        for _ in 0..32 {
            if focus == window {
                return Some(true);
            }
            if focus == root || focus == x11rb::NONE || focus == 1 {
                return Some(false);
            }
            focus = self.conn.query_tree(focus).ok()?.reply().ok()?.parent;
        }
        Some(false)
    }

    fn atom(&self, name: &str) -> Option<u32> {
        self.conn.intern_atom(false, name.as_bytes()).ok()?.reply().ok().map(|r| r.atom)
    }

    /// A top-level client window of process `pid` and where its content starts.
    fn find_window(&self, pid: u32, title: &str, size: (i32, i32)) -> Option<(Window, (i32, i32))> {
        let atom = |name: &str| self.atom(name);
        let (pid_atom, name_atom, utf8, frame_atom) =
            (atom("_NET_WM_PID")?, atom("_NET_WM_NAME")?, atom("UTF8_STRING")?, atom("_GTK_FRAME_EXTENTS")?);
        let root = self.conn.setup().roots[self.screen].root;
        let cardinals = |w: Window, prop: u32| -> Vec<u32> {
            self.conn
                .get_property(false, w, prop, AtomEnum::CARDINAL, 0, 4)
                .ok()
                .and_then(|c| c.reply().ok())
                .and_then(|r| r.value32().map(|v| v.collect()))
                .unwrap_or_default()
        };
        let mut candidates = Vec::new();
        for w in self.client_windows(root, &atom) {
            if cardinals(w, pid_atom).first() != Some(&pid) {
                continue;
            }
            let name = self
                .conn
                .get_property(false, w, name_atom, utf8, 0, 1024)
                .ok()
                .and_then(|c| c.reply().ok())
                .map(|r| String::from_utf8_lossy(&r.value).into_owned())
                .unwrap_or_default();
            let Some(geometry) = self.conn.get_geometry(w).ok().and_then(|c| c.reply().ok()) else { continue };
            let Some(origin) = self.conn.translate_coordinates(w, root, 0, 0).ok().and_then(|c| c.reply().ok()) else {
                continue;
            };
            // left, right, top, bottom
            let frame = cardinals(w, frame_atom);
            let f = |i: usize| frame.get(i).copied().unwrap_or(0) as i32;
            let content = (i32::from(geometry.width) - f(0) - f(1), i32::from(geometry.height) - f(2) - f(3));
            let at = (i32::from(origin.dst_x) + f(0), i32::from(origin.dst_y) + f(2));
            candidates.push((name == title, content == size, (w, at)));
        }
        type Candidate = (bool, bool, (Window, (i32, i32)));
        let pick = |want: fn(&Candidate) -> bool| {
            let found: Vec<_> = candidates.iter().filter(|c| want(c)).collect();
            (found.len() == 1).then(|| found[0].2)
        };
        pick(|c| c.0 && c.1).or_else(|| pick(|c| c.0)).or_else(|| pick(|c| c.1)).or_else(|| pick(|_| true))
    }

    /// Top-level client windows: the window manager's `_NET_CLIENT_LIST`, or without one, the
    /// root's children and their children (a reparenting window manager's frames).
    fn client_windows(&self, root: Window, atom: &impl Fn(&str) -> Option<u32>) -> Vec<Window> {
        let listed = atom("_NET_CLIENT_LIST").and_then(|list| {
            let reply = self.conn.get_property(false, root, list, AtomEnum::WINDOW, 0, 4096).ok()?.reply().ok()?;
            let windows: Vec<Window> = reply.value32()?.collect();
            (!windows.is_empty()).then_some(windows)
        });
        if let Some(windows) = listed {
            return windows;
        }
        let children = |w: Window| self.conn.query_tree(w).ok().and_then(|c| c.reply().ok()).map(|r| r.children);
        let top = children(root).unwrap_or_default();
        let mut out = top.clone();
        for w in top {
            out.extend(children(w).unwrap_or_default());
        }
        out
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
