//! The query in the application: the key that starts a question at the prompt of the overlay, and the
//! query that the overlay shows. The agent keeps the query, and sends each change of it.
//!
//! Call each function on the main thread. The key itself is in [`crate::keys`].

use std::cell::RefCell;
use std::time::{Instant, SystemTime};

use custos_core::config;
use custos_core::lines::PROMPT;
use custos_core::query::{self, Key, Line, Query, State, Tone};

/// The query that shows, and the settings of the query.
struct Shown {
    query: Option<Query>,
    /// True when the history of the overlay has the closed query. Then the query shows there, and
    /// not after the history.
    recorded: bool,
    /// The `[query]` table of the configuration.
    settings: config::Query,
    /// The key that starts a question: the key of the configuration, or the key that the desktop bound.
    key: String,
    /// True when the service has a query.
    available: bool,
}

thread_local! {
    static SHOWN: RefCell<Shown> = RefCell::new(Shown {
        query: None,
        recorded: false,
        settings: config::Query::default(),
        key: config::Query::default().key,
        available: false,
    });
}

/// Applies the `[query]` table of the configuration.
pub fn configure(settings: &config::Query) {
    SHOWN.with_borrow_mut(|shown| {
        shown.key = settings.shortcut().to_string();
        shown.settings = settings.clone();
    });
    crate::overlay::render_query();
}

/// The `[query]` table of the configuration.
pub fn settings() -> config::Query {
    SHOWN.with_borrow(|shown| shown.settings.clone())
}

/// The scroll key with this name (see [`query::SCROLL_KEY_NAMES`]), or `None` for another key.
pub fn scroll_key(name: &str) -> Option<Key> {
    SHOWN.with_borrow(|shown| shown.settings.scroll_keys().key(name))
}

/// Sets the key that the desktop bound, which can differ from the key of the configuration.
#[cfg(target_os = "linux")]
pub fn set_key(key: String) {
    SHOWN.with_borrow_mut(|shown| shown.key = key);
    crate::overlay::render_query();
}

/// Sets whether the service has a query.
pub fn set_available(available: bool) {
    SHOWN.with_borrow_mut(|shown| shown.available = available);
    crate::overlay::render_query();
}

/// The amber line with the key and `/help`, while the service has a query and the configuration
/// shows it.
fn key_hint(shown: &Shown) -> Option<Line> {
    (shown.available && shown.settings.hint).then(|| Line {
        prompt: PROMPT,
        text: query::key_hint(&shown.key),
        tone: Tone::Input,
    })
}

/// Shows the new state of the query. Returns the text for a desktop notification when the overlay is
/// not open, and the user must read the new state.
pub fn set(query: &Query) -> Option<String> {
    let old_state = SHOWN.with_borrow_mut(|shown| {
        let old = shown
            .query
            .as_ref()
            .filter(|q| q.reference == query.reference)
            .map(|q| q.state);
        shown.query = Some(query.clone());
        if old.is_none() {
            shown.recorded = false;
        }
        old
    });
    // A closed query goes into the history of the overlay, in order with the messages.
    if query.state == State::Closed && old_state != Some(State::Closed) {
        let recorded = crate::overlay::record_query(query.lines(SystemTime::now()));
        SHOWN.with_borrow_mut(|shown| shown.recorded = recorded);
    }
    let overlay_open = crate::overlay::render_query();
    let must_read = matches!(query.state, State::Waiting | State::Closed) && old_state != Some(query.state);
    (must_read && !overlay_open).then(|| {
        let lines = query.lines(SystemTime::now());
        // The question of the user is the title of the notification, not a line of its text.
        lines
            .iter()
            .skip(usize::from(query.question.is_some()))
            .map(|line| line.text.as_str())
            .collect::<Vec<_>>()
            .join("\n")
    })
}

/// The lines of the query in the overlay, while the query is open and for the lifetime of its answer,
/// and the line with the key. They use at most `max` lines of `width` characters on the screen. A
/// longer text is cut, and a line tells the user that the key shows more.
pub fn overlay_lines(width: usize, max: usize) -> Vec<Line> {
    SHOWN.with_borrow(|shown| {
        let mut lines = match &shown.query {
            Some(query) if query.shows(Instant::now(), shown.settings.answer_lifetime()) => {
                query.lines(SystemTime::now())
            }
            _ => Vec::new(),
        };
        let hint = key_hint(shown);
        let tail = usize::from(hint.is_some());
        lines.extend(hint);
        query::fit(&lines, tail, width, max, &format!("{} shows more", shown.key))
    })
}

/// True while the query shows in the overlay: while it is open, and for the lifetime of its answer.
pub fn is_showing() -> bool {
    SHOWN.with_borrow(|shown| {
        shown
            .query
            .as_ref()
            .is_some_and(|query| query.shows(Instant::now(), shown.settings.answer_lifetime()))
    })
}

/// The overlay opened with an empty history: the last query shows after the history again.
pub fn history_cleared() {
    SHOWN.with_borrow_mut(|shown| shown.recorded = false);
}

/// The lines of the last query with its full text, while the user types a question. A closed query
/// that the history of the overlay has shows there instead.
pub fn full_lines() -> Vec<Line> {
    SHOWN.with_borrow(|shown| {
        shown
            .query
            .as_ref()
            .filter(|_| !shown.recorded)
            .map(|query| query.lines(SystemTime::now()))
            .unwrap_or_default()
    })
}

/// True while the query waits for an accept or a refusal.
pub fn is_waiting() -> bool {
    SHOWN.with_borrow(|shown| shown.query.as_ref().is_some_and(|q| q.state == State::Waiting))
}

/// Starts a question at the prompt of the overlay. Without the overlay, the key does nothing.
pub fn start() {
    if !crate::overlay::begin_input() {
        tracing::debug!("no question: the overlay is not open");
    }
}
