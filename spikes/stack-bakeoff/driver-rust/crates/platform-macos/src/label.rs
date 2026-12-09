//! Pure helpers of the AX read: naming table rows by their text, and judging what is off screen.

use spike_model::Bounds;

/// The static texts a read saw at and right below one element.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Texts {
    /// The element's own AXValue, when it is a static text.
    pub own: Option<String>,
    /// The first static text among its children.
    pub first_child: Option<String>,
}

/// A table or outline row has no title. Like VoiceOver, name it by its cells: the first static text
/// in each cell (the cell itself, or one of its children), joined with spaces.
pub fn row_label(cells: &[Texts]) -> Option<String> {
    let parts: Vec<&str> =
        cells.iter().filter_map(|c| c.own.as_deref().or(c.first_child.as_deref())).filter(|s| !s.is_empty()).collect();
    (!parts.is_empty()).then(|| parts.join(" "))
}

pub fn intersect(a: Bounds, b: Bounds) -> Option<Bounds> {
    let x0 = a.x.max(b.x);
    let y0 = a.y.max(b.y);
    let x1 = (a.x + a.w).min(b.x + b.w);
    let y1 = (a.y + a.h).min(b.y + b.h);
    (x1 > x0 && y1 > y0).then_some(Bounds { x: x0, y: y0, w: x1 - x0, h: y1 - y0 })
}

/// AX has no "offscreen": an element is off screen when it has no area, or lies wholly outside
/// what its window and enclosing scroll areas show (`clip`). Without bounds it is taken as on screen.
pub fn is_offscreen(bounds: Option<Bounds>, clip: Option<Bounds>) -> bool {
    let Some(b) = bounds else { return false };
    if b.w <= 0.0 || b.h <= 0.0 {
        return true;
    }
    clip.is_some_and(|c| intersect(b, c).is_none())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn t(own: Option<&str>, first_child: Option<&str>) -> Texts {
        Texts { own: own.map(Into::into), first_child: first_child.map(Into::into) }
    }

    #[test]
    fn rows_are_named_by_their_cells() {
        assert_eq!(row_label(&[t(Some("Part 0001"), None)]), Some("Part 0001".into()));
        assert_eq!(row_label(&[t(None, Some("Ivanov")), t(None, Some("42"))]), Some("Ivanov 42".into()));
        assert_eq!(row_label(&[t(None, None), t(Some(""), None)]), None);
        assert_eq!(row_label(&[]), None);
    }

    #[test]
    fn offscreen_is_outside_the_clip_or_empty() {
        let window = Bounds { x: 0.0, y: 0.0, w: 300.0, h: 400.0 };
        let visible = Bounds { x: 10.0, y: 10.0, w: 100.0, h: 20.0 };
        let below = Bounds { x: 10.0, y: 30_000.0, w: 100.0, h: 20.0 };
        assert!(!is_offscreen(Some(visible), Some(window)));
        assert!(is_offscreen(Some(below), Some(window)));
        assert!(is_offscreen(Some(Bounds { w: 0.0, ..visible }), Some(window)));
        assert!(!is_offscreen(None, Some(window)));
        assert!(!is_offscreen(Some(below), None));
        assert_eq!(intersect(window, visible), Some(visible));
    }
}
