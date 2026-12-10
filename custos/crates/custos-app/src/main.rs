//! The tray application of Custos: a tray menu, the overlay while Foxhole runs, desktop notifications,
//! the question at the prompt of the overlay, and the deep link `custos://oauth2callback` for the login. The work happens in
//! [`custos_core::agent::Agent`].

// A release build on Windows opens no console window.
#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod ask;
mod keys;
mod overlay;

use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Mutex, OnceLock};

use custos_core::agent::{Agent, Command, Event, Settings, State};
use custos_core::config;
use custos_core::rotating_file::RotatingFile;
use custos_core::update::{self, Release};
use tauri::menu::{CheckMenuItem, Menu, MenuItem, PredefinedMenuItem};
use tauri::tray::TrayIconBuilder;
use tauri::{AppHandle, Manager, RunEvent, Wry};
use tauri_plugin_deep_link::DeepLinkExt;
use tauri_plugin_notification::NotificationExt;
use tauri_plugin_opener::OpenerExt;
use tokio::sync::mpsc;
use tracing_subscriber::prelude::*;
use tracing_subscriber::{EnvFilter, Registry, fmt, reload};

const TRAY_ID: &str = "custos";

/// The menu and the items that change, the last state of the agent, and the agent.
struct Tray {
    menu: Menu<Wry>,
    status: MenuItem<Wry>,
    pause: MenuItem<Wry>,
    sign: MenuItem<Wry>,
    ask: MenuItem<Wry>,
    /// Checked while the overlay is on: by the configuration, or by the switch.
    overlay: CheckMenuItem<Wry>,
    /// In the menu only while the service has a page of documentation, which it opens.
    docs: MenuItem<Wry>,
    docs_url: Mutex<Option<tauri::Url>>,
    /// The page of a newer release, when Custos found one. Its item is then in the menu.
    update_url: Mutex<Option<tauri::Url>>,
    /// The channel to the agent, and the configuration that it runs with. `None` until the
    /// configuration is valid.
    agent: Mutex<Option<(mpsc::UnboundedSender<Command>, config::Config)>>,
    state: Mutex<Option<State>>,
    game_running: AtomicBool,
    /// The key that starts a question and the key that switches the overlay, after Custos asked the
    /// desktop for them.
    keys: Mutex<Option<[String; 2]>>,
    /// The state of the overlay that the key or the tray item set, until the next change of the
    /// configuration. `None` for `enabled` of the configuration.
    overlay_switch: Mutex<Option<bool>>,
}

impl Tray {
    fn send(&self, command: Command) {
        if let Some((commands, _)) = &*self.agent.lock().expect("the agent lock is not poisoned") {
            let _ = commands.send(command);
        }
    }

    /// The `[overlay]` table, with `enabled` from the switch when it is set.
    fn overlay(&self) -> config::Overlay {
        let mut overlay = self.config(|config| config.overlay.clone()).unwrap_or_default();
        if let Some(on) = *self.overlay_switch.lock().expect("the switch lock is not poisoned") {
            overlay.enabled = on;
        }
        overlay
    }

    /// A value of the configuration that the agent runs with. `None` until the configuration is valid.
    fn config<T>(&self, value: impl FnOnce(&config::Config) -> T) -> Option<T> {
        self.agent
            .lock()
            .expect("the agent lock is not poisoned")
            .as_ref()
            .map(|(_, config)| value(config))
    }
}

fn main() {
    // The log starts with the `[log]` table of the configuration, so it starts after the load.
    let mut new_file = None;
    let loaded = config::default_path().and_then(|path| {
        new_file = (!path.exists()).then(|| path.clone());
        config::load(&path)
    });
    let default_log = config::Log::default();
    start_log(loaded.as_ref().map_or(&default_log, |config| &config.log));
    if let (Some(path), Ok(_)) = (new_file, &loaded) {
        tracing::info!("Custos wrote the configuration file {}", path.display());
    }
    #[cfg(target_os = "linux")]
    if let Ok(config) = &loaded {
        restart_with_x11(config.overlay.enabled);
    }

    // The single-instance plugin is first: a second start, for example from the login link, gives its
    // arguments to the first instance, and the deep-link plugin reads the link from them.
    let builder = tauri::Builder::default()
        .plugin(tauri_plugin_single_instance::init(|_app, _argv, _cwd| {}))
        .plugin(tauri_plugin_deep_link::init())
        .plugin(tauri_plugin_notification::init())
        .plugin(tauri_plugin_opener::init());
    #[cfg(windows)]
    let builder = builder.plugin(tauri_plugin_global_shortcut::Builder::new().build());
    let app = builder
        .invoke_handler(tauri::generate_handler![overlay::overlay_key, overlay::overlay_width])
        .setup(|app| {
            setup(app.handle(), loaded)?;
            Ok(())
        })
        .build(tauri::generate_context!())
        .expect("cannot start Custos");

    app.run(|app, event| {
        // Custos has no window, so no window closing may stop it. Only Quit stops it.
        if let RunEvent::ExitRequested { api, code: None, .. } = event {
            api.prevent_exit();
        } else if let RunEvent::Exit = event {
            app.state::<Tray>().send(Command::Shutdown);
        }
    });
}

/// The filter of the log, which a new `level` in `[log]` replaces. Not set when `RUST_LOG` gives the
/// filter.
static LOG_FILTER: OnceLock<reload::Handle<EnvFilter, Registry>> = OnceLock::new();

/// Starts the log of the application on the standard output and in the file of `[log]`. `RUST_LOG`
/// replaces `level` for both.
fn start_log(log: &config::Log) {
    let from_env = EnvFilter::try_from_default_env().ok();
    let env_set = from_env.is_some();
    let (filter, handle) = reload::Layer::new(from_env.unwrap_or_else(|| EnvFilter::new(&log.level)));
    // A release build on Windows has no console, so the file is the only log there.
    let file = log.path().map(|path| {
        fmt::layer()
            .with_ansi(false)
            .with_writer(Mutex::new(RotatingFile::new(path)))
    });
    tracing_subscriber::registry()
        .with(filter)
        .with(fmt::layer())
        .with(file)
        .init();
    if !env_set {
        let _ = LOG_FILTER.set(handle);
    }
}

/// On GNOME on Wayland, starts Custos again with the X11 backend of GDK, so that the overlay can be an
/// X11 window above the game. The new process replaces this one, so no second instance exists. Returns
/// only when no restart is necessary or the restart fails.
#[cfg(target_os = "linux")]
fn restart_with_x11(overlay_enabled: bool) {
    use std::os::unix::process::CommandExt;

    use custos_core::screen::{X11_MARKER, needs_x11_restart};

    if !needs_x11_restart(|name| std::env::var(name).ok(), overlay_enabled) {
        return;
    }
    // In an AppImage, the executable is in a temporary mount. The AppImage file starts it again.
    let Some(program) = std::env::var_os("APPIMAGE")
        .map(std::path::PathBuf::from)
        .or_else(|| std::env::current_exe().ok())
    else {
        return;
    };
    tracing::info!("GNOME has no layer-shell protocol. Custos starts again with the X11 backend.");
    let error = std::process::Command::new(program)
        .args(std::env::args_os().skip(1))
        .env("GDK_BACKEND", "x11")
        .env(X11_MARKER, "1")
        .exec();
    tracing::warn!("cannot start Custos again with the X11 backend: {error}");
}

fn setup(app: &AppHandle, loaded: Result<config::Config, config::ConfigError>) -> tauri::Result<()> {
    // An AppImage or a development build has no installed desktop file. This registers the scheme for
    // the current binary.
    if let Err(e) = app.deep_link().register_all() {
        tracing::warn!("cannot register the custos:// scheme: {e}");
    }

    let version = MenuItem::with_id(
        app,
        "version",
        concat!("Custos ", env!("CARGO_PKG_VERSION")),
        false,
        None::<&str>,
    )?;
    let status = MenuItem::with_id(app, "status", "Starting", false, None::<&str>)?;
    let pause = MenuItem::with_id(app, "pause", "Pause", false, None::<&str>)?;
    let sign = MenuItem::with_id(app, "sign", "Sign in", false, None::<&str>)?;
    // Enabled while the overlay is open, because the question is typed at its prompt.
    let ask = MenuItem::with_id(app, "ask", "Ask a question", false, None::<&str>)?;
    let enabled = loaded.as_ref().is_ok_and(|config| config.overlay.enabled);
    let overlay = CheckMenuItem::with_id(app, "overlay", "Show the overlay", true, enabled, None::<&str>)?;
    let docs = MenuItem::with_id(app, "docs", "Open the documentation", true, None::<&str>)?;
    let config_item = MenuItem::with_id(app, "config", "Open configuration", true, None::<&str>)?;
    let quit = MenuItem::with_id(app, "quit", "Quit", true, None::<&str>)?;
    let menu = Menu::with_items(
        app,
        &[
            &version,
            &status,
            &PredefinedMenuItem::separator(app)?,
            &pause,
            &sign,
            &ask,
            &overlay,
            &config_item,
            &PredefinedMenuItem::separator(app)?,
            &quit,
        ],
    )?;

    TrayIconBuilder::with_id(TRAY_ID)
        .icon(app.default_window_icon().cloned().expect("the bundle has an icon"))
        .tooltip("Custos")
        .menu(&menu)
        .show_menu_on_left_click(true)
        .on_menu_event(|app, event| on_menu_event(app, &event))
        .build(app)?;

    app.manage(Tray {
        menu,
        status,
        pause,
        sign,
        ask,
        overlay,
        docs,
        docs_url: Mutex::new(None),
        update_url: Mutex::new(None),
        agent: Mutex::new(None),
        state: Mutex::new(None),
        game_running: AtomicBool::new(false),
        keys: Mutex::new(None),
        overlay_switch: Mutex::new(None),
    });

    if loaded.as_ref().is_ok_and(|config| config.check_for_updates) {
        check_for_update(app);
    }
    match loaded {
        Ok(config) => apply(app, config),
        Err(e) => {
            app.state::<Tray>().status.set_text("Not configured")?;
            notify(app, "Custos", &e.to_string());
        }
    }
    if let Ok(path) = config::default_path() {
        follow_configuration(app, path);
    }

    // A login link that started Custos itself, and links that arrive later.
    let handle = app.clone();
    app.deep_link().on_open_url(move |event| {
        for url in event.urls() {
            handle.state::<Tray>().send(Command::Link(url.to_string()));
        }
    });
    if let Ok(Some(urls)) = app.deep_link().get_current() {
        for url in urls {
            app.state::<Tray>().send(Command::Link(url.to_string()));
        }
    }

    Ok(())
}

/// Asks GitHub for a newer stable release of Custos, one time. A failure goes only to the log.
fn check_for_update(app: &AppHandle) {
    let app = app.clone();
    tauri::async_runtime::spawn(async move {
        match update::check().await {
            Ok(Some(release)) => {
                if let Err(e) = show_update(&app, &release) {
                    tracing::warn!("cannot show the new release: {e}");
                }
            }
            Ok(None) => tracing::debug!("Custos {} is the newest stable release", update::VERSION),
            Err(e) => tracing::info!("cannot ask GitHub for a newer release of Custos: {e}"),
        }
    });
}

/// Tells the user about a newer release: a message, and an item below the version in the tray menu
/// that opens the page of the release.
fn show_update(app: &AppHandle, release: &Release) -> tauri::Result<()> {
    tracing::info!("Custos {} is available: {}", release.version, release.url);
    let tray = app.state::<Tray>();
    let item = MenuItem::with_id(
        app,
        "update",
        format!("Get Custos {}", release.version),
        true,
        None::<&str>,
    )?;
    let position = tray.menu.items()?.iter().position(|item| item.id() == "version");
    tray.menu.insert(&item, position.map_or(0, |i| i + 1))?;
    *tray.update_url.lock().expect("the update lock is not poisoned") = Some(release.url.clone());
    let notification = release.notification();
    let handle = app.clone();
    app.run_on_main_thread(move || {
        if let Some(n) = overlay::put(notification) {
            notify(&handle, &n.title, &n.body);
        }
    })
}

/// Applies each change of the configuration file. Custos keeps the last valid configuration when the
/// file is not valid.
fn follow_configuration(app: &AppHandle, path: std::path::PathBuf) {
    let (changes, mut received) = mpsc::unbounded_channel();
    tauri::async_runtime::spawn(config::follow(path, changes));
    let app = app.clone();
    tauri::async_runtime::spawn(async move {
        while let Some(result) = received.recv().await {
            match result {
                Ok(config) => apply(&app, config),
                Err(e) => notify(&app, "Custos", &e.to_string()),
            }
        }
    });
}

/// Applies a configuration. The first configuration and a new service URL start a new agent, because
/// the tokens belong to the service. Other changes go to the running agent.
fn apply(app: &AppHandle, config: config::Config) {
    let tray = app.state::<Tray>();
    let mut agent = tray.agent.lock().expect("the agent lock is not poisoned");
    let old = agent.take();
    if old.as_ref().is_some_and(|(_, old)| *old == config) {
        *agent = old;
        return;
    }
    // Each change of the file ends the switch of the key and the tray item.
    let switched = tray
        .overlay_switch
        .lock()
        .expect("the switch lock is not poisoned")
        .take()
        .is_some();
    let overlay_changed = switched || old.as_ref().is_some_and(|(_, old)| old.overlay != config.overlay);
    if let Some(filter) = LOG_FILTER.get()
        && old.as_ref().is_some_and(|(_, old)| old.log.level != config.log.level)
        && let Err(e) = filter.reload(EnvFilter::new(&config.log.level))
    {
        tracing::warn!("cannot change the level of the log: {e}");
    }
    let commands = match old {
        Some((commands, old)) if old.service_url == config.service_url => {
            let _ = commands.send(Command::Reconfigure(Box::new(config.clone())));
            commands
        }
        old => {
            if let Some((commands, _)) = old {
                let _ = commands.send(Command::Shutdown);
            }
            // The documentation belongs to the old service. The new agent shows its own.
            if let Err(e) = set_documentation(app, None) {
                tracing::warn!("cannot update the tray menu: {e}");
            }
            start_agent(app, config.clone())
        }
    };
    tracing::info!("applied the configuration");
    let query = config.query.clone();
    let toggle = config.overlay.toggle_shortcut();
    *agent = Some((commands, config));
    drop(agent);

    apply_keys(app, &query, &toggle);

    if overlay_changed && let Err(e) = update_overlay(app, tray.game_running.load(Ordering::Relaxed)) {
        tracing::warn!("cannot update the overlay: {e}");
    }
}

/// Applies the `[query]` table and the key of the switch. Custos asks the desktop for the keys one
/// time: the desktop keeps the keys, and its settings change them. On Windows, new keys replace the
/// old ones at once.
fn apply_keys(app: &AppHandle, query: &config::Query, toggle: &custos_core::shortcut::Shortcut) {
    let ask_key = query.shortcut();
    let wanted = [ask_key.to_string(), toggle.to_string()];
    let tray = app.state::<Tray>();
    let mut listening = tray.keys.lock().expect("the key lock is not poisoned");
    let changed = listening.as_ref() != Some(&wanted);
    if listening.is_none() || (cfg!(windows) && changed) {
        keys::listen(app, &ask_key, toggle);
        *listening = Some(wanted);
    }
    drop(listening);
    let query = query.clone();
    if let Err(e) = app.run_on_main_thread(move || ask::configure(&query)) {
        tracing::warn!("cannot apply the query settings: {e}");
    }
}

fn start_agent(app: &AppHandle, config: config::Config) -> mpsc::UnboundedSender<Command> {
    let (commands, command_rx) = mpsc::unbounded_channel();
    let (event_tx, mut events) = mpsc::unbounded_channel();

    tauri::async_runtime::spawn(Agent::new(Settings::desktop(config), event_tx).run(command_rx));

    let app = app.clone();
    tauri::async_runtime::spawn(async move {
        while let Some(event) = events.recv().await {
            if let Err(e) = on_agent_event(&app, event) {
                tracing::warn!("cannot show an event: {e}");
            }
        }
    });

    commands
}

/// The overlay is open while Foxhole runs and the configuration or the switch enables it. If it does
/// not open, Custos shows desktop notifications.
fn update_overlay(app: &AppHandle, game_running: bool) -> tauri::Result<()> {
    let settings = app.state::<Tray>().overlay();
    let handle = app.clone();
    app.run_on_main_thread(move || {
        let enabled = settings.enabled;
        if !game_running || !enabled {
            overlay::close();
        } else if let Err(e) = overlay::open(&handle, settings) {
            tracing::warn!("cannot open the overlay: {e}. Custos shows desktop notifications.");
        }
        let tray = handle.state::<Tray>();
        if let Err(e) = tray
            .ask
            .set_enabled(overlay::is_open())
            .and_then(|()| tray.overlay.set_checked(enabled))
        {
            tracing::warn!("cannot update the tray menu: {e}");
        }
    })
}

/// Switches the overlay off or on, until the next change of the configuration. The key and the tray
/// item call it.
fn toggle_overlay(app: &AppHandle) {
    let tray = app.state::<Tray>();
    let on = !tray.overlay().enabled;
    *tray.overlay_switch.lock().expect("the switch lock is not poisoned") = Some(on);
    tracing::info!(
        "the overlay is {} until the next change of the configuration",
        if on { "on" } else { "off" }
    );
    if let Err(e) = update_overlay(app, tray.game_running.load(Ordering::Relaxed)) {
        tracing::warn!("cannot update the overlay: {e}");
    }
}

fn on_agent_event(app: &AppHandle, event: Event) -> tauri::Result<()> {
    match event {
        Event::State(state) => {
            let tray = app.state::<Tray>();
            tray.status.set_text(state.label())?;
            tray.pause.set_enabled(true)?;
            tray.pause
                .set_text(if state == State::Paused { "Resume" } else { "Pause" })?;
            tray.sign.set_enabled(state != State::Offline)?;
            tray.sign.set_text(if state == State::SignedOut {
                "Sign in"
            } else {
                "Sign out"
            })?;
            if let Some(icon) = app.tray_by_id(TRAY_ID) {
                icon.set_tooltip(Some(format!("Custos: {}", state.label())))?;
            }
            *tray.state.lock().expect("the state lock is not poisoned") = Some(state);
        }
        Event::GameRunning(running) => {
            let tray = app.state::<Tray>();
            tray.game_running.store(running, Ordering::Relaxed);
            if !running && tray.config(|config| config.quit_with_game) == Some(true) {
                tracing::info!("Foxhole stopped: Custos quits (quit_with_game)");
                quit(app);
                return Ok(());
            }
            update_overlay(app, running)?;
        }
        // A message goes to the overlay when it is open, else to a desktop notification.
        Event::Notify(n) => {
            let app = app.clone();
            app.clone().run_on_main_thread(move || {
                if let Some(n) = overlay::put(n) {
                    notify(&app, &n.title, &n.body);
                }
            })?;
        }
        Event::Update(n) => app.run_on_main_thread(move || overlay::update(n))?,
        Event::Expire(reference) => app.run_on_main_thread(move || overlay::expire(&reference))?,
        // The query shows in the overlay. When it is not open, a question or an end shows as a
        // desktop notification.
        Event::QueryAvailable(available) => app.run_on_main_thread(move || ask::set_available(available))?,
        Event::Query(query) => {
            let app = app.clone();
            let title = query.question.clone().unwrap_or_else(|| "Custos".into());
            app.clone().run_on_main_thread(move || {
                if let Some(body) = ask::set(&query) {
                    notify(&app, &title, &body);
                }
            })?;
        }
        Event::OpenUrl(url) => open_url(app, &url),
        Event::Documentation(url) => set_documentation(app, url)?,
    }
    Ok(())
}

/// Opens the URL in the browser. If that fails, a notification shows the URL.
fn open_url(app: &AppHandle, url: &tauri::Url) {
    if let Err(e) = app.opener().open_url(url.as_str(), None::<&str>) {
        notify(
            app,
            "Custos",
            &format!("Cannot open the browser: {e}. Open this link: {url}"),
        );
    }
}

/// Shows the item of the documentation in the menu, above the item of the configuration, while the
/// service has a page of documentation. A tray menu cannot hide an item, so Custos removes it.
fn set_documentation(app: &AppHandle, url: Option<tauri::Url>) -> tauri::Result<()> {
    let tray = app.state::<Tray>();
    let shown = tray.menu.get("docs").is_some();
    if url.is_some() && !shown {
        let position = tray.menu.items()?.iter().position(|item| item.id() == "config");
        tray.menu.insert(&tray.docs, position.unwrap_or(0))?;
    } else if url.is_none() && shown {
        tray.menu.remove(&tray.docs)?;
    }
    *tray.docs_url.lock().expect("the documentation lock is not poisoned") = url;
    Ok(())
}

fn on_menu_event(app: &AppHandle, event: &tauri::menu::MenuEvent) {
    let tray = app.state::<Tray>();
    let state = tray.state.lock().expect("the state lock is not poisoned").clone();

    match event.id().as_ref() {
        "pause" if state == Some(State::Paused) => tray.send(Command::Resume),
        "pause" => tray.send(Command::Pause),
        "sign" if state == Some(State::SignedOut) => tray.send(Command::SignIn),
        "sign" => tray.send(Command::SignOut),
        "ask" => ask::start(),
        "overlay" => toggle_overlay(app),
        "docs" => {
            let url = tray
                .docs_url
                .lock()
                .expect("the documentation lock is not poisoned")
                .clone();
            if let Some(url) = url {
                open_url(app, &url);
            }
        }
        "update" => {
            let url = tray.update_url.lock().expect("the update lock is not poisoned").clone();
            if let Some(url) = url {
                open_url(app, &url);
            }
        }
        "config" => match config::default_path() {
            Ok(path) => {
                if let Err(e) = app.opener().open_path(path.to_string_lossy(), None::<&str>) {
                    notify(app, "Custos", &format!("Cannot open {}: {e}", path.display()));
                }
            }
            Err(e) => notify(app, "Custos", &e.to_string()),
        },
        "quit" => quit(app),
        _ => {}
    }
}

/// Stops the agent and quits Custos.
fn quit(app: &AppHandle) {
    app.state::<Tray>().send(Command::Shutdown);
    app.exit(0);
}

fn notify(app: &AppHandle, title: &str, body: &str) {
    if let Err(e) = app.notification().builder().title(title).body(body).show() {
        tracing::warn!("cannot show a notification: {e}");
    }
}
