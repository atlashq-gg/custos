//! The global keys: the key that starts a question at the prompt of the overlay, and the key that
//! switches the overlay off and on. On Linux, the `GlobalShortcuts` portal of the desktop gives them.
//! Sway has no such portal, so the items of the tray menu are the only way there. On Windows, they are
//! hot keys of Windows.

use custos_core::shortcut::Shortcut;
use tauri::AppHandle;

/// Listens for the two keys. On Linux, Custos asks the desktop one time, because the desktop keeps the
/// keys. On Windows, a new call replaces the old keys.
#[cfg(target_os = "linux")]
pub fn listen(app: &AppHandle, ask: &Shortcut, toggle: &Shortcut) {
    let app = app.clone();
    let triggers = [ask.to_portal(), toggle.to_portal()];
    tauri::async_runtime::spawn(async move {
        if let Err(e) = portal::listen(&app, &triggers).await {
            tracing::warn!("the desktop gives no keys: {e}. Use the tray menu.");
        }
    });
}

#[cfg(target_os = "linux")]
mod portal {
    use ashpd::desktop::CreateSessionOptions;
    use ashpd::desktop::global_shortcuts::{BindShortcutsOptions, GlobalShortcuts, NewShortcut};
    use futures_util::StreamExt;
    use tauri::AppHandle;

    /// The IDs of the shortcuts in the portal.
    const ASK: &str = "ask";
    const TOGGLE: &str = "toggle";
    /// The ID of the application for the portal: the identifier in tauri.conf.json.
    const APP_ID: &str = "gg.atlashq.custos";

    /// `triggers` are the keys of the question and of the switch.
    pub async fn listen(app: &AppHandle, [ask, toggle]: &[String; 2]) -> ashpd::Result<()> {
        // A host application tells the portal its ID before it uses a portal. An older portal does not
        // have the registry, and then uses no ID.
        if let Err(e) = ashpd::register_host_app(APP_ID.try_into()?).await {
            tracing::debug!("cannot register the application ID with the portal: {e}");
        }
        let portal = GlobalShortcuts::new().await?;
        let session = portal.create_session(CreateSessionOptions::default()).await?;
        let shortcuts = [
            NewShortcut::new(ASK, "Ask the service a question").preferred_trigger(ask.as_str()),
            NewShortcut::new(TOGGLE, "Switch the overlay off and on").preferred_trigger(toggle.as_str()),
        ];
        let bound = portal
            .bind_shortcuts(&session, &shortcuts, None, BindShortcutsOptions::default())
            .await?
            .response()?;
        for shortcut in bound.shortcuts() {
            let key = shortcut.trigger_description().to_owned();
            tracing::info!("the key {key} is bound to {}", shortcut.id());
            if shortcut.id() == ASK && !key.is_empty() {
                let _ = app.run_on_main_thread(move || crate::ask::set_key(key));
            }
        }
        let mut activated = portal.receive_activated().await?;
        while let Some(activation) = activated.next().await {
            match activation.shortcut_id() {
                ASK => {
                    let _ = app.run_on_main_thread(crate::ask::start);
                }
                TOGGLE => crate::toggle_overlay(app),
                _ => {}
            }
        }
        // The session stays open while the stream of signals lives.
        drop(session);
        Ok(())
    }
}

/// Listens for the two keys as hot keys of Windows, in place of the old keys.
#[cfg(windows)]
pub fn listen(app: &AppHandle, ask: &Shortcut, toggle: &Shortcut) {
    use tauri_plugin_global_shortcut::{GlobalShortcutExt, ShortcutState};

    let shortcuts = app.global_shortcut();
    if let Err(e) = shortcuts.unregister_all() {
        tracing::warn!("cannot remove the old keys: {e}");
    }
    let result = shortcuts.on_shortcut(ask.to_string().as_str(), |app, _, event| {
        if event.state == ShortcutState::Pressed {
            let _ = app.run_on_main_thread(crate::ask::start);
        }
    });
    if let Err(e) = result {
        tracing::warn!("cannot use the key {ask} for a question: {e}. Use Ask a question in the tray menu.");
    }
    let result = shortcuts.on_shortcut(toggle.to_string().as_str(), |app, _, event| {
        if event.state == ShortcutState::Pressed {
            crate::toggle_overlay(app);
        }
    });
    if let Err(e) = result {
        tracing::warn!("cannot use the key {toggle} for the overlay: {e}. Use the tray menu.");
    }
}

#[cfg(not(any(target_os = "linux", windows)))]
pub fn listen(_app: &AppHandle, _ask: &Shortcut, _toggle: &Shortcut) {}
