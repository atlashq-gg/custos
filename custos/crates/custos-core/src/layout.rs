//! The place, the size, and the colors of the overlay on a monitor. The same rules apply on Linux and
//! on Windows.

use crate::config::{Color, Monitor, Overlay};

/// The distance from the top or bottom edge, in logical pixels, in addition to the offset.
pub const MARGIN: i32 = 16;
/// The distance from the left or right edge, in logical pixels.
pub const SIDE_MARGIN: i32 = 8;
/// A line wraps when it is wider than this share of the monitor width, in percent.
pub const MAX_LINE_WIDTH_PERCENT: i32 = 15;

/// A rectangle on the desktop, in pixels.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Rect {
    pub x: i32,
    pub y: i32,
    pub width: i32,
    pub height: i32,
}

/// The distance of the overlay from its top or bottom edge: the margin, and the offset, which is a share
/// of the monitor height. `scale` is the number of pixels of the monitor in one logical pixel.
#[must_use]
pub fn offset(height: i32, settings: &Overlay, scale: f64) -> i32 {
    scaled(MARGIN, scale) + height * i32::from(settings.offset) / 100
}

/// The distance of the overlay from its left or right edge: the side margin, and the horizontal
/// offset, which is a share of the monitor width. The overlay stays on the monitor. `scale` is the
/// number of pixels of the monitor in one logical pixel.
#[must_use]
pub fn side_offset(width: i32, settings: &Overlay, scale: f64) -> i32 {
    let offset = scaled(SIDE_MARGIN, scale) + width * i32::from(settings.horizontal_offset) / 100;
    offset.min(width - line_width(width))
}

/// The width of the overlay on a monitor of `width` pixels.
fn line_width(width: i32) -> i32 {
    width * MAX_LINE_WIDTH_PERCENT / 100
}

/// The area of the overlay on `monitor`. It is as wide as the longest line, and it goes from the offset
/// to the margin at the other edge. Its anchor corner is at the offsets from the same corner of the
/// monitor.
#[must_use]
pub fn area(monitor: Rect, settings: &Overlay, scale: f64) -> Rect {
    let anchor = settings.anchor;
    let (offset, margin, side) = (
        offset(monitor.height, settings, scale),
        scaled(MARGIN, scale),
        side_offset(monitor.width, settings, scale),
    );
    let width = line_width(monitor.width);
    Rect {
        x: if anchor.is_left() {
            monitor.x + side
        } else {
            monitor.x + monitor.width - side - width
        },
        y: monitor.y + if anchor.is_top() { offset } else { margin },
        width,
        height: (monitor.height - offset - margin).max(1),
    }
}

/// The indexes of the monitors, from left to right and from top to bottom.
#[must_use]
pub fn order(monitors: &[Rect]) -> Vec<usize> {
    let mut indexes: Vec<_> = (0..monitors.len()).collect();
    indexes.sort_by_key(|&i| (monitors[i].x, monitors[i].y));
    indexes
}

/// The index in `monitors` of the monitor of the overlay for `monitor` of the configuration.
/// `primary` is the index of the primary monitor, when the desktop names one. `game` finds the
/// monitor of the game. A number counts the monitors from left to right, then from top to bottom. A
/// number above the count gives the primary monitor. `None` lets the desktop select the monitor.
#[must_use]
pub fn choose_monitor(
    monitor: Monitor,
    monitors: &[Rect],
    primary: Option<usize>,
    game: impl FnOnce() -> Option<usize>,
) -> Option<usize> {
    let primary = primary.or_else(|| (!monitors.is_empty()).then_some(0));
    match monitor {
        Monitor::Game => game(),
        Monitor::Primary => primary,
        Monitor::Number(number) => order(monitors).get(usize::from(number.get()) - 1).copied().or_else(|| {
            tracing::debug!(
                "no monitor {number} of {}: the overlay uses the primary monitor",
                monitors.len()
            );
            primary
        }),
    }
}

/// The colors of the configuration as CSS for GTK on Linux, after `dist/overlay.css`: the color of
/// each kind of line, with a glow of the same color, and a dark shadow that keeps the text readable on
/// a light scene. It uses only properties that GTK knows.
#[must_use]
pub fn style(settings: &Overlay) -> String {
    let rule = |selector: &str, color: Color| {
        format!(
            "#custos-overlay label{selector} {{ color: {color}; text-shadow: 0 0 4px {}, 1px 1px 2px rgba(0, 0, 0, \
             0.9); }}\n",
            glow(color)
        )
    };
    [
        rule("", settings.text_color),
        rule(".custos-error", settings.error_color),
        rule(".custos-input", settings.input_color),
    ]
    .concat()
}

/// The colors of the configuration as CSS custom properties for the page on Windows, which sets them
/// on its body (`dist/overlay.js`). The rules of `dist/overlay-layout.css` use them as [`style`] does.
/// The content security policy of the page refuses a style sheet from a script, but not a property.
#[must_use]
pub fn colors(settings: &Overlay) -> [(&'static str, String); 6] {
    [
        ("--text-color", settings.text_color.to_string()),
        ("--text-glow", glow(settings.text_color)),
        ("--error-color", settings.error_color.to_string()),
        ("--error-glow", glow(settings.error_color)),
        ("--input-color", settings.input_color.to_string()),
        ("--input-glow", glow(settings.input_color)),
    ]
}

/// The glow around the text: the color, partly transparent.
fn glow(Color { red, green, blue }: Color) -> String {
    format!("rgba({red}, {green}, {blue}, 0.7)")
}

#[expect(clippy::cast_possible_truncation, reason = "a margin is small")]
fn scaled(pixels: i32, scale: f64) -> i32 {
    (f64::from(pixels) * scale).round() as i32
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::config::Anchor;

    const MONITOR: Rect = Rect {
        x: 1920,
        y: 0,
        width: 2000,
        height: 1000,
    };

    fn settings(anchor: Anchor) -> Overlay {
        Overlay {
            anchor,
            offset: 30,
            ..Overlay::default()
        }
    }

    #[test]
    fn style_has_each_color_with_its_glow() {
        let settings = Overlay {
            error_color: Color::rgb(1, 2, 3),
            ..Overlay::default()
        };
        let style = style(&settings);
        assert!(style.contains("#custos-overlay label { color: #00ff41; text-shadow: 0 0 4px rgba(0, 255, 65, 0.7)"));
        assert!(style.contains("label.custos-error { color: #010203; text-shadow: 0 0 4px rgba(1, 2, 3, 0.7)"));
        assert!(style.contains("label.custos-input { color: #ffb000;"));
    }

    #[test]
    fn colors_are_properties_with_their_glow() {
        let settings = Overlay {
            input_color: Color::rgb(1, 2, 3),
            ..Overlay::default()
        };
        let colors = colors(&settings);
        assert!(colors.contains(&("--text-color", "#00ff41".to_owned())));
        assert!(colors.contains(&("--text-glow", "rgba(0, 255, 65, 0.7)".to_owned())));
        assert!(colors.contains(&("--error-color", "#ff4141".to_owned())));
        assert!(colors.contains(&("--input-color", "#010203".to_owned())));
        assert!(colors.contains(&("--input-glow", "rgba(1, 2, 3, 0.7)".to_owned())));
    }

    #[test]
    fn top_left_area_starts_at_the_offset() {
        let area = area(MONITOR, &settings(Anchor::TopLeft), 1.0);
        assert_eq!(
            area,
            Rect {
                x: 1928,
                y: 316,
                width: 300,
                height: 668,
            }
        );
    }

    #[test]
    fn bottom_right_area_ends_at_the_offset() {
        let area = area(MONITOR, &settings(Anchor::BottomRight), 1.0);
        assert_eq!(area.x + area.width, MONITOR.x + MONITOR.width - SIDE_MARGIN);
        assert_eq!(area.y, MARGIN);
        assert_eq!(
            area.y + area.height,
            MONITOR.height - offset(MONITOR.height, &settings(Anchor::BottomRight), 1.0)
        );
    }

    #[test]
    fn horizontal_offset_moves_the_area_from_the_side_of_the_anchor() {
        let moved = |anchor| Overlay {
            horizontal_offset: 10,
            ..settings(anchor)
        };
        let left = area(MONITOR, &moved(Anchor::TopLeft), 1.0);
        assert_eq!(left.x, MONITOR.x + SIDE_MARGIN + 200);
        let right = area(MONITOR, &moved(Anchor::BottomRight), 1.0);
        assert_eq!(right.x + right.width, MONITOR.x + MONITOR.width - SIDE_MARGIN - 200);
        // The largest offset keeps the area on the monitor.
        let most = area(
            MONITOR,
            &Overlay {
                horizontal_offset: crate::config::MAX_HORIZONTAL_OFFSET,
                ..settings(Anchor::TopLeft)
            },
            1.0,
        );
        assert_eq!(most.x + most.width, MONITOR.x + MONITOR.width);
    }

    #[test]
    fn margins_follow_the_scale() {
        let area = area(MONITOR, &settings(Anchor::TopLeft), 1.5);
        assert_eq!((area.x, area.y), (1920 + 12, 24 + 300));
    }

    #[test]
    fn monitor_number_counts_from_left_to_right() {
        let rect = |x, y| Rect {
            x,
            y,
            width: 1920,
            height: 1080,
        };
        let monitors = [rect(1920, 0), rect(0, 0), rect(0, 1080)];
        let number = |n| Monitor::Number(std::num::NonZeroU8::new(n).unwrap());
        let choose = |monitor, primary| choose_monitor(monitor, &monitors, primary, || Some(2));
        assert_eq!(choose(number(1), None), Some(1));
        assert_eq!(choose(number(2), None), Some(2));
        assert_eq!(choose(number(3), None), Some(0));
        assert_eq!(
            choose(number(4), Some(2)),
            Some(2),
            "a number above the count is the primary"
        );
        assert_eq!(choose(Monitor::Primary, None), Some(0), "with no primary, the first");
        assert_eq!(choose(Monitor::Game, None), Some(2));
        assert_eq!(choose_monitor(Monitor::Primary, &[], None, || None), None);
    }
}
