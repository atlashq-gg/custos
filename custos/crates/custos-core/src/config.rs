//! The configuration file: `$XDG_CONFIG_HOME/custos/config.toml` on Linux, and
//! `%APPDATA%\custos\config.toml` on Windows.

use std::path::{Path, PathBuf};
use std::time::Duration;

use serde::Deserialize;
use tokio::sync::mpsc;
use url::Url;

/// The interval between two uploads when the file does not set one.
pub const DEFAULT_UPLOAD_INTERVAL_SECONDS: u64 = 300;
/// The time with no change of the file before an upload, when the file does not set one.
pub const DEFAULT_UPLOAD_DELAY_SECONDS: u64 = 10;
/// The time after the start of the watch when Custos ignores the changes of the file, when the file
/// does not set one.
pub const DEFAULT_UPLOAD_START_DELAY_SECONDS: u64 = 60;

/// The service of Custos when the file sets none.
pub const DEFAULT_SERVICE_URL: &str = "https://optio.atlashq.gg";

/// The content of a new configuration file, with the paths of this user. Custos writes it when no file
/// exists. Each value is the default, or an example in a comment.
#[must_use]
pub fn template() -> String {
    format!(
        r#"# Custos configuration.

# The URL of the service. Custos gets all other settings from its discovery document.
# service_url = "{DEFAULT_SERVICE_URL}"

# The shortest time between two uploads, in seconds. The service can set a longer time.
# upload_interval_seconds = {DEFAULT_UPLOAD_INTERVAL_SECONDS}

# The time with no change of the map data file before Custos sends it, in seconds. Each change starts
# this time again, so that a set of map refreshes goes in one upload.
# upload_delay_seconds = {DEFAULT_UPLOAD_DELAY_SECONDS}

# The time after the start of Foxhole when Custos ignores the changes of the map data file, in seconds.
# The file is old when the game starts. Custos sends the first change after this time.
# upload_start_delay_seconds = {DEFAULT_UPLOAD_START_DELAY_SECONDS}

# Quit Custos when Foxhole stops. Custos quits only after it saw Foxhole run.
# quit_with_game = false

# Ask GitHub for a newer stable release of Custos when Custos starts. The request sends only the
# version of Custos.
# check_for_updates = true
{platform}{rest}{log}"#,
        platform = platform_template(),
        rest = REST_OF_TEMPLATE.replace("{monitor}", &Monitor::default().to_string()),
        log = log_template(),
    )
}

/// The lines of the template about the save folder, with the paths of this user.
#[cfg(not(windows))]
fn platform_template() -> String {
    let steam = dirs::home_dir()
        .unwrap_or_else(|| PathBuf::from("/home/user"))
        .join(".local/share/Steam");
    let save_dir = steam.join(crate::locate::SAVE_DIR_IN_LIBRARY);
    format!(
        r"
# The folder that holds the save files of Foxhole. Custos finds it in the Proton prefix when this is not set.
# save_dir = {}

# The Steam folder. Custos tries the usual locations when this is not set.
# steam_root = {}
",
        toml_path(&save_dir),
        toml_path(&steam)
    )
}

/// The lines of the template about the save folder, with the default folder of this user.
#[cfg(windows)]
fn platform_template() -> String {
    let save_dir = crate::locate::windows_save_dir()
        .unwrap_or_else(|| PathBuf::from(r"C:\Users\user\AppData\Local\Foxhole\Saved\SaveGames"));
    format!(
        r"
# The folder that holds the save files of Foxhole. Default: %LOCALAPPDATA%\Foxhole\Saved\SaveGames.
# save_dir = {}
",
        toml_path(&save_dir)
    )
}

/// The lines of the template about the log of the application, with the default file of this user.
fn log_template() -> String {
    let file = Log::default()
        .path()
        .map(|path| format!("# file = {}", toml_path(&path)))
        .unwrap_or_default();
    format!(
        r#"
# The log of the application, on the standard output and in a file. The environment variable
# RUST_LOG replaces the level.
# [log]
# The file. At 5 MiB it becomes the older file, for example custos.1.log, and a new file starts.
# Custos reads this key only when it starts.
{file}
# The level: "error", "warn", "info", "debug", "trace", or a filter such as "info,custos=debug".
# level = "{DEFAULT_LOG_LEVEL}"
"#
    )
}

/// A path as a TOML string, with the escapes that it needs.
fn toml_path(path: &Path) -> String {
    toml::Value::String(path.display().to_string()).to_string()
}

/// The lines of the template that are the same on each platform.
const REST_OF_TEMPLATE: &str = r##"
# The overlay shows the messages above the game while Foxhole runs. Without it, Custos shows
# desktop notifications.
# [overlay]
# enabled = true
# The corner of the screen: "top-left", "top-right", "bottom-left", or "bottom-right".
# anchor = "top-left"
# The distance from the top or bottom edge, in percent of the monitor height, from 0 to 90. In the
# top left corner, the default puts the overlay below the notifications of the game.
# offset = 28
# The distance from the left or right edge, in percent of the monitor width, from 0 to 85.
# horizontal_offset = 0
# The side to which the lines justify: "left" or "right". The anchor sets only the corner.
# align = "left"
# The most messages, and the most lines on the screen, that the overlay shows, from 1 to 30. The
# stricter limit applies. A line that wraps counts as more lines. The question and its answer use at
# most half of the lines. An older line is hidden, and it comes back when a newer message goes.
# messages = 6
# lines = 20
# The colors of the text, as "#rrggbb": the messages, the errors, and the lines of the input (the
# prompt of a question, and the key). The glow has the color of its text.
# text_color = "#00ff41"
# error_color = "#ff4141"
# input_color = "#ffb000"
# The monitor: "game" (the monitor of Foxhole, on Linux only), "primary", or a number from 1. The
# number counts the monitors from left to right, then from top to bottom.
# monitor = {monitor}
# The time with nothing to show after which the overlay hides, in seconds, from 0 to 3600. A new
# message or the key of a question shows it again. 0 keeps the overlay visible.
# hide_after_seconds = 0
# The key that switches the overlay off and on, until the next change of this file. The tray menu has
# the same function.
# toggle_key = "Ctrl+Alt+O"

# The filter of the messages of the service, in the overlay and in the desktop notifications. An entry
# is the type of an event, or the kind of a message: "event", "notice", "reminder", or "alert". Errors
# and the messages of a question always show.
# [filter]
# With "blocklist", the messages that blocklist names do not show. With "allowlist", only the
# messages that allowlist names show.
# mode = "blocklist"
# blocklist = []
# allowlist = [
#     "stockpile.changed",     # The items of a stockpile changed.
#     "stockpile.low",         # A stockpile entry is below its minimum.
#     "stockpile.restocked",   # A stockpile entry that was low is at its minimum again.
#     "tunnel.config.changed", # The filter or the range of a maintenance tunnel changed.
#     "tech.changed",          # A tech item of a structure is at 100 %.
#     "field.spawned",         # The resource nodes of a field went up.
#     "field.depleted",        # A field has no resource nodes.
#     "field.full",            # The harvesters of a field are full.
#     "factory.queues.free",   # A Mass Production Factory has free queues.
#     "refinery.output.full",  # An output slot of a refinery is full.
#     "request.created",       # A new production request of the guild.
#     "request.progress",      # A full queue counted for a production request.
#     "request.fulfilled",     # A production request is done.
#     "request.cancelled",     # A member cancelled a production request.
#     "reminder.sent",         # A reminder of a user.
# ]

# The query: a question to the service in plain language, if the service has a query.
# [query]
# The key that starts a question at the prompt of the overlay. The desktop can ask you to confirm it, and its settings can
# change it later.
# key = "Ctrl+Alt+K"
# The time that the answer stays in the overlay, in seconds, from 1 to 3600. A new question replaces
# it before that time.
# answer_seconds = 180
# Show the key and /help in the overlay, in input_color of [overlay].
# hint = true
# The keys that scroll the lines while you type: the last messages, the last question, and the help.
# One of PageUp, PageDown, ArrowUp, ArrowDown, Home, End, and F1 to F12.
# scroll_up = "PageUp"
# scroll_down = "PageDown"
"##;

#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Config {
    #[serde(default = "default_service_url")]
    pub service_url: Url,
    #[serde(default = "default_interval")]
    pub upload_interval_seconds: u64,
    #[serde(default = "default_delay")]
    pub upload_delay_seconds: u64,
    #[serde(default = "default_start_delay")]
    pub upload_start_delay_seconds: u64,
    /// True when Custos quits after Foxhole stops.
    #[serde(default)]
    pub quit_with_game: bool,
    /// True when Custos asks GitHub for a newer stable release when it starts.
    #[serde(default = "default_true")]
    pub check_for_updates: bool,
    pub save_dir: Option<PathBuf>,
    /// Linux only.
    pub steam_root: Option<PathBuf>,
    #[serde(default)]
    pub overlay: Overlay,
    #[serde(default)]
    pub filter: Filter,
    #[serde(default)]
    pub query: Query,
    #[serde(default)]
    pub log: Log,
}

/// The level of the log of the application when the file sets none.
pub const DEFAULT_LOG_LEVEL: &str = "info";

/// The `[log]` table: the log of the application.
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(default, deny_unknown_fields)]
pub struct Log {
    /// The log file. `None` is `custos.log` in the [`data_dir`].
    pub file: Option<PathBuf>,
    /// The filter of the log, in the syntax of `RUST_LOG`, for example `info,custos=debug`.
    pub level: String,
}

impl Default for Log {
    fn default() -> Self {
        Self {
            file: None,
            level: DEFAULT_LOG_LEVEL.into(),
        }
    }
}

impl Log {
    /// The log file. `None` when `file` is not set and the data folder is not known.
    #[must_use]
    pub fn path(&self) -> Option<PathBuf> {
        self.file
            .clone()
            .or_else(|| data_dir().map(|dir| dir.join("custos.log")))
    }
}

/// The local data folder of Custos, for its log files: `$XDG_DATA_HOME/custos` on Linux, and
/// `%LOCALAPPDATA%\custos` on Windows. `None` when the folder is not known.
#[must_use]
pub fn data_dir() -> Option<PathBuf> {
    dirs::data_local_dir().map(|dir| dir.join("custos"))
}

/// The `[filter]` table: which messages of the service show, in the overlay and in the desktop
/// notifications.
#[derive(Debug, Clone, PartialEq, Eq, Default, Deserialize)]
#[serde(default, deny_unknown_fields)]
pub struct Filter {
    pub mode: FilterMode,
    /// The types and kinds that do not show in the mode [`FilterMode::Blocklist`].
    pub blocklist: Vec<String>,
    /// The types and kinds that show in the mode [`FilterMode::Allowlist`].
    pub allowlist: Vec<String>,
}

/// The list of the [`Filter`] that applies.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum FilterMode {
    /// All messages show, except the messages that `blocklist` names.
    #[default]
    Blocklist,
    /// Only the messages that `allowlist` names show.
    Allowlist,
}

impl Filter {
    /// True when a message of the service with this kind and this event type shows. A list entry
    /// names the type or the kind. An error and a message of a query always show.
    #[must_use]
    pub fn shows(&self, kind: &str, event_type: Option<&str>) -> bool {
        if [crate::stream::ERROR, crate::stream::QUERY].contains(&kind) {
            return true;
        }
        let names = |list: &[String]| {
            list.iter()
                .any(|entry| entry == kind || Some(entry.as_str()) == event_type)
        };
        match self.mode {
            FilterMode::Blocklist => !names(&self.blocklist),
            FilterMode::Allowlist => names(&self.allowlist),
        }
    }
}

/// The `[query]` table.
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(default, deny_unknown_fields)]
pub struct Query {
    /// The key that starts a question, for example `Ctrl+Alt+K`.
    pub key: String,
    /// The time that the answer stays in the overlay, in seconds.
    pub answer_seconds: u16,
    /// True when the overlay shows the key and `/help`.
    pub hint: bool,
    /// The key that shows the older lines while the user types, from [`crate::query::SCROLL_KEY_NAMES`].
    pub scroll_up: String,
    /// The key that shows the newer lines while the user types.
    pub scroll_down: String,
}

/// The largest value of [`Query::answer_seconds`].
pub const MAX_ANSWER_SECONDS: u16 = 3600;

impl Default for Query {
    fn default() -> Self {
        Self {
            key: "Ctrl+Alt+K".into(),
            answer_seconds: 180,
            hint: true,
            scroll_up: "PageUp".into(),
            scroll_down: "PageDown".into(),
        }
    }
}

impl Query {
    /// The key. [`load`] makes sure that it is valid.
    #[must_use]
    pub fn shortcut(&self) -> crate::shortcut::Shortcut {
        crate::shortcut::Shortcut::parse(&self.key).unwrap_or_default()
    }

    #[must_use]
    pub fn answer_lifetime(&self) -> Duration {
        Duration::from_secs(u64::from(self.answer_seconds))
    }

    /// The keys that scroll the lines while the user types.
    #[must_use]
    pub fn scroll_keys(&self) -> crate::query::ScrollKeys<'_> {
        crate::query::ScrollKeys {
            up: &self.scroll_up,
            down: &self.scroll_down,
        }
    }
}

/// The `[overlay]` table.
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(default, deny_unknown_fields)]
pub struct Overlay {
    pub enabled: bool,
    pub anchor: Anchor,
    /// The distance from the top or bottom edge, in percent of the monitor height.
    pub offset: u8,
    /// The distance from the left or right edge, in percent of the monitor width.
    pub horizontal_offset: u8,
    /// The side to which the lines justify.
    pub align: Align,
    /// The most messages that the overlay shows.
    pub messages: u8,
    /// The most lines on the screen that the overlay shows, for the messages and the query. A line
    /// that wraps counts as more lines.
    pub lines: u8,
    /// The color of the messages.
    pub text_color: Color,
    /// The color of the errors.
    pub error_color: Color,
    /// The color of the lines of the input: the prompt of a question, and the key.
    pub input_color: Color,
    /// The monitor of the overlay.
    pub monitor: Monitor,
    /// The time with nothing to show after which the overlay hides, in seconds. 0 for never.
    pub hide_after_seconds: u16,
    /// The key that switches the overlay off and on, for example `Ctrl+Alt+O`.
    pub toggle_key: String,
}

impl Overlay {
    /// The time with nothing to show after which the overlay hides. `None` for never.
    #[must_use]
    pub fn hide_after(&self) -> Option<Duration> {
        (self.hide_after_seconds > 0).then(|| Duration::from_secs(u64::from(self.hide_after_seconds)))
    }

    /// The key that switches the overlay off and on. [`load`] makes sure that it is valid.
    #[must_use]
    pub fn toggle_shortcut(&self) -> crate::shortcut::Shortcut {
        crate::shortcut::Shortcut::parse(&self.toggle_key).unwrap_or_default()
    }
}

/// The monitor of the overlay.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(try_from = "MonitorValue")]
pub enum Monitor {
    /// The monitor that shows Foxhole. Custos finds it only on Linux.
    Game,
    Primary,
    /// The monitor with this number, from left to right, then from top to bottom.
    Number(std::num::NonZeroU8),
}

impl Default for Monitor {
    /// The monitor of the game on Linux. Windows has no way to find it, so the primary monitor there.
    fn default() -> Self {
        if cfg!(windows) { Self::Primary } else { Self::Game }
    }
}

impl std::fmt::Display for Monitor {
    /// The value as TOML.
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::Game => write!(f, "\"game\""),
            Self::Primary => write!(f, "\"primary\""),
            Self::Number(number) => write!(f, "{number}"),
        }
    }
}

/// The value of `monitor` in the file: a name or a number.
#[derive(Deserialize)]
#[serde(untagged)]
enum MonitorValue {
    Name(String),
    Number(i64),
}

impl TryFrom<MonitorValue> for Monitor {
    type Error = String;

    fn try_from(value: MonitorValue) -> Result<Self, Self::Error> {
        match value {
            MonitorValue::Name(name) if name == "game" => Ok(Self::Game),
            MonitorValue::Name(name) if name == "primary" => Ok(Self::Primary),
            MonitorValue::Number(number) => u8::try_from(number)
                .ok()
                .and_then(std::num::NonZeroU8::new)
                .map(Self::Number)
                .ok_or_else(|| format!("{number} is not a monitor: use a number from 1 to 255")),
            MonitorValue::Name(name) => Err(format!(
                "{name:?} is not a monitor: use \"game\", \"primary\", or a number"
            )),
        }
    }
}

/// The largest value of [`Overlay::offset`].
pub const MAX_OVERLAY_OFFSET: u8 = 90;
/// The largest value of [`Overlay::horizontal_offset`]: the overlay, which is
/// [`crate::layout::MAX_LINE_WIDTH_PERCENT`] of the monitor width, stays on the monitor.
pub const MAX_HORIZONTAL_OFFSET: u8 = 85;
/// The largest value of [`Overlay::messages`] and [`Overlay::lines`].
pub const MAX_OVERLAY_LIMIT: u8 = 30;
/// The largest value of [`Overlay::hide_after_seconds`].
pub const MAX_HIDE_AFTER_SECONDS: u16 = 3600;

impl Default for Overlay {
    fn default() -> Self {
        Self {
            enabled: true,
            anchor: Anchor::TopLeft,
            offset: 28,
            horizontal_offset: 0,
            align: Align::Left,
            messages: 6,
            lines: 20,
            text_color: Color::rgb(0x00, 0xff, 0x41),
            error_color: Color::rgb(0xff, 0x41, 0x41),
            input_color: Color::rgb(0xff, 0xb0, 0x00),
            monitor: Monitor::default(),
            hide_after_seconds: 0,
            toggle_key: "Ctrl+Alt+O".into(),
        }
    }
}

/// A color of the overlay. The configuration has it as `#rrggbb`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(try_from = "String")]
pub struct Color {
    pub red: u8,
    pub green: u8,
    pub blue: u8,
}

impl Color {
    #[must_use]
    pub const fn rgb(red: u8, green: u8, blue: u8) -> Self {
        Self { red, green, blue }
    }
}

impl TryFrom<String> for Color {
    type Error = String;

    fn try_from(text: String) -> Result<Self, Self::Error> {
        let invalid = || format!("{text:?} is not a color: use \"#rrggbb\", for example \"#00ff41\"");
        let hex = text
            .strip_prefix('#')
            .filter(|hex| hex.len() == 6)
            .ok_or_else(invalid)?;
        let byte = |i: usize| u8::from_str_radix(hex.get(i..i + 2).ok_or_else(invalid)?, 16).map_err(|_| invalid());
        Ok(Self::rgb(byte(0)?, byte(2)?, byte(4)?))
    }
}

impl std::fmt::Display for Color {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "#{:02x}{:02x}{:02x}", self.red, self.green, self.blue)
    }
}

/// The side to which the lines of the overlay justify.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum Align {
    Left,
    Right,
}

/// The corner of the screen where the overlay shows.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum Anchor {
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

impl Anchor {
    #[must_use]
    pub fn is_top(self) -> bool {
        matches!(self, Anchor::TopLeft | Anchor::TopRight)
    }

    #[must_use]
    pub fn is_left(self) -> bool {
        matches!(self, Anchor::TopLeft | Anchor::BottomLeft)
    }
}

fn default_service_url() -> Url {
    Url::parse(DEFAULT_SERVICE_URL).expect("the default service URL is valid")
}

fn default_true() -> bool {
    true
}

fn default_interval() -> u64 {
    DEFAULT_UPLOAD_INTERVAL_SECONDS
}

fn default_delay() -> u64 {
    DEFAULT_UPLOAD_DELAY_SECONDS
}

fn default_start_delay() -> u64 {
    DEFAULT_UPLOAD_START_DELAY_SECONDS
}

#[derive(Debug, thiserror::Error)]
pub enum ConfigError {
    #[error("cannot read {path}: {source}")]
    Io { path: PathBuf, source: std::io::Error },
    #[error("the configuration file {path} is not valid: {source}")]
    Parse { path: PathBuf, source: toml::de::Error },
    #[error("the service URL must use HTTPS, or HTTP to localhost: {0}")]
    Insecure(Url),
    #[error("the service URL must not have a query or a fragment: {0}")]
    QueryOrFragment(Url),
    #[error("overlay.offset must be at most {MAX_OVERLAY_OFFSET}: {0}")]
    OverlayOffset(u8),
    #[error("overlay.horizontal_offset must be at most {MAX_HORIZONTAL_OFFSET}: {0}")]
    HorizontalOffset(u8),
    #[error("overlay.{0} must be from 1 to {MAX_OVERLAY_LIMIT}: {1}")]
    OverlayLimit(&'static str, u8),
    #[error("filter.{0} must not have an empty entry")]
    FilterEntry(&'static str),
    #[error("overlay.hide_after_seconds must be at most {MAX_HIDE_AFTER_SECONDS}: {0}")]
    HideAfter(u16),
    #[error("overlay.toggle_key is {0}")]
    ToggleKey(String),
    #[error("overlay.toggle_key and query.key must be different keys: {0}")]
    SameKeys(String),
    #[error("query.key is {0}")]
    QueryKey(String),
    #[error("query.answer_seconds must be from 1 to {MAX_ANSWER_SECONDS}: {0}")]
    AnswerSeconds(u16),
    #[error("query.{0} must be one of PageUp, PageDown, ArrowUp, ArrowDown, Home, End, and F1 to F12: {1:?}")]
    ScrollKey(&'static str, String),
    #[error("query.scroll_up and query.scroll_down must be different keys: {0:?}")]
    SameScrollKeys(String),
    #[error("log.level is not a valid filter: {0:?}: {1}")]
    LogLevel(String, String),
    #[error("cannot find the configuration folder of this user")]
    NoConfigDir,
}

/// The path of the configuration file.
pub fn default_path() -> Result<PathBuf, ConfigError> {
    dirs::config_dir()
        .map(|dir| dir.join("custos").join("config.toml"))
        .ok_or(ConfigError::NoConfigDir)
}

/// The time that Custos waits after a change of the file, because an editor can write a file in
/// several steps.
const SETTLE: Duration = Duration::from_millis(500);

/// Reads the configuration. If the file does not exist, writes the [`template`] and reads it. The
/// caller logs the new file, because the log starts with the configuration.
pub fn load(path: &Path) -> Result<Config, ConfigError> {
    match read(path) {
        Err(ConfigError::Io { source, .. }) if source.kind() == std::io::ErrorKind::NotFound => {
            write_template(path).map_err(|source| ConfigError::Io {
                path: path.into(),
                source,
            })?;
            read(path)
        }
        result => result,
    }
}

/// Watches the configuration file. After each change, sends the configuration, or the error when the
/// file is not valid. A missing file sends nothing. Runs until the receiver closes.
pub async fn follow(path: PathBuf, changes: mpsc::UnboundedSender<Result<Config, ConfigError>>) {
    let (sender, mut file_events) = mpsc::unbounded_channel();
    let _watcher = match crate::watch::file(&path, sender) {
        Ok(watcher) => watcher,
        Err(e) => return tracing::warn!("cannot watch {}: {e}", path.display()),
    };
    while file_events.recv().await.is_some() {
        tokio::time::sleep(SETTLE).await;
        while file_events.try_recv().is_ok() {}
        let result = read(&path);
        if matches!(&result, Err(ConfigError::Io { source, .. }) if source.kind() == std::io::ErrorKind::NotFound) {
            continue;
        }
        if changes.send(result).is_err() {
            return;
        }
    }
}

/// Reads the configuration.
fn read(path: &Path) -> Result<Config, ConfigError> {
    let text = std::fs::read_to_string(path).map_err(|source| ConfigError::Io {
        path: path.into(),
        source,
    })?;

    parse(&text).map_err(|e| match e {
        ParseError::Toml(source) => ConfigError::Parse {
            path: path.into(),
            source,
        },
        ParseError::Rule(e) => e,
    })
}

enum ParseError {
    Toml(toml::de::Error),
    Rule(ConfigError),
}

fn parse(text: &str) -> Result<Config, ParseError> {
    let config: Config = toml::from_str(text).map_err(ParseError::Toml)?;

    if !crate::url_rules::is_allowed(&config.service_url) {
        return Err(ParseError::Rule(ConfigError::Insecure(config.service_url)));
    }
    if config.service_url.query().is_some() || config.service_url.fragment().is_some() {
        return Err(ParseError::Rule(ConfigError::QueryOrFragment(config.service_url)));
    }
    if config.overlay.offset > MAX_OVERLAY_OFFSET {
        return Err(ParseError::Rule(ConfigError::OverlayOffset(config.overlay.offset)));
    }
    if config.overlay.horizontal_offset > MAX_HORIZONTAL_OFFSET {
        return Err(ParseError::Rule(ConfigError::HorizontalOffset(
            config.overlay.horizontal_offset,
        )));
    }
    for (name, value) in [("messages", config.overlay.messages), ("lines", config.overlay.lines)] {
        if !(1..=MAX_OVERLAY_LIMIT).contains(&value) {
            return Err(ParseError::Rule(ConfigError::OverlayLimit(name, value)));
        }
    }

    for (name, list) in [
        ("blocklist", &config.filter.blocklist),
        ("allowlist", &config.filter.allowlist),
    ] {
        if list.iter().any(String::is_empty) {
            return Err(ParseError::Rule(ConfigError::FilterEntry(name)));
        }
    }

    if config.overlay.hide_after_seconds > MAX_HIDE_AFTER_SECONDS {
        return Err(ParseError::Rule(ConfigError::HideAfter(
            config.overlay.hide_after_seconds,
        )));
    }
    let toggle = crate::shortcut::Shortcut::parse(&config.overlay.toggle_key)
        .map_err(|e| ParseError::Rule(ConfigError::ToggleKey(e)))?;
    let ask =
        crate::shortcut::Shortcut::parse(&config.query.key).map_err(|e| ParseError::Rule(ConfigError::QueryKey(e)))?;
    if toggle == ask {
        return Err(ParseError::Rule(ConfigError::SameKeys(ask.to_string())));
    }
    if !(1..=MAX_ANSWER_SECONDS).contains(&config.query.answer_seconds) {
        return Err(ParseError::Rule(ConfigError::AnswerSeconds(
            config.query.answer_seconds,
        )));
    }
    for (name, key) in [
        ("scroll_up", &config.query.scroll_up),
        ("scroll_down", &config.query.scroll_down),
    ] {
        if !crate::query::SCROLL_KEY_NAMES.contains(&key.as_str()) {
            return Err(ParseError::Rule(ConfigError::ScrollKey(name, key.clone())));
        }
    }
    if config.query.scroll_up == config.query.scroll_down {
        return Err(ParseError::Rule(ConfigError::SameScrollKeys(
            config.query.scroll_up.clone(),
        )));
    }

    if let Err(e) = tracing_subscriber::EnvFilter::try_new(&config.log.level) {
        return Err(ParseError::Rule(ConfigError::LogLevel(config.log.level, e.to_string())));
    }

    Ok(config)
}

fn write_template(path: &Path) -> std::io::Result<()> {
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent)?;
    }
    std::fs::write(path, template())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn minimal_file_gets_the_default_interval_and_delays() {
        let Ok(config) = parse(r#"service_url = "https://example.com""#) else {
            panic!()
        };
        assert_eq!(config.upload_interval_seconds, DEFAULT_UPLOAD_INTERVAL_SECONDS);
        assert_eq!(config.upload_delay_seconds, DEFAULT_UPLOAD_DELAY_SECONDS);
        assert_eq!(config.upload_start_delay_seconds, DEFAULT_UPLOAD_START_DELAY_SECONDS);
        assert_eq!(config.save_dir, None);
        assert!(!config.quit_with_game);
        assert!(config.check_for_updates);
        assert_eq!(config.overlay, Overlay::default());
    }

    #[test]
    fn full_file_is_read() {
        let Ok(config) = parse(
            r##"
            service_url = "http://localhost:5080"
            upload_interval_seconds = 30
            upload_delay_seconds = 5
            upload_start_delay_seconds = 120
            quit_with_game = true
            check_for_updates = false
            save_dir = "/tmp/saves"
            steam_root = "/tmp/steam"

            [overlay]
            enabled = false
            anchor = "bottom-right"
            offset = 0
            horizontal_offset = 85
            align = "right"
            messages = 2
            lines = 30
            text_color = "#FFFFFF"
            "##,
        ) else {
            panic!()
        };
        assert_eq!(config.upload_interval_seconds, 30);
        assert_eq!(config.upload_delay_seconds, 5);
        assert_eq!(config.upload_start_delay_seconds, 120);
        assert!(config.quit_with_game);
        assert!(!config.check_for_updates);
        assert_eq!(
            config.overlay,
            Overlay {
                enabled: false,
                anchor: Anchor::BottomRight,
                offset: 0,
                horizontal_offset: 85,
                align: Align::Right,
                messages: 2,
                lines: 30,
                text_color: Color::rgb(255, 255, 255),
                ..Overlay::default()
            }
        );
        assert_eq!(config.save_dir.as_deref(), Some(Path::new("/tmp/saves")));
    }

    #[test]
    fn http_to_a_remote_host_is_refused() {
        assert!(matches!(
            parse(r#"service_url = "http://example.com""#),
            Err(ParseError::Rule(ConfigError::Insecure(_)))
        ));
    }

    #[test]
    fn overlay_offset_above_the_limit_is_refused() {
        assert!(matches!(
            parse("service_url = \"https://example.com\"\n[overlay]\noffset = 91"),
            Err(ParseError::Rule(ConfigError::OverlayOffset(91)))
        ));
    }

    #[test]
    fn horizontal_offset_above_the_limit_is_refused() {
        assert!(matches!(
            parse("service_url = \"https://example.com\"\n[overlay]\nhorizontal_offset = 86"),
            Err(ParseError::Rule(ConfigError::HorizontalOffset(86)))
        ));
        let width = i32::from(MAX_HORIZONTAL_OFFSET) + crate::layout::MAX_LINE_WIDTH_PERCENT;
        assert_eq!(width, 100);
    }

    #[test]
    fn overlay_limits_out_of_range_are_refused() {
        assert!(matches!(
            parse("service_url = \"https://example.com\"\n[overlay]\nmessages = 0"),
            Err(ParseError::Rule(ConfigError::OverlayLimit("messages", 0)))
        ));
        assert!(matches!(
            parse("service_url = \"https://example.com\"\n[overlay]\nlines = 31"),
            Err(ParseError::Rule(ConfigError::OverlayLimit("lines", 31)))
        ));
    }

    #[tokio::test]
    async fn changes_of_the_file_are_sent() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("config.toml");
        std::fs::write(&path, "service_url = \"https://example.com\"").unwrap();
        let (changes, mut received) = mpsc::unbounded_channel();
        tokio::spawn(follow(path.clone(), changes));
        // The watch starts in the task.
        tokio::time::sleep(Duration::from_millis(100)).await;

        let mut next = async || {
            tokio::time::timeout(Duration::from_secs(5), received.recv())
                .await
                .expect("the change did not arrive")
                .unwrap()
        };
        std::fs::write(
            &path,
            "service_url = \"https://example.com\"\nupload_interval_seconds = 60",
        )
        .unwrap();
        assert_eq!(next().await.unwrap().upload_interval_seconds, 60);

        std::fs::write(&path, "service_url = 1").unwrap();
        assert!(matches!(next().await, Err(ConfigError::Parse { .. })));
    }

    #[test]
    fn missing_file_creates_the_template_with_the_defaults() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("custos").join("config.toml");

        let config = load(&path).unwrap();
        assert_eq!(std::fs::read_to_string(&path).unwrap(), template());
        assert_eq!(config.service_url.as_str(), "https://optio.atlashq.gg/");
        assert_eq!(config, parse("").ok().unwrap());
    }

    #[test]
    fn template_has_the_paths_of_this_user() {
        let template = template();
        let home = dirs::home_dir().unwrap().display().to_string();
        let local = dirs::data_local_dir().unwrap().display().to_string();
        assert!(template.contains(&home) || template.contains(&local), "{template}");
        assert!(!template.contains("/home/user"));
    }

    /// The configuration of the template with each example line out of its comment.
    fn uncommented_template() -> Config {
        let template = template();
        let text: Vec<_> = template
            .lines()
            .map(|line| {
                line.strip_prefix("# ")
                    .filter(|l| l.contains(" = ") || l.starts_with(['[', ']', ' ']))
                    .unwrap_or(line)
            })
            .collect();
        let Ok(config) = parse(&text.join("\n")) else { panic!() };
        config
    }

    #[test]
    fn template_examples_are_valid_and_are_the_defaults() {
        let config = uncommented_template();
        let defaults = parse("").ok().unwrap();
        assert_eq!(
            (
                config.service_url,
                config.upload_interval_seconds,
                config.upload_delay_seconds,
                config.upload_start_delay_seconds,
                config.quit_with_game,
                config.check_for_updates,
                config.overlay,
                config.filter.mode,
                config.filter.blocklist,
                config.query,
                config.log.path(),
                config.log.level
            ),
            (
                defaults.service_url,
                defaults.upload_interval_seconds,
                defaults.upload_delay_seconds,
                defaults.upload_start_delay_seconds,
                defaults.quit_with_game,
                defaults.check_for_updates,
                defaults.overlay,
                defaults.filter.mode,
                defaults.filter.blocklist,
                defaults.query,
                defaults.log.path(),
                defaults.log.level
            )
        );
    }

    #[test]
    fn log_has_a_file_in_the_data_folder_and_a_level() {
        let Ok(config) = parse("") else { panic!() };
        assert_eq!(config.log.level, "info");
        assert_eq!(config.log.path(), data_dir().map(|dir| dir.join("custos.log")));

        let Ok(config) = parse("[log]\nfile = \"/tmp/custos/app.log\"\nlevel = \"info,custos=debug\"") else {
            panic!()
        };
        assert_eq!(config.log.path(), Some(PathBuf::from("/tmp/custos/app.log")));
        assert_eq!(config.log.level, "info,custos=debug");
    }

    #[test]
    fn log_level_must_be_a_filter() {
        assert!(matches!(
            parse("[log]\nlevel = \"custos=loud\""),
            Err(ParseError::Rule(ConfigError::LogLevel(level, _))) if level == "custos=loud"
        ));
    }

    #[test]
    fn color_is_read_as_rrggbb_and_written_back() {
        let color = |text: &str| Color::try_from(text.to_owned());
        assert_eq!(color("#00ff41"), Ok(Color::rgb(0, 255, 65)));
        assert_eq!(color("#00FF41").map(|c| c.to_string()), Ok("#00ff41".into()));
        for bad in ["00ff41", "#00ff4", "#00ff411", "#00gg41", "#ééé"] {
            assert!(color(bad).is_err(), "{bad}");
        }
        let Err(ParseError::Toml(e)) = parse("[overlay]\nerror_color = \"red\"") else {
            panic!()
        };
        assert!(e.to_string().contains("\"red\" is not a color"), "{e}");
    }

    #[test]
    fn query_table_is_read_and_checked() {
        let Ok(config) = parse("service_url = \"https://example.com\"\n[query]\nkey = \"alt+super+q\"") else {
            panic!()
        };
        assert_eq!(config.query.shortcut().to_string(), "Alt+Super+Q");
        assert_eq!(config.query.answer_lifetime(), Duration::from_secs(180));
        assert!(matches!(
            parse("service_url = \"https://example.com\"\n[query]\nkey = \"Q\""),
            Err(ParseError::Rule(ConfigError::QueryKey(_)))
        ));
        assert!(matches!(
            parse("service_url = \"https://example.com\"\n[query]\nanswer_seconds = 0"),
            Err(ParseError::Rule(ConfigError::AnswerSeconds(0)))
        ));
    }

    #[test]
    fn scroll_keys_are_known_and_different() {
        let Ok(config) = parse("[query]\nscroll_up = \"F1\"\nscroll_down = \"F2\"") else {
            panic!()
        };
        assert_eq!(config.query.scroll_keys().key("F1"), Some(crate::query::Key::ScrollUp));
        assert!(matches!(
            parse("[query]\nscroll_up = \"k\""),
            Err(ParseError::Rule(ConfigError::ScrollKey("scroll_up", _)))
        ));
        assert!(matches!(
            parse("[query]\nscroll_down = \"PageUp\""),
            Err(ParseError::Rule(ConfigError::SameScrollKeys(_)))
        ));
    }

    #[test]
    fn template_allowlist_has_the_known_types() {
        let config = uncommented_template();
        assert_eq!(config.filter.allowlist.len(), 15);
        assert!(config.filter.allowlist.contains(&"stockpile.changed".to_owned()));
        assert!(config.filter.allowlist.contains(&"request.fulfilled".to_owned()));
    }

    #[test]
    fn blocklist_hides_the_named_types_and_kinds() {
        let Ok(config) = parse("[filter]\nblocklist = [\"stockpile.changed\", \"notice\"]") else {
            panic!()
        };
        let filter = config.filter;
        assert!(!filter.shows("event", Some("stockpile.changed")));
        assert!(filter.shows("alert", Some("stockpile.low")));
        assert!(!filter.shows("notice", None));
        assert!(filter.shows("event", None));
        assert!(Filter::default().shows("event", Some("stockpile.changed")));
    }

    #[test]
    fn allowlist_shows_only_the_named_types_and_kinds() {
        let Ok(config) = parse("[filter]\nmode = \"allowlist\"\nallowlist = [\"stockpile.low\", \"reminder\"]") else {
            panic!()
        };
        let filter = config.filter;
        assert!(filter.shows("alert", Some("stockpile.low")));
        assert!(filter.shows("reminder", Some("reminder.sent")));
        assert!(!filter.shows("event", Some("stockpile.changed")));
        assert!(!filter.shows("event", None));
    }

    #[test]
    fn errors_and_queries_always_show() {
        let Ok(config) = parse("[filter]\nmode = \"allowlist\"\nblocklist = [\"error\"]") else {
            panic!()
        };
        assert!(config.filter.shows("error", None));
        assert!(config.filter.shows("query", None));
    }

    #[test]
    fn empty_filter_entry_is_refused() {
        assert!(matches!(
            parse("[filter]\nblocklist = [\"\"]"),
            Err(ParseError::Rule(ConfigError::FilterEntry("blocklist")))
        ));
    }

    #[test]
    fn monitor_is_a_name_or_a_number() {
        let monitor = |value: &str| parse(&format!("[overlay]\nmonitor = {value}")).map(|c| c.overlay.monitor);
        assert!(matches!(monitor("\"game\""), Ok(Monitor::Game)));
        assert!(matches!(monitor("\"primary\""), Ok(Monitor::Primary)));
        assert!(matches!(monitor("2"), Ok(Monitor::Number(n)) if n.get() == 2));
        for bad in ["0", "256", "-1", "\"left\""] {
            assert!(matches!(monitor(bad), Err(ParseError::Toml(_))), "{bad}");
        }
        assert_eq!(Monitor::default() == Monitor::Primary, cfg!(windows));
    }

    #[test]
    fn hide_after_and_toggle_key_are_checked() {
        let Ok(config) = parse("[overlay]\nhide_after_seconds = 30\ntoggle_key = \"ctrl+shift+h\"") else {
            panic!()
        };
        assert_eq!(config.overlay.hide_after(), Some(Duration::from_secs(30)));
        assert_eq!(config.overlay.toggle_shortcut().to_string(), "Ctrl+Shift+H");
        assert_eq!(Overlay::default().hide_after(), None);
        assert!(matches!(
            parse("[overlay]\nhide_after_seconds = 3601"),
            Err(ParseError::Rule(ConfigError::HideAfter(3601)))
        ));
        assert!(matches!(
            parse("[overlay]\ntoggle_key = \"O\""),
            Err(ParseError::Rule(ConfigError::ToggleKey(_)))
        ));
        assert!(matches!(
            parse("[overlay]\ntoggle_key = \"Ctrl+Alt+K\""),
            Err(ParseError::Rule(ConfigError::SameKeys(_)))
        ));
    }

    #[test]
    fn unknown_keys_are_refused() {
        assert!(matches!(
            parse("service_url = \"https://example.com\"\nservice_ulr = 1"),
            Err(ParseError::Toml(_))
        ));
    }
}
