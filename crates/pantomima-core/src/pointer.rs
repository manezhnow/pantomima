//! Where pointer input goes, shared by every backend.
//!
//! Backends use synthesized pointer input for a click on an element with no
//! accessibility action, and for gestures only a pointer can make (hover, right and
//! double click, wheel, drag). These checks keep that input from landing anywhere
//! other than the element.

use pantomima_protocol::Rect;

use crate::backend::BackendError;

/// The centre of `bounds`, if it lies on one of `screens`.
///
/// Refuses elements without bounds, with an empty box, or whose centre is off every screen.
/// An empty `screens` list means the backend could not tell, and skips the screen check.
pub fn click_point(bounds: Option<&Rect>, screens: &[Rect]) -> Result<(f64, f64), BackendError> {
    let b = bounds.ok_or_else(|| {
        BackendError::NotActionable("the element reports no bounds, so there is nowhere to point the pointer".into())
    })?;
    if !(b.width > 0.0 && b.height > 0.0) {
        return Err(BackendError::NotActionable(format!(
            "the element has an empty box ({}x{}), so there is nowhere to point the pointer",
            b.width, b.height
        )));
    }
    let (x, y) = (b.x + b.width / 2.0, b.y + b.height / 2.0);
    if !screens.is_empty() && !screens.iter().any(|s| contains(s, x, y)) {
        return Err(BackendError::OffScreen(format!(
            "the element's centre ({x}, {y}) is off-screen; scroll it into view or move its window"
        )));
    }
    Ok((x, y))
}

fn contains(r: &Rect, x: f64, y: f64) -> bool {
    x >= r.x && y >= r.y && x < r.x + r.width && y < r.y + r.height
}

/// How the element found at the click point relates to the element we want to click.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Hit {
    /// The target itself, or something inside it: the click reaches the target.
    Target,
    /// A container of the target: nothing the tree knows of covers it.
    Ancestor,
    /// Something else is on top.
    Covered,
}

/// Classify a hit test. `hit_ancestors` is the hit element followed by its ancestors, and
/// `target_ancestors` the target followed by its ancestors; `same` compares two elements.
pub fn classify_hit<T>(hit_ancestors: &[T], target_ancestors: &[T], same: impl Fn(&T, &T) -> bool) -> Hit {
    let (Some(hit), Some(target)) = (hit_ancestors.first(), target_ancestors.first()) else {
        return Hit::Covered;
    };
    if hit_ancestors.iter().any(|h| same(h, target)) {
        Hit::Target
    } else if target_ancestors.iter().any(|t| same(t, hit)) {
        Hit::Ancestor
    } else {
        Hit::Covered
    }
}

/// The error for a pointer target covered by `what`.
pub fn covered(what: &str) -> BackendError {
    BackendError::NotActionable(format!(
        "the element's centre is covered by {what}; pointer input would land there instead"
    ))
}

/// How many pointer moves a drag makes between pressing and releasing the button.
/// Toolkits start a drag only after the pointer has moved a few pixels with the
/// button down, and some only look at motion events, so the drag goes in steps.
pub const DRAG_STEPS: u32 = 10;

/// The points a drag from `from` to `to` moves through, after pressing at `from`:
/// `DRAG_STEPS` evenly spaced points that end exactly at `to`.
pub fn drag_path(from: (f64, f64), to: (f64, f64)) -> Vec<(f64, f64)> {
    (1..=DRAG_STEPS)
        .map(|i| {
            let t = f64::from(i) / f64::from(DRAG_STEPS);
            (from.0 + (to.0 - from.0) * t, from.1 + (to.1 - from.1) * t)
        })
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn rect(x: f64, y: f64, width: f64, height: f64) -> Rect {
        Rect { x, y, width, height }
    }

    #[test]
    fn clicks_the_centre() {
        let screen = rect(0.0, 0.0, 1920.0, 1080.0);
        assert_eq!(click_point(Some(&rect(10.0, 20.0, 100.0, 40.0)), &[screen]).unwrap(), (60.0, 40.0));
        // A second monitor left of the primary one.
        let left = rect(-1280.0, 0.0, 1280.0, 1024.0);
        assert_eq!(click_point(Some(&rect(-500.0, 10.0, 20.0, 20.0)), &[screen, left]).unwrap(), (-490.0, 20.0));
        // Unknown screens: no screen check.
        assert_eq!(click_point(Some(&rect(5000.0, 0.0, 2.0, 2.0)), &[]).unwrap(), (5001.0, 1.0));
    }

    #[test]
    fn refuses_missing_empty_and_off_screen_bounds() {
        let screen = [rect(0.0, 0.0, 1920.0, 1080.0)];
        for bounds in [None, Some(rect(10.0, 10.0, 0.0, 30.0))] {
            let e = click_point(bounds.as_ref(), &screen).unwrap_err();
            assert!(matches!(e, BackendError::NotActionable(_)), "{bounds:?}: {e:?}");
        }
        // Off-screen is its own error, so the engine can scroll the element into view.
        let e = click_point(Some(&rect(3000.0, 10.0, 50.0, 30.0)), &screen).unwrap_err();
        assert!(matches!(e, BackendError::OffScreen(_)), "{e:?}");
    }

    #[test]
    fn drags_in_steps_that_end_on_the_target() {
        let path = drag_path((10.0, 20.0), (110.0, 70.0));
        assert_eq!(path.len(), DRAG_STEPS as usize);
        assert_eq!(path[0], (20.0, 25.0));
        assert_eq!(*path.last().unwrap(), (110.0, 70.0));
    }

    #[test]
    fn classifies_hits() {
        let same = |a: &&str, b: &&str| a == b;
        // Hit a label inside the button.
        assert_eq!(classify_hit(&["label", "button", "window"], &["button", "window"], same), Hit::Target);
        assert_eq!(classify_hit(&["button", "window"], &["button", "window"], same), Hit::Target);
        assert_eq!(classify_hit(&["window"], &["button", "window"], same), Hit::Ancestor);
        assert_eq!(classify_hit(&["popup", "window"], &["button", "window"], same), Hit::Covered);
        assert_eq!(classify_hit(&["other app"], &["button", "window"], same), Hit::Covered);
        assert_eq!(classify_hit(&[], &["button"], same), Hit::Covered);
    }
}
