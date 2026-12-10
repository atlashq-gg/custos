//! The loop of Custos. It watches the game and the save file, sends uploads, reads the stream of the
//! service, and keeps the login. The application sends [`Command`]s and shows the [`Event`]s.

use std::collections::HashMap;
use std::path::PathBuf;
use std::sync::Arc;
use std::time::{Duration, Instant, SystemTime};

use notify::RecommendedWatcher;
use sha2::{Digest, Sha256};
use tokio::sync::mpsc;
use tokio::task::JoinHandle;

use crate::auth::{self, PendingLogin, TokenStore, Tokens};
use crate::config::Config;
use crate::discovery::{self, Service};
use crate::lines::{self, Kind, Notification, Reference};
use crate::locale;
use crate::locate;
use crate::message_log::MessageLog;
use crate::process;
use crate::query::{self, Input, Query, Response, State as QueryState, Update};
use crate::root_cause;
use crate::schedule::{Announcement, Schedule};
use crate::stream::{self, Action, Backoff, End, Signal};
use crate::upload::{self, Outcome, UploadResult};
use crate::watch;

/// An identical error notification is shown at most one time in this period.
const ERROR_REPEAT: Duration = Duration::from_mins(15);
/// The wait before Custos gets the discovery document again after a failure.
const DISCOVERY_RETRY: Duration = Duration::from_secs(60);
/// The message when Custos has no valid token.
const SIGN_IN_REQUIRED: &str = "Sign in to send stockpile data. Use the Custos menu in the tray.";
/// The longest wait for a connection to the service. Without it, a host that does not answer blocks
/// Custos until the timeout of the request.
const CONNECT_TIMEOUT: Duration = Duration::from_secs(10);
/// The wait before Custos asks the token endpoint again after it was not available.
const REFRESH_RETRY: Duration = Duration::from_secs(30);

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Command {
    Pause,
    Resume,
    /// Starts a login. Custos answers with [`Event::OpenUrl`].
    SignIn,
    SignOut,
    /// A deep link that the desktop gave to Custos.
    Link(String),
    /// A new configuration with the same service URL. A new service URL needs a new agent, because
    /// the tokens belong to the service.
    Reconfigure(Box<Config>),
    /// A question or an action that the user typed at the prompt of the overlay.
    Query(Input),
    Shutdown,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum State {
    /// The discovery document is not available.
    Offline,
    /// No token. The user must sign in.
    SignedOut,
    /// Foxhole does not run. Custos does nothing.
    Idle,
    /// Foxhole runs, and Custos watches the save file.
    Watching,
    Paused,
}

impl State {
    #[must_use]
    pub fn label(&self) -> &'static str {
        match self {
            State::Offline => "Service not available",
            State::SignedOut => "Signed out",
            State::Idle => "Idle: Foxhole is not running",
            State::Watching => "Watching the save file",
            State::Paused => "Paused",
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Event {
    State(State),
    /// Foxhole started (`true`) or stopped (`false`).
    GameRunning(bool),
    Notify(Notification),
    /// The new text of the message with the reference of this message. Change it in the overlay with
    /// no new typing. Without the overlay, or without such a message, do nothing.
    Update(Notification),
    /// The message with this reference is no longer correct. Remove it if it is visible.
    Expire(Reference),
    /// Open this URL in the browser.
    OpenUrl(url::Url),
    /// The open query of this client, or its last query, changed.
    Query(Box<Query>),
    /// The user can ask questions (`true`). `false` when the service has no query, when Custos does not
    /// know the service, or after the service refused a question of this user with `403`.
    QueryAvailable(bool),
    /// The page for humans about the service (`service_documentation` of the discovery document).
    /// `None` when the service has none, or when Custos does not know the service.
    Documentation(Option<url::Url>),
}

/// What the agent needs from its environment. Tests replace the process check, the paths, and the store.
pub struct Settings {
    pub config: Config,
    pub store: Arc<dyn TokenStore>,
    /// True when Foxhole runs.
    pub is_game_running: Box<dyn Fn() -> bool + Send + Sync>,
    /// The Steam folders where Custos searches the save folder when the configuration sets none.
    pub steam_roots: Vec<PathBuf>,
    /// How often the loop runs.
    pub tick: Duration,
    /// How often Custos looks for the Foxhole process.
    pub process_poll: Duration,
    /// The IANA time zone of the user, for the questions. `None` when Custos cannot detect it.
    pub time_zone: Option<String>,
    /// The BCP 47 locale of the user, for the questions. `None` when Custos cannot detect it.
    pub locale: Option<String>,
    /// The log of the messages of the stream. `None` for no log.
    pub message_log: Option<MessageLog>,
}

impl Settings {
    /// The settings of the real desktop: the process list, the save folder, and the credential store.
    ///
    /// On Linux, Custos searches the configured Steam folder, or else the usual Steam folders. On
    /// Windows, the save folder of Foxhole is the default. The time zone and the locale come from the
    /// operating system.
    #[must_use]
    pub fn desktop(mut config: Config) -> Self {
        let steam_roots = search_roots(&mut config);
        Self {
            store: Arc::new(auth::KeyringStore::new(&config.service_url)),
            config,
            is_game_running: Box::new(process::is_foxhole_running),
            steam_roots,
            tick: Duration::from_secs(1),
            process_poll: Duration::from_secs(10),
            time_zone: locale::time_zone(),
            locale: locale::locale(),
            message_log: MessageLog::desktop(),
        }
    }
}

/// The Steam folders where Custos searches the save folder. On Windows, sets the default save folder
/// instead.
fn search_roots(config: &mut Config) -> Vec<PathBuf> {
    if cfg!(windows) {
        config.save_dir = config.save_dir.take().or_else(locate::windows_save_dir);
        Vec::new()
    } else {
        let home = dirs::home_dir().unwrap_or_default();
        config
            .steam_root
            .clone()
            .map_or_else(|| locate::default_steam_roots(&home), |root| vec![root])
    }
}

pub struct Agent {
    settings: Settings,
    events: mpsc::UnboundedSender<Event>,
    http: reqwest::Client,
    service: Option<Service>,
    last_discovery_attempt: Option<Instant>,
    tokens: Option<Tokens>,
    pending: Option<PendingLogin>,
    schedule: Schedule,
    paused: bool,
    game_running: bool,
    last_process_check: Option<Instant>,
    map_file: Option<PathBuf>,
    watcher: Option<RecommendedWatcher>,
    file_events: (mpsc::UnboundedSender<()>, mpsc::UnboundedReceiver<()>),
    state: Option<State>,
    /// The last time that each error showed, by reference and text.
    shown_errors: HashMap<(Reference, String), Instant>,
    /// No refresh of the token before this time, because the token endpoint was not available.
    refresh_after: Option<Instant>,
    /// The HTTP client of the stream. It has no total timeout.
    stream_http: reqwest::Client,
    stream: StreamState,
    /// The open query of this client, or its last query.
    query: Option<Query>,
    /// True after the service refused a question with `403`: the user may not ask. The next sign-in
    /// resets it.
    query_forbidden: bool,
}

/// The state of the stream of spec/05-stream.md.
#[derive(Default)]
struct StreamState {
    /// The task of the connection, and its signals.
    task: Option<(JoinHandle<()>, mpsc::UnboundedReceiver<Signal>)>,
    /// The expiry of the token of the connection, in seconds since the Unix epoch.
    token_expires_at: Option<u64>,
    /// True after the service answered `200` to the connection.
    opened: bool,
    /// True after a `401` that gave a new token. A second `401` signs out.
    reauthorized: bool,
    /// The `id` of the last event. Custos keeps it in memory only.
    position: Option<String>,
    backoff: Backoff,
    /// No connection before this time.
    next_try: Option<Instant>,
    /// The failures since the stream was last open.
    failures: u32,
    /// True after a `403`. Custos does not connect again until the user changes.
    forbidden: bool,
}

/// The result of a refresh of the access token.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Refresh {
    Done,
    /// The token endpoint refused the refresh token. The user must sign in.
    Refused,
    /// The token endpoint is not available. The tokens stay.
    Unavailable,
}

impl Agent {
    #[must_use]
    pub fn new(settings: Settings, events: mpsc::UnboundedSender<Event>) -> Self {
        let schedule = Schedule::new(&settings.config);
        Self {
            settings,
            events,
            http: reqwest::Client::builder()
                .user_agent(concat!("Custos/", env!("CARGO_PKG_VERSION")))
                .connect_timeout(CONNECT_TIMEOUT)
                .timeout(Duration::from_secs(60))
                .build()
                .unwrap_or_default(),
            service: None,
            last_discovery_attempt: None,
            tokens: None,
            pending: None,
            schedule,
            paused: false,
            game_running: false,
            last_process_check: None,
            map_file: None,
            watcher: None,
            file_events: mpsc::unbounded_channel(),
            state: None,
            shown_errors: HashMap::new(),
            refresh_after: None,
            stream_http: stream::client(CONNECT_TIMEOUT),
            stream: StreamState::default(),
            query: None,
            query_forbidden: false,
        }
    }

    /// Runs until [`Command::Shutdown`] arrives or the command channel closes.
    pub async fn run(mut self, mut commands: mpsc::UnboundedReceiver<Command>) {
        // A new agent knows no service yet, also after a change of the service URL.
        self.emit_query_available();
        self.tokens = self.load_tokens().await;
        let mut ticker = tokio::time::interval(self.settings.tick);
        ticker.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Delay);

        loop {
            tokio::select! {
                command = commands.recv() => match command {
                    None | Some(Command::Shutdown) => break,
                    Some(command) => self.handle(command).await,
                },
                Some(()) = self.file_events.1.recv() => {
                    tracing::debug!("the map data file changed");
                    if !self.schedule.changed(Instant::now()) {
                        tracing::debug!("Custos ignores the change in the start delay");
                    }
                }
                Some(signal) = next_signal(&mut self.stream.task) => self.on_signal(signal).await,
                _ = ticker.tick() => self.tick().await,
            }
        }
        self.stop_stream();
    }

    async fn handle(&mut self, command: Command) {
        match command {
            Command::Pause => self.paused = true,
            Command::Resume => self.paused = false,
            Command::SignIn => self.sign_in(),
            Command::SignOut => self.sign_out().await,
            Command::Link(link) => self.complete_sign_in(&link).await,
            Command::Reconfigure(config) => self.reconfigure(*config),
            Command::Query(input) => self.on_input(input).await,
            Command::Shutdown => {}
        }
        self.update_state();
    }

    async fn tick(&mut self) {
        let now = Instant::now();

        if self.service.is_none() && self.last_discovery_attempt.is_none_or(|t| now >= t + DISCOVERY_RETRY) {
            self.fetch_discovery(now).await;
        }

        if self
            .last_process_check
            .is_none_or(|t| now >= t + self.settings.process_poll)
        {
            self.last_process_check = Some(now);
            let running = (self.settings.is_game_running)();
            if running != self.game_running {
                self.game_running = running;
                self.emit(Event::GameRunning(running));
                if running {
                    self.announce_problems();
                    self.start_watching(now);
                } else {
                    self.stop_watching();
                }
            }
        }

        self.update_state();

        if self.state == Some(State::Watching) {
            match self.schedule.announcement(now) {
                Some(Announcement::Waiting(seconds)) => self.notify(waiting_notification(seconds)),
                Some(Announcement::Countdown(seconds)) => self.emit(Event::Update(waiting_notification(seconds))),
                Some(Announcement::Listening) => {
                    tracing::info!("the start delay is over: Custos listens to the changes of the map data file");
                    self.notify(listening_notification());
                }
                None => {}
            }
            if self.schedule.is_due(now) {
                self.upload(now).await;
            }
        }
        self.update_stream(now).await;
    }

    fn update_state(&mut self) {
        let state = if self.paused {
            State::Paused
        } else if self.service.is_none() {
            State::Offline
        } else if self.tokens.is_none() {
            State::SignedOut
        } else if !self.game_running || self.map_file.is_none() {
            State::Idle
        } else {
            State::Watching
        };

        if self.state.as_ref() != Some(&state) {
            if state == State::SignedOut && self.state.is_some() {
                self.notify_error(Kind::SignInRequired, SIGN_IN_REQUIRED);
            }
            self.state = Some(state.clone());
            self.emit(Event::State(state));
        }
    }

    /// Applies the interval, the delays, and the location of the save folder. The record of the sent files stays, so
    /// Custos does not send the same file again.
    fn reconfigure(&mut self, mut config: Config) {
        let steam_roots = search_roots(&mut config);
        let moved = config.save_dir != self.settings.config.save_dir || steam_roots != self.settings.steam_roots;
        self.schedule.configure(&config);
        self.settings.config = config;
        self.settings.steam_roots = steam_roots;
        if moved && self.game_running {
            self.stop_watching();
            self.start_watching(Instant::now());
        }
    }

    /// Shows the problems that are still current when the game starts, because the overlay opens then.
    /// An error that showed before, for example as a desktop notification, shows again: the repeat rule
    /// starts again, and Custos tries the discovery again at once.
    fn announce_problems(&mut self) {
        self.shown_errors.clear();
        if self.service.is_none() {
            self.last_discovery_attempt = None;
        } else if self.tokens.is_none() {
            self.notify_error(Kind::SignInRequired, SIGN_IN_REQUIRED);
        }
    }

    async fn fetch_discovery(&mut self, now: Instant) {
        self.last_discovery_attempt = Some(now);
        match discovery::fetch(&self.http, &self.settings.config.service_url).await {
            Ok(service) => {
                self.schedule
                    .set_service_minimum(Duration::from_secs(service.discovery.upload_min_interval_seconds));
                self.service = Some(service);
                self.emit_service();
                // The service is available again, so an error about it is no longer correct.
                self.expire(Kind::ServiceError);
            }
            Err(e) => self.notify_error(
                Kind::ServiceError,
                &format!(
                    "The service at {} is not available: {}. Custos tries again in 1 minute.",
                    self.settings.config.service_url,
                    root_cause(&e)
                ),
            ),
        }
    }

    /// Forgets the service after a `404`, and gets the discovery document again at once.
    fn forget_service(&mut self) {
        self.service = None;
        self.last_discovery_attempt = None;
        self.emit_service();
    }

    /// Tells the application what the service has, after Custos got or forgot its discovery document.
    fn emit_service(&self) {
        self.emit_query_available();
        let documentation = self
            .service
            .as_ref()
            .and_then(|s| s.discovery.service_documentation.clone());
        self.emit(Event::Documentation(documentation));
    }

    /// Tells the application whether the user can ask questions now.
    fn emit_query_available(&self) {
        let has_query = self
            .service
            .as_ref()
            .is_some_and(|s| s.discovery.query_endpoint().is_some());
        self.emit(Event::QueryAvailable(has_query && !self.query_forbidden));
    }

    /// Sets whether the service refused the questions of this user, and tells the application.
    fn set_query_forbidden(&mut self, forbidden: bool) {
        if self.query_forbidden != forbidden {
            self.query_forbidden = forbidden;
            self.emit_query_available();
        }
    }

    fn start_watching(&mut self, now: Instant) {
        let located = locate::find_save_dir(self.settings.config.save_dir.as_deref(), &self.settings.steam_roots)
            .and_then(|dir| locate::find_map_data(&dir).map(|file| (dir, file)));
        let (dir, file) = match located {
            Ok(found) => found,
            Err(e) => return self.notify_error(Kind::SaveFile, &e.to_string()),
        };

        match watch::file(&file, self.file_events.0.clone()) {
            Ok(watcher) => self.watcher = Some(watcher),
            Err(e) => self.notify_error(Kind::SaveFile, &format!("cannot watch {}: {e}", dir.display())),
        }
        tracing::info!(
            "watching {}: Custos ignores its changes for the start delay of {} s",
            file.display(),
            self.settings.config.upload_start_delay_seconds
        );
        self.map_file = Some(file);
        // The file is old now. Custos sends only a change after the start delay.
        self.schedule.start(now);
    }

    fn stop_watching(&mut self) {
        self.watcher = None;
        self.map_file = None;
        self.schedule.stop();
    }

    async fn upload(&mut self, now: Instant) {
        let (Some(file), Some(service)) = (self.map_file.clone(), self.service.clone()) else {
            return;
        };

        let bytes = match tokio::fs::read(&file).await {
            Ok(bytes) => bytes,
            Err(e) => return self.notify_error(Kind::UploadError, &format!("cannot read {}: {e}", file.display())),
        };
        let sha256 = hex::encode(Sha256::digest(&bytes));
        if !self.schedule.is_new(&sha256) {
            tracing::debug!("no upload: the service already accepted or refused this map data file");
            self.schedule.discard();
            return;
        }
        if bytes.len() as u64 > service.discovery.upload_max_bytes {
            self.schedule.rejected(sha256);
            return self.notify_error(
                Kind::UploadError,
                &format!(
                    "The map data file is larger than the limit of {} ({} bytes).",
                    service.discovery.service_name, service.discovery.upload_max_bytes
                ),
            );
        }

        if !self.ensure_fresh_token(&service).await {
            return;
        }

        let mut outcome = self.send(&service, &bytes).await;
        if outcome == Some(Outcome::Unauthorized) {
            // The token stopped working before its expiry. Refresh one time and send again.
            outcome = if self.refresh_tokens(&service).await == Refresh::Done {
                self.send(&service, &bytes).await
            } else {
                None
            };
            if outcome == Some(Outcome::Unauthorized) {
                self.forget_tokens().await;
            }
        }
        let Some(outcome) = outcome else { return };
        self.schedule.sent(now);

        match outcome {
            Outcome::Accepted(result) => {
                self.schedule.accepted(sha256);
                self.expire(Kind::UploadError);
                self.expire(Kind::ServiceError);
                self.notify(accepted_notification(&result));
            }
            Outcome::Unauthorized => {}
            Outcome::NotFound => self.forget_service(),
            Outcome::Rejected { status, problem } => {
                self.schedule.rejected(sha256);
                self.notify_error(
                    Kind::UploadError,
                    &problem.text(&format!("The service refused the file ({status}).")),
                );
            }
            Outcome::RateLimited { retry_after } => self.schedule.retry_after(now, retry_after),
            Outcome::Failed { status, problem } => {
                self.notify_error(
                    Kind::ServiceError,
                    &problem.text(&format!("The service failed ({status}). Custos tries again later.")),
                );
            }
        }
    }

    /// Sends the file. `None` means a transport error, which is already reported.
    async fn send(&mut self, service: &Service, bytes: &[u8]) -> Option<Outcome> {
        let token = self.tokens.as_ref()?.access_token.clone();
        match upload::send(&self.http, &service.discovery.upload_endpoint, &token, bytes.to_vec()).await {
            Ok(outcome) => Some(outcome),
            Err(e) => {
                self.notify_error(
                    Kind::ServiceError,
                    &format!(
                        "Cannot reach {}: {}. Custos tries again later.",
                        service.discovery.service_name,
                        root_cause(&e)
                    ),
                );
                None
            }
        }
    }

    /// Gets a new access token when the token expires soon. Returns false when Custos has no valid
    /// token.
    async fn ensure_fresh_token(&mut self, service: &Service) -> bool {
        match &self.tokens {
            None => false,
            Some(tokens) if tokens.is_expiring(auth::unix_now()) => {
                if self.refresh_after.is_some_and(|t| Instant::now() < t) {
                    return false;
                }
                self.refresh_tokens(service).await == Refresh::Done
            }
            Some(_) => true,
        }
    }

    /// Gets a new access token. If the token endpoint refuses the refresh token, Custos forgets the
    /// tokens and the user must sign in. A network error does not sign the user out.
    async fn refresh_tokens(&mut self, service: &Service) -> Refresh {
        let Some(refresh_token) = self.tokens.as_ref().and_then(|t| t.refresh_token.clone()) else {
            self.forget_tokens().await;
            return Refresh::Refused;
        };

        match auth::refresh(&self.http, service, &refresh_token).await {
            Ok(tokens) => {
                self.refresh_after = None;
                self.save_tokens(tokens).await;
                Refresh::Done
            }
            Err(e) if e.is_refusal() => {
                tracing::warn!("refresh failed: {e}");
                self.forget_tokens().await;
                Refresh::Refused
            }
            Err(e) => {
                self.refresh_after = Some(Instant::now() + REFRESH_RETRY);
                self.notify_error(
                    Kind::ServiceError,
                    &format!(
                        "Cannot get a new access token from {}: {}. Custos tries again later.",
                        service.discovery.service_name,
                        root_cause(&e)
                    ),
                );
                Refresh::Unavailable
            }
        }
    }

    /// The endpoint of the stream, when Custos must keep the stream open: the service has a stream, the
    /// user is signed in, Custos is not paused, Foxhole runs, and the service did not refuse the user.
    fn stream_endpoint(&self) -> Option<url::Url> {
        let endpoint = self.service.as_ref()?.discovery.stream_endpoint()?.clone();
        let wanted = self.tokens.is_some() && !self.paused && self.game_running && !self.stream.forbidden;
        wanted.then_some(endpoint)
    }

    /// Opens or closes the stream. While it is open, gets a new token before the old one expires.
    async fn update_stream(&mut self, now: Instant) {
        let (Some(endpoint), Some(service)) = (self.stream_endpoint(), self.service.clone()) else {
            return self.stop_stream();
        };
        if self.stream.task.is_some() {
            // The service closes the stream when the token of the connection expires. With a new token,
            // Custos connects again at once.
            self.ensure_fresh_token(&service).await;
            return;
        }
        if self.stream.next_try.is_some_and(|t| now < t) {
            return;
        }
        if !self.ensure_fresh_token(&service).await {
            // The token endpoint is not available, and its error shows. Or the user must sign in.
            self.stream.next_try = Some(now + self.stream.backoff.fail(rand::random()));
            return;
        }
        let Some(tokens) = &self.tokens else { return };

        let (sender, signals) = mpsc::unbounded_channel();
        let task = tokio::spawn(stream::run(
            self.stream_http.clone(),
            endpoint,
            tokens.access_token.clone(),
            self.stream.position.clone(),
            sender,
        ));
        self.stream.token_expires_at = tokens.expires_at;
        self.stream.task = Some((task, signals));
        tracing::debug!("connecting to the stream");
    }

    fn stop_stream(&mut self) {
        if let Some((task, _)) = self.stream.task.take() {
            task.abort();
            self.stream.opened = false;
            tracing::debug!("closed the stream");
        }
    }

    async fn on_signal(&mut self, signal: Signal) {
        match signal {
            Signal::Opened => {
                tracing::info!("the stream is open");
                self.stream.opened = true;
                self.stream.failures = 0;
                self.stream.reauthorized = false;
                self.expire(Kind::Stream);
            }
            Signal::Position(position) => self.stream.position = Some(position),
            Signal::Message(message) => {
                self.stream.backoff.reset();
                if let Some(log) = &self.settings.message_log {
                    log.append(&message, SystemTime::now());
                }
                if let Some(update) = message.query_update() {
                    return self.on_query_update(update);
                }
                // A message with no text removes a message, so the filter does not apply to it.
                let filter = &self.settings.config.filter;
                if message.text.is_some() && !filter.shows(&message.kind, message.event_type.as_deref()) {
                    return tracing::debug!(
                        "the filter hides a message of the kind {} and the type {:?}",
                        message.kind,
                        message.event_type
                    );
                }
                match message.action(&self.service_name()) {
                    Some(Action::Show(notification)) => self.notify(notification),
                    Some(Action::Remove(reference)) => self.emit(Event::Expire(reference)),
                    None => {}
                }
            }
            Signal::Ended(end) => {
                self.stream.task = None;
                let opened = std::mem::take(&mut self.stream.opened);
                self.on_stream_end(end, opened).await;
            }
        }
    }

    /// The action of spec/05-stream.md for the end of a connection.
    async fn on_stream_end(&mut self, end: End, opened: bool) {
        let now = Instant::now();
        match end {
            End::Closed(cause) => {
                let expired = self
                    .stream
                    .token_expires_at
                    .is_some_and(|at| auth::expires_soon(at, auth::unix_now()));
                if opened && expired {
                    tracing::debug!("the stream ended at the expiry of the token");
                    self.stream.next_try = None;
                } else {
                    self.stream_failed(now, &cause, None);
                }
            }
            End::Unauthorized => {
                // The challenge steps: one new token, then a new login.
                if std::mem::replace(&mut self.stream.reauthorized, true) {
                    return self.forget_tokens().await;
                }
                let Some(service) = self.service.clone() else { return };
                match self.refresh_tokens(&service).await {
                    Refresh::Done => self.stream.next_try = None,
                    Refresh::Refused => {}
                    Refresh::Unavailable => self.stream.next_try = Some(now + self.stream.backoff.fail(rand::random())),
                }
            }
            End::Forbidden => {
                self.stream.forbidden = true;
                self.notify_error(
                    Kind::Stream,
                    &format!(
                        "{} sends no events to this user. Custos tries again after the next sign-in.",
                        self.service_name()
                    ),
                );
            }
            End::NotFound => {
                tracing::warn!("the stream endpoint does not exist. Custos gets the discovery document again.");
                self.forget_service();
            }
            End::RateLimited(wait) => self.stream_failed(now, "the user has too many open streams", Some(wait)),
            End::Failed(cause) => self.stream_failed(now, &cause, None),
        }
    }

    /// Waits before the next connection. From the second failure in a row, shows an error.
    fn stream_failed(&mut self, now: Instant, cause: &str, wait: Option<Duration>) {
        let wait = wait.unwrap_or_else(|| self.stream.backoff.fail(rand::random()));
        self.stream.next_try = Some(now + wait);
        self.stream.failures += 1;
        tracing::info!(
            "the stream failed: {cause}. Custos connects again in {} ms.",
            wait.as_millis()
        );
        if self.stream.failures >= 2 {
            self.notify_error(
                Kind::Stream,
                &format!(
                    "The events of {} are not available: {cause}. Custos tries again.",
                    self.service_name()
                ),
            );
        }
    }

    /// Sends a question or an action that the user typed.
    async fn on_input(&mut self, input: Input) {
        let Some(service) = self.service.clone() else {
            return self.notify_error(
                Kind::Query,
                "The service is not available. Custos cannot send the question.",
            );
        };
        let name = service.discovery.service_name.clone();
        let Some(endpoint) = service.discovery.query_endpoint().cloned() else {
            return self.notify_error(Kind::Query, &format!("{name} answers no questions."));
        };
        let (reference, before) = match &input {
            Input::Ask { text, .. } => {
                let reference = query::new_reference();
                self.set_query(Query::sending(reference.clone(), name.clone(), text.clone()));
                (reference, QueryState::Sending)
            }
            Input::Act(action) => match &self.query {
                Some(query) if action.permitted(query.state) => (query.reference.clone(), query.state),
                _ => return tracing::debug!("ignored the action {action:?}: no query permits it"),
            },
        };
        let is_question = matches!(input, Input::Ask { .. });

        let mut result = self.send_input(&service, &endpoint, &reference, &input).await;
        if matches!(result, Some(Ok(Response::Unauthorized))) {
            // The token stopped working before its expiry. Refresh one time and send again.
            result = if self.refresh_tokens(&service).await == Refresh::Done {
                self.send_input(&service, &endpoint, &reference, &input).await
            } else {
                None
            };
            if matches!(result, Some(Ok(Response::Unauthorized))) {
                self.forget_tokens().await;
            }
        }

        let error = match result {
            None | Some(Ok(Response::Unauthorized)) => Response::Unauthorized.error_text(&name),
            Some(Err(e)) => format!("Cannot reach {name}: {}. Try again.", root_cause(&e)),
            Some(Ok(Response::Accepted(document))) => {
                if let Some(update) = Option::<Update>::from(document) {
                    self.on_query_response(update, before);
                }
                return;
            }
            Some(Ok(Response::NotFound)) if is_question => {
                self.forget_service();
                Response::NotFound.error_text(&name)
            }
            // The service does not know the query, so it is not open.
            Some(Ok(Response::NotFound)) => {
                return self.close_query(&reference, format!("{name} does not know this question."));
            }
            Some(Ok(response)) => {
                // The user may not ask in this guild: hide the key hint until the next sign-in.
                if is_question && matches!(response, Response::Refused { status: 403, .. }) {
                    self.set_query_forbidden(true);
                }
                response.error_text(&name)
            }
        };
        if is_question {
            self.close_query(&reference, error);
        } else {
            self.notify_error(Kind::Query, &error);
        }
    }

    /// Sends the input with a fresh token. `None` when Custos has no valid token.
    async fn send_input(
        &mut self,
        service: &Service,
        endpoint: &url::Url,
        reference: &str,
        input: &Input,
    ) -> Option<Result<Response, reqwest::Error>> {
        if !self.ensure_fresh_token(service).await {
            return None;
        }
        let token = self.tokens.as_ref()?.access_token.clone();
        Some(match input {
            Input::Ask { text, new_conversation } => {
                let question = query::Question {
                    reference,
                    text,
                    new_conversation: *new_conversation,
                    time_zone: self.settings.time_zone.as_deref(),
                    locale: self.settings.locale.as_deref(),
                };
                query::ask(&self.http, endpoint, &token, question).await
            }
            Input::Act(action) => query::act(&self.http, endpoint, &token, reference, *action).await,
        })
    }

    /// Applies the state document of a response, when the state of the query did not change since the
    /// request. A message of the stream can be newer than the response.
    fn on_query_response(&mut self, update: Update, before: QueryState) {
        let Some(mut query) = self.query.clone() else { return };
        if query.reference == update.reference && query.state == before && update.state != before {
            query.apply(update, Instant::now());
            self.set_query(query);
        }
    }

    /// Applies a query message of the stream. A message of another query of this client changes
    /// nothing while a query is open. Custos learns an open query that it did not send, for example
    /// after a restart.
    fn on_query_update(&mut self, update: Update) {
        let now = Instant::now();
        let query = match self.query.clone() {
            Some(mut query) if query.reference == update.reference => {
                query.apply(update, now);
                query
            }
            Some(query) if query.is_open() => return,
            _ if update.state == QueryState::Closed => return,
            _ => Query::learned(update, self.service_name(), now),
        };
        self.set_query(query);
    }

    fn close_query(&mut self, reference: &str, text: String) {
        if let Some(mut query) = self.query.clone().filter(|q| q.reference == reference) {
            tracing::info!("the question failed: {text}");
            query.fail(text, Instant::now());
            self.set_query(query);
        }
    }

    fn set_query(&mut self, query: Query) {
        if self.query.as_ref() != Some(&query) {
            self.emit(Event::Query(Box::new(query.clone())));
            self.query = Some(query);
        }
    }

    fn service_name(&self) -> String {
        self.service
            .as_ref()
            .map_or_else(|| "the service".to_owned(), |s| s.discovery.service_name.clone())
    }

    fn sign_in(&mut self) {
        let Some(service) = &self.service else {
            return self.notify_error(
                Kind::Login,
                "The service is not available. Custos cannot start the login.",
            );
        };
        let pending = auth::begin(service);
        self.emit(Event::OpenUrl(pending.authorize_url.clone()));
        self.pending = Some(pending);
    }

    async fn complete_sign_in(&mut self, link: &str) {
        if !auth::is_callback(link) {
            return tracing::debug!("ignored link {link}");
        }
        let (Some(pending), Some(service)) = (self.pending.take(), self.service.clone()) else {
            return self.notify_error(Kind::Login, "No login is in progress. Use Sign in in the Custos menu.");
        };

        let result = match auth::code_from_callback(&pending, link) {
            Ok(code) => auth::exchange_code(&self.http, &service, &pending, &code).await,
            Err(e) => Err(e),
        };
        match result {
            Ok(tokens) => {
                self.save_tokens(tokens).await;
                self.expire(Kind::SignInRequired);
                // The user can be a new one, so the stream and the query try again.
                self.stream.forbidden = false;
                self.stream.reauthorized = false;
                self.set_query_forbidden(false);
                self.notify(Notification {
                    reference: Some(Kind::Login.into()),
                    title: "Signed in".into(),
                    body: format!("Custos sends stockpile data to {}.", service.discovery.service_name),
                    is_error: false,
                    lifetime: lines::LIFETIME,
                });
            }
            Err(e) => self.notify_error(Kind::Login, &e.to_string()),
        }
    }

    async fn sign_out(&mut self) {
        if let (Some(tokens), Some(service)) = (&self.tokens, &self.service) {
            auth::revoke(&self.http, service, tokens).await;
        }
        self.forget_tokens().await;
        self.stream.forbidden = false;
        self.stream.position = None;
        self.set_query_forbidden(false);
    }

    async fn load_tokens(&self) -> Option<Tokens> {
        let store = self.settings.store.clone();
        match tokio::task::spawn_blocking(move || store.load()).await {
            Ok(Ok(tokens)) => tokens,
            Ok(Err(e)) => {
                tracing::warn!("{e}");
                None
            }
            Err(e) => {
                tracing::warn!("{e}");
                None
            }
        }
    }

    async fn save_tokens(&mut self, tokens: Tokens) {
        let store = self.settings.store.clone();
        let copy = tokens.clone();
        if let Ok(Err(e)) = tokio::task::spawn_blocking(move || store.save(&copy)).await {
            // The session still works until Custos stops.
            self.notify_error(Kind::TokenStore, &e.to_string());
        }
        self.tokens = Some(tokens);
    }

    async fn forget_tokens(&mut self) {
        self.tokens = None;
        let store = self.settings.store.clone();
        if let Ok(Err(e)) = tokio::task::spawn_blocking(move || store.clear()).await {
            tracing::warn!("{e}");
        }
    }

    fn notify(&self, notification: Notification) {
        self.emit(Event::Notify(notification));
    }

    /// Shows an error, but not an identical error that showed less than [`ERROR_REPEAT`] before.
    fn notify_error(&mut self, kind: Kind, message: &str) {
        let now = Instant::now();
        let key = (Reference::Local(kind), message.to_owned());
        if self
            .shown_errors
            .get(&key)
            .is_some_and(|shown| now < *shown + ERROR_REPEAT)
        {
            return;
        }
        tracing::warn!("{message}");
        self.shown_errors.insert(key.clone(), now);
        self.notify(Notification {
            reference: Some(key.0),
            title: "Custos".into(),
            body: message.to_owned(),
            is_error: true,
            lifetime: lines::ERROR_LIFETIME,
        });
    }

    /// Removes the message of this kind. The error can then show again at once if it occurs again.
    fn expire(&mut self, kind: Kind) {
        let reference = Reference::Local(kind);
        self.shown_errors.retain(|(r, _), _| *r != reference);
        self.emit(Event::Expire(reference));
    }

    fn emit(&self, event: Event) {
        // The receiver is gone only when the application stops.
        let _ = self.events.send(event);
    }
}

/// The next signal of the stream task. Waits for ever when no task runs.
async fn next_signal(task: &mut Option<(JoinHandle<()>, mpsc::UnboundedReceiver<Signal>)>) -> Option<Signal> {
    match task {
        Some((_, signals)) => signals.recv().await,
        None => std::future::pending().await,
    }
}

/// The message in the start delay, with the seconds that are left: `Not watching the map yet (60 s)`.
/// It counts down in place ([`Event::Update`]), and [`listening_notification`] replaces it.
fn waiting_notification(seconds: u64) -> Notification {
    Notification {
        reference: Some(Kind::Upload.into()),
        title: format!("Not watching the map yet ({seconds} s)"),
        body: String::new(),
        is_error: false,
        lifetime: lines::LIFETIME,
    }
}

/// The message at the end of the start delay. The next upload message replaces it.
fn listening_notification() -> Notification {
    Notification {
        reference: Some(Kind::Upload.into()),
        title: "Watching the map for changes".into(),
        body: String::new(),
        is_error: false,
        lifetime: lines::LIFETIME,
    }
}

/// The short message of an accepted upload: `Uploaded 120kB`.
fn accepted_notification(result: &UploadResult) -> Notification {
    Notification {
        reference: Some(Kind::Upload.into()),
        title: format!("Uploaded {}kB", result.size_bytes.div_ceil(1000)),
        body: String::new(),
        is_error: false,
        lifetime: lines::LIFETIME,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::auth::MemoryStore;
    use std::sync::atomic::{AtomicBool, Ordering};
    use wiremock::matchers::{header, method, path};
    use wiremock::{Mock, MockServer, ResponseTemplate};

    const RESULT: &str = r#"{"status":"accepted","received_at":"2026-11-17T14:05:00Z","size_bytes":8,
        "sha256":"0000000000000000000000000000000000000000000000000000000000000000",
        "war":{"war_id":"w","war_number":142},"stockpiles":[]}"#;

    struct Fixture {
        server: MockServer,
        events: mpsc::UnboundedReceiver<Event>,
        commands: mpsc::UnboundedSender<Command>,
        save_dir: tempfile::TempDir,
        game: Arc<AtomicBool>,
        store: Arc<MemoryStore>,
    }

    impl Fixture {
        async fn start(tokens: Option<Tokens>) -> Self {
            Self::start_with(tokens, Arc::new(AtomicBool::new(false))).await
        }

        async fn start_with(tokens: Option<Tokens>, game: Arc<AtomicBool>) -> Self {
            Self::start_service(tokens, game, false, 0).await
        }

        /// A service with a stream at `/api/v1/stream`, and a game that runs. The service accepts each
        /// upload.
        async fn start_streaming(tokens: Option<Tokens>) -> Self {
            let f = Self::start_service(tokens, Arc::new(AtomicBool::new(true)), true, 0).await;
            Mock::given(method("POST"))
                .and(path("/api/v1/uploads"))
                .respond_with(ResponseTemplate::new(200).set_body_raw(RESULT, "application/json"))
                .mount(&f.server)
                .await;
            f
        }

        /// A service, and an agent with no interval and no delay, and with this start delay.
        async fn start_service(tokens: Option<Tokens>, game: Arc<AtomicBool>, stream: bool, start_delay: u64) -> Self {
            let server = crate::discovery::tests::mock_service(
                |d| {
                    d["upload_min_interval_seconds"] = 0.into();
                    if stream {
                        let upload = d["upload_endpoint"].as_str().unwrap().to_owned();
                        d["features_supported"] = serde_json::json!(["upload", "stream", "query"]);
                        d["stream_endpoint"] = upload.replace("/uploads", "/stream").into();
                        d["query_endpoint"] = upload.replace("/uploads", "/query").into();
                        d["service_documentation"] = "https://example.com/docs".into();
                    }
                },
                |_| {},
            )
            .await;

            let save_dir = tempfile::tempdir().unwrap();
            std::fs::write(save_dir.path().join("1_MapData.sav"), b"GVAS0001").unwrap();
            let store = Arc::new(MemoryStore::default());
            if let Some(tokens) = &tokens {
                store.save(tokens).unwrap();
            }

            // A literal string, because a path on Windows holds backslashes.
            let config = config(&server, save_dir.path(), start_delay);
            let settings = Settings {
                config,
                store: store.clone(),
                is_game_running: Box::new({
                    let game = game.clone();
                    move || game.load(Ordering::Relaxed)
                }),
                steam_roots: vec![],
                tick: Duration::from_millis(20),
                process_poll: Duration::from_millis(20),
                time_zone: Some("Europe/Oslo".into()),
                locale: Some("nb-NO".into()),
                message_log: Some(MessageLog::new(save_dir.path().join("messages.jsonl"))),
            };

            let (event_tx, events) = mpsc::unbounded_channel();
            let (commands, command_rx) = mpsc::unbounded_channel();
            tokio::spawn(Agent::new(settings, event_tx).run(command_rx));

            Self {
                server,
                events,
                commands,
                save_dir,
                game,
                store,
            }
        }

        /// Waits until the agent listens to the changes of the file, and changes it.
        async fn listen_and_change(&mut self) {
            self.next(is_listening).await;
            std::fs::write(self.save_dir.path().join("1_MapData.sav"), b"GVAS0001").unwrap();
        }

        /// The number of uploads that the service received.
        async fn uploads(&self) -> usize {
            let requests = self.server.received_requests().await.unwrap();
            requests.iter().filter(|r| r.url.path() == "/api/v1/uploads").count()
        }

        /// Waits until the service received a request that matches.
        async fn request(&self, wanted: impl Fn(&wiremock::Request) -> bool) {
            tokio::time::timeout(Duration::from_secs(5), async {
                while !self.server.received_requests().await.unwrap().iter().any(&wanted) {
                    tokio::time::sleep(Duration::from_millis(20)).await;
                }
            })
            .await
            .expect("the request did not arrive");
        }

        /// The number of requests to the stream.
        async fn stream_requests(&self) -> usize {
            let requests = self.server.received_requests().await.unwrap();
            requests.iter().filter(|r| r.url.path() == STREAM).count()
        }

        fn start_game(&self) {
            self.game.store(true, Ordering::Relaxed);
        }

        fn stop_game(&self) {
            self.game.store(false, Ordering::Relaxed);
        }

        async fn next(&mut self, wanted: impl Fn(&Event) -> bool) -> Event {
            tokio::time::timeout(Duration::from_secs(5), async {
                loop {
                    let event = self.events.recv().await.unwrap();
                    if wanted(&event) {
                        return event;
                    }
                }
            })
            .await
            .expect("the event did not arrive")
        }
    }

    const STREAM: &str = "/api/v1/stream";

    /// A configuration with no interval and no delay, and with this start delay.
    fn config(server: &MockServer, save_dir: &std::path::Path, start_delay: u64) -> Config {
        // A literal string, because a path on Windows holds backslashes.
        toml::from_str(&format!(
            "service_url = \"{}\"\nupload_interval_seconds = 0\nupload_delay_seconds = 0\n\
             upload_start_delay_seconds = {start_delay}\nsave_dir = '{}'",
            server.uri(),
            save_dir.display()
        ))
        .unwrap()
    }

    fn event_stream(body: &str) -> ResponseTemplate {
        ResponseTemplate::new(200).set_body_raw(body.to_owned(), "text/event-stream")
    }

    fn is_stream_error(e: &Event) -> bool {
        matches!(e, Event::Notify(n) if n.is_error && n.reference == Some(Kind::Stream.into()))
    }

    fn tokens(access: &str) -> Tokens {
        Tokens {
            access_token: access.into(),
            refresh_token: Some("r1".into()),
            expires_at: None,
        }
    }

    fn is_state(state: State) -> impl Fn(&Event) -> bool {
        move |e| *e == Event::State(state.clone())
    }

    fn is_notification(e: &Event) -> bool {
        matches!(e, Event::Notify(_))
    }

    fn is_listening(e: &Event) -> bool {
        *e == Event::Notify(listening_notification())
    }

    #[tokio::test]
    async fn uploads_while_the_game_runs_and_goes_idle_when_it_stops() {
        let mut f = Fixture::start(Some(tokens("a1"))).await;
        Mock::given(method("POST"))
            .and(path("/api/v1/uploads"))
            .and(header("authorization", "Bearer a1"))
            .respond_with(ResponseTemplate::new(200).set_body_raw(RESULT, "application/json"))
            .expect(1)
            .mount(&f.server)
            .await;

        f.next(is_state(State::Idle)).await;
        f.start_game();
        f.next(|e| *e == Event::GameRunning(true)).await;
        f.next(is_state(State::Watching)).await;
        f.listen_and_change().await;

        // An accepted upload expires the errors of the upload and of the service.
        f.next(|e| *e == Event::Expire(Kind::UploadError.into())).await;
        f.next(|e| *e == Event::Expire(Kind::ServiceError.into())).await;
        let Event::Notify(n) = f.next(is_notification).await else {
            unreachable!()
        };
        assert_eq!(n.reference, Some(Kind::Upload.into()));
        assert_eq!(n.text(), "Uploaded 1kB");

        f.stop_game();
        f.next(|e| *e == Event::GameRunning(false)).await;
        f.next(is_state(State::Idle)).await;
        // The same file is not sent again: wiremock checks expect(1) when the server drops.
    }

    #[tokio::test]
    async fn game_that_runs_before_the_start_opens_the_overlay() {
        let game = Arc::new(AtomicBool::new(true));
        let mut f = Fixture::start_with(Some(tokens("a1")), game).await;
        Mock::given(method("POST"))
            .respond_with(ResponseTemplate::new(200).set_body_raw(RESULT, "application/json"))
            .mount(&f.server)
            .await;

        f.next(|e| *e == Event::GameRunning(true)).await;
        f.next(is_listening).await;
    }

    #[tokio::test]
    async fn new_save_folder_applies_without_a_restart() {
        let mut f = Fixture::start(Some(tokens("a1"))).await;
        Mock::given(method("POST"))
            .respond_with(ResponseTemplate::new(200).set_body_raw(RESULT, "application/json"))
            .expect(2)
            .mount(&f.server)
            .await;
        f.start_game();
        f.listen_and_change().await;
        f.next(is_notification).await;

        let other = tempfile::tempdir().unwrap();
        std::fs::write(other.path().join("1_MapData.sav"), b"GVAS0003").unwrap();
        let config = config(&f.server, other.path(), 0);
        f.commands.send(Command::Reconfigure(Box::new(config))).unwrap();
        f.next(is_listening).await;
        std::fs::write(other.path().join("1_MapData.sav"), b"GVAS0003").unwrap();
        f.next(is_notification).await;
    }

    #[tokio::test]
    async fn unreachable_service_shows_an_error_with_the_cause() {
        // Nothing listens on port 1, so the connection fails at once.
        let config: Config = toml::from_str("service_url = \"http://localhost:1\"").unwrap();
        let game = Arc::new(AtomicBool::new(false));
        let settings = Settings {
            config,
            store: Arc::new(MemoryStore::default()),
            is_game_running: Box::new({
                let game = game.clone();
                move || game.load(Ordering::Relaxed)
            }),
            steam_roots: vec![],
            tick: Duration::from_millis(20),
            process_poll: Duration::from_millis(20),
            time_zone: None,
            locale: None,
            message_log: None,
        };
        let (event_tx, mut events) = mpsc::unbounded_channel();
        let (_commands, command_rx) = mpsc::unbounded_channel();
        tokio::spawn(Agent::new(settings, event_tx).run(command_rx));

        let notification = tokio::time::timeout(Duration::from_secs(5), async {
            loop {
                if let Some(Event::Notify(n)) = events.recv().await {
                    return n;
                }
            }
        })
        .await
        .expect("the error did not arrive");
        assert!(notification.is_error);
        assert!(
            notification
                .body
                .starts_with("The service at http://localhost:1/ is not available: "),
            "{}",
            notification.body
        );
        assert!(
            !notification.body.contains("error sending request"),
            "{}",
            notification.body
        );

        // The overlay opens when the game starts, so the error shows again at once.
        game.store(true, Ordering::Relaxed);
        let again = tokio::time::timeout(Duration::from_secs(5), async {
            let mut started = false;
            loop {
                match events.recv().await {
                    Some(Event::GameRunning(true)) => started = true,
                    Some(Event::Notify(n)) if started && n.reference == Some(Kind::ServiceError.into()) => return n,
                    _ => {}
                }
            }
        })
        .await
        .expect("the error did not show again");
        assert_eq!(again.body, notification.body);
    }

    #[tokio::test]
    async fn changed_file_is_sent_again() {
        let mut f = Fixture::start(Some(tokens("a1"))).await;
        Mock::given(method("POST"))
            .respond_with(ResponseTemplate::new(200).set_body_raw(RESULT, "application/json"))
            .expect(2)
            .mount(&f.server)
            .await;

        f.start_game();
        f.listen_and_change().await;
        f.next(is_notification).await;
        std::fs::write(f.save_dir.path().join("1_MapData.sav"), b"GVAS0002").unwrap();
        f.next(is_notification).await;
    }

    #[tokio::test]
    async fn change_in_the_start_delay_is_not_sent_and_the_messages_tell_it() {
        let game = Arc::new(AtomicBool::new(false));
        let mut f = Fixture::start_service(Some(tokens("a1")), game, false, 2).await;
        Mock::given(method("POST"))
            .respond_with(ResponseTemplate::new(200).set_body_raw(RESULT, "application/json"))
            .expect(1)
            .mount(&f.server)
            .await;

        f.start_game();
        f.next(is_state(State::Watching)).await;
        let Event::Notify(n) = f.next(is_notification).await else {
            unreachable!()
        };
        assert_eq!(n.text(), "Not watching the map yet (2 s)");
        assert_eq!(n.reference, Some(Kind::Upload.into()));
        std::fs::write(f.save_dir.path().join("1_MapData.sav"), b"GVAS0002").unwrap();
        // The message counts down in place.
        let Event::Update(n) = f.next(|e| matches!(e, Event::Update(_))).await else {
            unreachable!()
        };
        assert_eq!(n.text(), "Not watching the map yet (1 s)");
        f.next(is_listening).await;
        tokio::time::sleep(Duration::from_millis(200)).await;
        assert_eq!(f.uploads().await, 0);

        std::fs::write(f.save_dir.path().join("1_MapData.sav"), b"GVAS0003").unwrap();
        let Event::Notify(n) = f.next(is_notification).await else {
            unreachable!()
        };
        assert_eq!(n.text(), "Uploaded 1kB");
    }

    #[tokio::test]
    async fn rejected_token_is_refreshed_one_time() {
        let mut f = Fixture::start(Some(tokens("old"))).await;
        Mock::given(method("POST"))
            .and(path("/api/v1/uploads"))
            .and(header("authorization", "Bearer old"))
            .respond_with(ResponseTemplate::new(401))
            .mount(&f.server)
            .await;
        Mock::given(method("POST"))
            .and(path("/token"))
            .respond_with(ResponseTemplate::new(200).set_body_json(serde_json::json!({"access_token": "new"})))
            .mount(&f.server)
            .await;
        Mock::given(method("POST"))
            .and(path("/api/v1/uploads"))
            .and(header("authorization", "Bearer new"))
            .respond_with(ResponseTemplate::new(200).set_body_raw(RESULT, "application/json"))
            .mount(&f.server)
            .await;

        f.start_game();
        f.listen_and_change().await;
        let Event::Notify(n) = f.next(is_notification).await else {
            unreachable!()
        };

        assert!(!n.is_error, "{}", n.body);
        assert_eq!(f.store.load().unwrap().unwrap().access_token, "new");
    }

    #[tokio::test]
    async fn failed_refresh_signs_out() {
        let mut f = Fixture::start(Some(tokens("old"))).await;
        Mock::given(method("POST"))
            .and(path("/api/v1/uploads"))
            .respond_with(ResponseTemplate::new(401))
            .mount(&f.server)
            .await;
        Mock::given(method("POST"))
            .and(path("/token"))
            .respond_with(ResponseTemplate::new(400))
            .mount(&f.server)
            .await;

        f.start_game();
        f.listen_and_change().await;
        f.next(is_state(State::SignedOut)).await;

        assert_eq!(f.store.load().unwrap(), None);
    }

    #[tokio::test]
    async fn sign_in_opens_the_browser_and_the_link_completes_it() {
        let mut f = Fixture::start(None).await;
        Mock::given(method("POST"))
            .and(path("/token"))
            .respond_with(
                ResponseTemplate::new(200)
                    .set_body_json(serde_json::json!({"access_token": "a1", "refresh_token": "r1"})),
            )
            .mount(&f.server)
            .await;

        f.next(is_state(State::SignedOut)).await;
        f.commands.send(Command::SignIn).unwrap();
        let Event::OpenUrl(url) = f.next(|e| matches!(e, Event::OpenUrl(_))).await else {
            unreachable!()
        };
        let state = url.query_pairs().find(|(k, _)| k == "state").unwrap().1.into_owned();

        f.commands
            .send(Command::Link(format!("custos://oauth2callback/?state={state}&code=c1")))
            .unwrap();
        // A completed login expires the line that asks for the login.
        f.next(|e| *e == Event::Expire(Kind::SignInRequired.into())).await;
        f.next(is_state(State::Idle)).await;

        assert_eq!(f.store.load().unwrap().unwrap().access_token, "a1");
    }

    #[tokio::test]
    async fn paused_agent_does_not_upload() {
        let mut f = Fixture::start(Some(tokens("a1"))).await;
        Mock::given(method("POST"))
            .respond_with(ResponseTemplate::new(200))
            .expect(0)
            .mount(&f.server)
            .await;

        f.commands.send(Command::Pause).unwrap();
        f.next(is_state(State::Paused)).await;
        f.start_game();
        tokio::time::sleep(Duration::from_millis(100)).await;
        std::fs::write(f.save_dir.path().join("1_MapData.sav"), b"GVAS0002").unwrap();
        tokio::time::sleep(Duration::from_millis(200)).await;
    }

    #[tokio::test]
    async fn stream_shows_the_messages_and_resumes_at_the_position() {
        let mut f = Fixture::start_streaming(Some(tokens("a1"))).await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .and(header("last-event-id", "1-2"))
            .respond_with(event_stream("id: 1-2\n\n"))
            .with_priority(1)
            .mount(&f.server)
            .await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .and(header("authorization", "Bearer a1"))
            .respond_with(event_stream(
                "id: 1-1\n\nid: 1-2\ndata: {\"kind\":\"event\",\"reference\":\"s:1\",\"text\":\"Depot\"}\n\n",
            ))
            .mount(&f.server)
            .await;

        let Event::Notify(n) = f.next(|e| matches!(e, Event::Notify(n) if n.title == "Test")).await else {
            unreachable!()
        };
        assert_eq!(n.reference, Some(Reference::Service("s:1".into())));
        assert_eq!(n.body, "Depot");
        assert!(!n.is_error);
        let log = std::fs::read_to_string(f.save_dir.path().join("messages.jsonl")).unwrap();
        let logged: serde_json::Value = serde_json::from_str(log.lines().next().unwrap()).unwrap();
        assert_eq!((&logged["kind"], &logged["text"]), (&"event".into(), &"Depot".into()));

        // The service closed the stream, so Custos connects again from its position.
        f.request(|r| r.headers.get("last-event-id").is_some_and(|v| v == "1-2"))
            .await;
    }

    #[tokio::test]
    async fn filter_hides_a_message_and_the_log_keeps_it() {
        let mut f = Fixture::start_streaming(Some(tokens("a1"))).await;
        let mut config = config(&f.server, f.save_dir.path(), 0);
        config.filter.blocklist = vec!["stockpile.changed".into()];
        f.commands.send(Command::Reconfigure(Box::new(config))).unwrap();
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(event_stream(
                "id: 1\ndata: {\"kind\":\"event\",\"type\":\"stockpile.changed\",\"text\":\"hidden\"}\n\n\
                 id: 2\ndata: {\"kind\":\"alert\",\"type\":\"stockpile.low\",\"text\":\"shown\"}\n\n",
            ))
            .mount(&f.server)
            .await;

        let Event::Notify(n) = f.next(|e| matches!(e, Event::Notify(n) if n.title == "Test")).await else {
            unreachable!()
        };
        assert_eq!(n.body, "shown");
        let log = std::fs::read_to_string(f.save_dir.path().join("messages.jsonl")).unwrap();
        let logged: serde_json::Value = serde_json::from_str(log.lines().next().unwrap()).unwrap();
        assert_eq!(
            (&logged["type"], &logged["text"]),
            (&"stockpile.changed".into(), &"hidden".into())
        );
    }

    #[tokio::test]
    async fn message_with_a_reference_and_no_text_removes_the_line() {
        let mut f = Fixture::start_streaming(Some(tokens("a1"))).await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(event_stream(
                "id: 1\ndata: {\"kind\":\"event\",\"reference\":\"s:1\"}\n\n",
            ))
            .mount(&f.server)
            .await;

        f.next(|e| *e == Event::Expire(Reference::Service("s:1".into()))).await;
    }

    #[tokio::test]
    async fn forbidden_stream_shows_an_error_and_does_not_connect_again() {
        let mut f = Fixture::start_streaming(Some(tokens("a1"))).await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(ResponseTemplate::new(403))
            .mount(&f.server)
            .await;

        f.next(is_stream_error).await;
        tokio::time::sleep(Duration::from_millis(1500)).await;
        assert_eq!(f.stream_requests().await, 1);
    }

    #[tokio::test]
    async fn rate_limited_stream_waits_for_retry_after() {
        let f = Fixture::start_streaming(Some(tokens("a1"))).await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(ResponseTemplate::new(429).insert_header("Retry-After", "60"))
            .mount(&f.server)
            .await;

        f.request(|r| r.url.path() == STREAM).await;
        tokio::time::sleep(Duration::from_millis(1500)).await;
        assert_eq!(f.stream_requests().await, 1);
    }

    #[tokio::test]
    async fn failed_stream_shows_an_error_from_the_second_failure() {
        let mut f = Fixture::start_streaming(Some(tokens("a1"))).await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(ResponseTemplate::new(503))
            .mount(&f.server)
            .await;

        let Event::Notify(n) = f.next(is_stream_error).await else {
            unreachable!()
        };
        assert!(n.body.contains("503"), "{}", n.body);
        assert!(f.stream_requests().await >= 2);
    }

    #[tokio::test]
    async fn unauthorized_stream_refreshes_one_time() {
        let mut f = Fixture::start_streaming(Some(tokens("old"))).await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .and(header("authorization", "Bearer old"))
            .respond_with(ResponseTemplate::new(401))
            .mount(&f.server)
            .await;
        Mock::given(method("POST"))
            .and(path("/token"))
            .respond_with(ResponseTemplate::new(200).set_body_json(serde_json::json!({"access_token": "new"})))
            .mount(&f.server)
            .await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .and(header("authorization", "Bearer new"))
            .respond_with(event_stream("id: 1\ndata: {\"kind\":\"event\",\"text\":\"a\"}\n\n"))
            .mount(&f.server)
            .await;

        f.next(|e| matches!(e, Event::Notify(n) if n.body == "a")).await;
        assert_eq!(f.store.load().unwrap().unwrap().access_token, "new");
    }

    #[tokio::test]
    async fn second_unauthorized_stream_signs_out() {
        let mut f = Fixture::start_streaming(Some(tokens("old"))).await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(ResponseTemplate::new(401))
            .mount(&f.server)
            .await;
        Mock::given(method("POST"))
            .and(path("/token"))
            .respond_with(ResponseTemplate::new(200).set_body_json(serde_json::json!({"access_token": "new"})))
            .mount(&f.server)
            .await;

        f.next(is_state(State::SignedOut)).await;
        assert_eq!(f.store.load().unwrap(), None);
    }

    #[tokio::test]
    async fn missing_stream_endpoint_gets_the_discovery_again() {
        let f = Fixture::start_streaming(Some(tokens("a1"))).await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(ResponseTemplate::new(404))
            .mount(&f.server)
            .await;

        f.request(|r| r.url.path() == STREAM).await;
        tokio::time::timeout(Duration::from_secs(5), async {
            loop {
                let requests = f.server.received_requests().await.unwrap();
                let discovery = "/.well-known/custos-configuration";
                if requests.iter().filter(|r| r.url.path() == discovery).count() >= 2 {
                    break;
                }
                tokio::time::sleep(Duration::from_millis(20)).await;
            }
        })
        .await
        .expect("Custos did not get the discovery document again");
    }

    #[tokio::test]
    async fn expiring_token_is_refreshed_before_the_stream_opens() {
        let expiring = Tokens {
            expires_at: Some(auth::unix_now() + 10),
            ..tokens("old")
        };
        let f = Fixture::start_streaming(Some(expiring)).await;
        Mock::given(method("POST"))
            .and(path("/token"))
            .respond_with(
                ResponseTemplate::new(200).set_body_json(serde_json::json!({"access_token": "new", "expires_in": 300})),
            )
            .mount(&f.server)
            .await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(event_stream("id: 1\n\n"))
            .mount(&f.server)
            .await;

        f.request(|r| r.url.path() == STREAM).await;
        let requests = f.server.received_requests().await.unwrap();
        let stream = requests.iter().find(|r| r.url.path() == STREAM).unwrap();
        assert_eq!(stream.headers.get("authorization").unwrap(), "Bearer new");
    }

    #[tokio::test]
    async fn unavailable_token_endpoint_keeps_the_tokens() {
        let expired = Tokens {
            expires_at: Some(0),
            ..tokens("old")
        };
        let mut f = Fixture::start(Some(expired)).await;
        Mock::given(method("POST"))
            .and(path("/token"))
            .respond_with(ResponseTemplate::new(503))
            .mount(&f.server)
            .await;

        f.start_game();
        f.listen_and_change().await;
        let Event::Notify(n) = f.next(is_notification).await else {
            unreachable!()
        };
        assert!(n.body.starts_with("Cannot get a new access token"), "{}", n.body);
        assert_eq!(f.store.load().unwrap().unwrap().refresh_token.as_deref(), Some("r1"));
    }

    const QUERY: &str = "/api/v1/query";

    /// The query of the next event.
    async fn next_query(f: &mut Fixture) -> Query {
        let Event::Query(query) = f.next(|e| matches!(e, Event::Query(_))).await else {
            unreachable!()
        };
        *query
    }

    /// Sends a question after the agent knows the service.
    async fn ask(f: &mut Fixture, text: &str) {
        f.next(is_state(State::Watching)).await;
        let input = Input::Ask {
            text: text.into(),
            new_conversation: false,
        };
        f.commands.send(Command::Query(input)).unwrap();
    }

    #[tokio::test]
    async fn question_is_sent_and_the_response_gives_its_state() {
        let mut f = Fixture::start_streaming(Some(tokens("a1"))).await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(event_stream("id: 1-1\n\n"))
            .mount(&f.server)
            .await;
        Mock::given(method("POST"))
            .and(path(QUERY))
            .and(header("authorization", "Bearer a1"))
            .respond_with(|request: &wiremock::Request| {
                let body: serde_json::Value = serde_json::from_slice(&request.body).unwrap();
                assert_eq!(body["text"], "How many rifles?");
                assert_eq!(body["time_zone"], "Europe/Oslo");
                assert_eq!(body["locale"], "nb-NO");
                ResponseTemplate::new(202).set_body_json(serde_json::json!({
                    "reference": body["reference"],
                    "state": "working",
                    "deadline": "2099-01-01T00:00:00Z"
                }))
            })
            .mount(&f.server)
            .await;

        ask(&mut f, "How many rifles?").await;
        let sending = next_query(&mut f).await;
        assert_eq!(sending.state, QueryState::Sending);
        assert_eq!(sending.question.as_deref(), Some("How many rifles?"));
        let working = next_query(&mut f).await;
        assert_eq!(working.reference, sending.reference);
        assert_eq!(working.state, QueryState::Working);
        assert!(working.deadline.is_some());
    }

    #[tokio::test]
    async fn service_with_a_query_makes_the_query_available() {
        let mut f = Fixture::start_streaming(Some(tokens("a1"))).await;
        f.next(|e| *e == Event::QueryAvailable(true)).await;
    }

    #[tokio::test]
    async fn documentation_of_the_service_goes_to_the_application() {
        let mut f = Fixture::start_streaming(Some(tokens("a1"))).await;
        let docs = url::Url::parse("https://example.com/docs").unwrap();
        f.next(|e| *e == Event::Documentation(Some(docs.clone()))).await;

        let mut f = Fixture::start(Some(tokens("a1"))).await;
        f.next(|e| *e == Event::Documentation(None)).await;
    }

    #[tokio::test]
    async fn refused_question_closes_with_the_cause_of_the_service() {
        let mut f = Fixture::start_streaming(Some(tokens("a1"))).await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(event_stream("id: 1-1\n\n"))
            .mount(&f.server)
            .await;
        Mock::given(method("POST"))
            .and(path(QUERY))
            .respond_with(
                ResponseTemplate::new(409).set_body_json(
                    serde_json::json!({"title": "Conflict", "detail": "Another client has an open query."}),
                ),
            )
            .mount(&f.server)
            .await;

        ask(&mut f, "Hi").await;
        next_query(&mut f).await;
        let closed = next_query(&mut f).await;
        assert_eq!(closed.state, QueryState::Closed);
        assert!(closed.local_error);
        assert_eq!(closed.text.as_deref(), Some("Another client has an open query."));
    }

    #[tokio::test]
    async fn question_refused_for_the_user_hides_the_query_until_the_next_sign_in() {
        let mut f = Fixture::start_streaming(Some(tokens("a1"))).await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(event_stream("id: 1-1\n\n"))
            .mount(&f.server)
            .await;
        Mock::given(method("POST"))
            .and(path(QUERY))
            .respond_with(ResponseTemplate::new(403).set_body_json(
                serde_json::json!({"title": "Forbidden", "detail": "You may not ask questions in this guild."}),
            ))
            .mount(&f.server)
            .await;
        Mock::given(method("POST"))
            .and(path("/token"))
            .respond_with(
                ResponseTemplate::new(200)
                    .set_body_json(serde_json::json!({"access_token": "a2", "refresh_token": "r2"})),
            )
            .mount(&f.server)
            .await;

        f.next(|e| *e == Event::QueryAvailable(true)).await;
        ask(&mut f, "Hi").await;
        f.next(|e| *e == Event::QueryAvailable(false)).await;

        f.commands.send(Command::SignIn).unwrap();
        let Event::OpenUrl(url) = f.next(|e| matches!(e, Event::OpenUrl(_))).await else {
            unreachable!()
        };
        let state = url.query_pairs().find(|(k, _)| k == "state").unwrap().1.into_owned();
        f.commands
            .send(Command::Link(format!("custos://oauth2callback/?state={state}&code=c1")))
            .unwrap();
        f.next(|e| *e == Event::QueryAvailable(true)).await;
    }

    #[tokio::test]
    async fn other_refusal_keeps_the_query_available() {
        let mut f = Fixture::start_streaming(Some(tokens("a1"))).await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(event_stream("id: 1-1\n\n"))
            .mount(&f.server)
            .await;
        Mock::given(method("POST"))
            .and(path(QUERY))
            .respond_with(ResponseTemplate::new(409))
            .mount(&f.server)
            .await;

        f.next(|e| *e == Event::QueryAvailable(true)).await;
        ask(&mut f, "Hi").await;
        // The agent tells a 403 before it closes the query, so the events until the end show it.
        loop {
            let event = tokio::time::timeout(Duration::from_secs(5), f.events.recv())
                .await
                .expect("the query did not close")
                .unwrap();
            assert_ne!(event, Event::QueryAvailable(false));
            if matches!(&event, Event::Query(q) if q.state == QueryState::Closed) {
                break;
            }
        }
    }

    #[tokio::test]
    async fn stream_gives_the_open_query_and_ignores_the_messages_of_another_query() {
        let mut f = Fixture::start_streaming(Some(tokens("a1"))).await;
        let message = |reference: &str, state: &str, extra: &str| {
            format!("data: {{\"kind\":\"query\",\"reference\":\"{reference}\",\"state\":\"{state}\"{extra}}}\n\n")
        };
        let body = [
            "id: 1-1\n\n".to_owned(),
            message("q1", "working", r#","deadline":"2099-01-01T00:00:00Z""#),
            message("q2", "working", r#","deadline":"2099-01-01T00:00:00Z""#),
            message("q1", "closed", r#","cause":"answer","text":"Done.""#),
        ]
        .concat();
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(event_stream(&body))
            .up_to_n_times(1)
            .with_priority(1)
            .mount(&f.server)
            .await;
        Mock::given(method("GET"))
            .and(path(STREAM))
            .respond_with(event_stream("id: 1-2\n\n"))
            .mount(&f.server)
            .await;

        let learned = next_query(&mut f).await;
        assert_eq!((learned.reference.as_str(), learned.state), ("q1", QueryState::Working));
        assert_eq!(learned.question, None);
        let closed = next_query(&mut f).await;
        assert_eq!((closed.reference.as_str(), closed.state), ("q1", QueryState::Closed));
        assert_eq!(closed.text.as_deref(), Some("Done."));
        assert_eq!(closed.cause, Some(query::Cause::Answer));
    }
}
