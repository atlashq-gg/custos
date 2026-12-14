# Custos

Contract version `v0`. License: MIT ([LICENSE](LICENSE)), except the icons. The icons come from the Foxhole War API of Siege Camp and are under CC BY-NC 4.0 ([icons/LICENSE.md](crates/custos-app/icons/LICENSE.md)). Thus the AppImage must not be sold or used for a commercial purpose.

Custos is a tray application for Linux and Windows. It watches the map data file of Foxhole and sends it to a service that conforms to the [Custos specification](../spec/README.md). It shows the results and the events of the service in an overlay above the game, or as desktop notifications.

## Behavior

- Custos is idle while Foxhole does not run. It does not watch the file, and it does not send data. With `quit_with_game = true`, Custos quits when Foxhole stops. If Foxhole does not run when Custos starts, Custos waits for it.
- While Foxhole runs, Custos watches the save folder. The map data file is old when the game starts, so Custos ignores its changes for `upload_start_delay_seconds`. When the game starts, the overlay shows `Not watching the map yet (60 s)`. The seconds count down, and the message stays until `Watching the map for changes` replaces it at the end of the time. The log shows each change of the file at the level `debug`, also in the start delay, and the end of the start delay at the level `info`.
- When the map data file changes after that time, Custos waits until the file did not change for `upload_delay_seconds`. Each change starts this time again, so that a set of map refreshes goes in one upload. Then Custos sends the full file at the next interval.
- Custos does not send a file that the service already accepted, or a file that the service refused.
- The interval is the larger of `upload_interval_seconds` and the minimum of the service. A `429` response makes Custos wait longer.
- Custos only reads the save files. It sends no file name and no other data. The file name holds the Steam ID of the player.
- If the service has a stream, Custos keeps it open while Foxhole runs, the user is signed in, and Custos is not paused. The stream gives the events of the service, for example a change of a stockpile. Custos shows each event in the overlay.
- Custos keeps the position of the stream in memory. When it connects again, the service sends the events that Custos did not get. After a restart of Custos, the stream starts from now.
- Custos gets a new access token before the old one expires. A network error does not sign the user out.
- When Custos starts, it asks GitHub for a newer stable release of Custos. If there is one, Custos shows a message, and the tray menu gets an item that opens the page of the release. The request sends no data of the user, only the version of Custos in the `User-Agent` header. Set `check_for_updates = false` to stop the request.
- If the service has a query, the user pushes a key and types a question in plain language at the prompt of the overlay. The overlay shows the progress and the answer. Before the service changes data, the user must accept the change.

## Requirements

- Linux with a desktop that shows tray icons through StatusNotifierItem. KDE Plasma does. GNOME needs an extension, for example AppIndicator and KStatusNotifierItem Support.
- A Secret Service for the tokens, for example GNOME Keyring or KWallet.
- Foxhole in Steam with Proton.
- For the overlay: a Wayland desktop with the layer-shell protocol, for example KDE Plasma 6 or Sway, or GNOME through XWayland.
- For the key of the query: a desktop with the `GlobalShortcuts` portal, for example KDE Plasma 6 or GNOME 48 or later. Sway does not have it. Without it, use **Ask a question** in the tray menu.

On Windows:

- Windows 10 or 11, with the WebView2 runtime. Windows 11 holds it.
- Foxhole in Steam.
- For the overlay: Foxhole in the mode "Windowed Fullscreen" or in a windowed mode.

The Windows version is experimental. CI builds and tests it, but nobody tested it with the game. The Windows installer is not signed (see [Install](#install)). The Tauri documentation says that desktop notifications on Windows work only for an installed application. Thus a build from the source can show no notifications.

## Install

Each [release](https://github.com/atlashq-gg/custos/releases/latest) has the AppImage, the installer script `install.sh`, and the Windows installer. CI attests each file. To make sure that the CI of this repository built a file, run `gh attestation verify <file> --repo atlashq-gg/custos`. The command needs a GitHub login.

### Linux

1. Download `install.sh` from the release.
2. Run `sh install.sh`. The script downloads the AppImage of the same release, and makes sure that its SHA-256 digest is correct. It installs the AppImage as `~/.local/bin/custos`, and adds Custos to the launcher. It needs no root rights.
3. Start Custos from the launcher. At the first start, Custos writes the configuration file `~/.config/custos/config.toml` with the default values and the paths of the user.
4. Use **Sign in** in the tray menu.

To update Custos, run the `install.sh` of the new release. If Custos runs, quit it and start it again. To remove Custos, run `sh install.sh --uninstall`. The configuration and the tokens stay. To install an AppImage that you downloaded, run `sh install.sh <AppImage>`.

The AppImage also runs without the script: make it executable with `chmod +x`, and start it. Custos then has no launcher entry.

### Windows

1. Download `Custos_<version>_x64-setup.exe` from the release.
2. Start the installer. It is not signed, so Windows shows "Windows protected your PC". Select **More info**, then **Run anyway**. If Smart App Control is on, Windows blocks the installer.
3. The installer installs Custos for the current user, with no administrator rights. If the computer has no WebView2 runtime, the installer downloads it.
4. Start Custos from the Start menu. At the first start, Custos writes the configuration file `%APPDATA%\custos\config.toml` with the default values and the paths of the user.
5. Use **Sign in** in the tray menu.

To update Custos, quit it, and start the installer of the new release. The installer finds the installed Custos: select **Uninstall before installing**. To remove Custos, select **Uninstall** for Custos in the list of installed apps of the Windows settings. The configuration, the message log, and the tokens stay.

## Configuration

The file is `~/.config/custos/config.toml` on Linux, and `%APPDATA%\custos\config.toml` on Windows. Custos applies each change of the file at once, without a restart. If the file is not valid, Custos shows the error and keeps the last valid configuration. A new `service_url` starts the engine again, because the tokens belong to the service. Each key is optional. On Linux:

```toml
# The URL of the service. Custos gets all other settings from its discovery document.
# Default: "https://optio.atlashq.gg".
service_url = "https://optio.atlashq.gg"

# The shortest time between two uploads, in seconds. Default: 300.
upload_interval_seconds = 300

# The time with no change of the map data file before an upload, in seconds. Default: 10.
upload_delay_seconds = 10

# The time after the start of Foxhole when Custos ignores the changes of the map data file, in
# seconds. Default: 60.
upload_start_delay_seconds = 60

# Quit Custos when Foxhole stops. Custos quits only after it saw Foxhole run. Default: false.
quit_with_game = false

# Ask GitHub for a newer stable release of Custos when Custos starts. Default: true.
check_for_updates = true

# Optional. The folder that holds the save files of Foxhole.
# save_dir = "/home/user/.local/share/Steam/steamapps/compatdata/505460/pfx/drive_c/users/steamuser/AppData/Local/Foxhole/Saved/SaveGames"

# Optional. The Steam folder.
# steam_root = "/home/user/.local/share/Steam"

# Optional. The overlay above the game.
[overlay]
# Default: true. With false, Custos shows desktop notifications.
enabled = true
# The corner of the screen: "top-left", "top-right", "bottom-left", or "bottom-right". Default: "top-left".
anchor = "top-left"
# The distance from the top or bottom edge, in percent of the monitor height, from 0 to 90. Default: 28.
offset = 28
# The distance from the left or right edge, in percent of the monitor width, from 0 to 85. Default: 0.
horizontal_offset = 0
# The side to which the lines justify: "left" or "right". The anchor sets only the corner. Default: "left".
align = "left"
# The most messages that the overlay shows, from 1 to 30. Default: 6.
messages = 6
# The most lines on the screen that the overlay shows, from 1 to 30. Default: 20.
lines = 20
# The colors of the text, as "#rrggbb": the messages, the errors, and the lines of the input (the
# prompt of a question, and the key). The glow has the color of its text.
# Defaults: "#00ff41" (green), "#ff4141" (red), and "#ffb000" (amber).
text_color = "#00ff41"
error_color = "#ff4141"
input_color = "#ffb000"
# The monitor: "game" (the monitor of Foxhole, on Linux only), "primary", or a number from 1, from
# left to right, then from top to bottom. Default: "game" on Linux, "primary" on Windows.
monitor = "game"
# The time with nothing to show after which the overlay hides, in seconds, from 0 to 3600. 0 keeps
# the overlay visible. Default: 0.
hide_after_seconds = 0
# The key that switches the overlay off and on, until the next change of this file. It needs Ctrl,
# Alt, or Super, and it must not be the key of [query]. Default: "Ctrl+Alt+O".
toggle_key = "Ctrl+Alt+O"

# Optional. The filter of the messages of the service (see Filter).
[filter]
# "blocklist" or "allowlist". Default: "blocklist".
mode = "blocklist"
# The messages that do not show in the mode "blocklist". Default: [] (all messages show).
blocklist = ["stockpile.changed"]
# The only messages that show in the mode "allowlist". Default: [].
allowlist = ["stockpile.low", "reminder"]

# Optional. The query, if the service has one.
[query]
# The key that starts a question at the prompt of the overlay. It needs Ctrl, Alt, or Super. Default: "Ctrl+Alt+K".
key = "Ctrl+Alt+K"
# The time that the answer stays in the overlay, in seconds, from 1 to 3600. Default: 180.
answer_seconds = 180
# Show the key and /help in the overlay, in input_color. Default: true.
hint = true
# The keys that scroll the lines while you type: PageUp, PageDown, ArrowUp, ArrowDown, Home, End,
# or F1 to F12. They must be different. Defaults: "PageUp" and "PageDown".
scroll_up = "PageUp"
scroll_down = "PageDown"

# Optional. The log of the application (see Application log).
[log]
# Optional. The file. Custos reads this key only when it starts. Default: custos.log in the local data folder.
# file = "/home/user/.local/share/custos/custos.log"
# The level: "error", "warn", "info", "debug", "trace", or a filter such as "info,custos=debug".
# RUST_LOG replaces it. Default: "info".
level = "info"
```

The file that Custos writes at the first start has each value in a comment. Its example paths are the paths of the user: on Linux below `$HOME`, and on Windows below `%LOCALAPPDATA%`. On Windows, the file has no `steam_root`, and the default `save_dir` is `%LOCALAPPDATA%\Foxhole\Saved\SaveGames`. Write a Windows path in single quotes, so that TOML reads the backslashes as text:

```toml
save_dir = 'D:\Games\Foxhole\SaveGames'
```

The service URL must use HTTPS. Custos accepts HTTP only for `localhost`.

On Linux without `save_dir`, Custos searches `steam_root`, or else these Steam folders, and each library in their `libraryfolders.vdf`:

- `~/.steam/steam`
- `~/.local/share/Steam`
- `~/.var/app/com.valvesoftware.Steam/.local/share/Steam` (Flatpak)

In each library, the save folder is `steamapps/compatdata/505460/pfx/drive_c/users/steamuser/AppData/Local/Foxhole/Saved/SaveGames`. Custos reads `UserData.sav` in that folder to find the name of the map data file.

## Tray menu

| Item | Function |
|---|---|
| Custos and the version | The version of Custos, for example `Custos 0.4.0`. You cannot select it. |
| **Get Custos** and the version | Opens the page of a newer stable release in the browser, for example `Get Custos 0.6.0`. The item is in the menu only when Custos found a newer release at its start. |
| The state | The state of Custos, for example `Idle: Foxhole is not running`. You cannot select it. |
| **Pause**, **Resume** | Stops the uploads and the stream, and starts them again. |
| **Sign in**, **Sign out** | See [Login](#login). |
| **Ask a question** | Starts a question at the prompt of the overlay ([Query](#query)). Only while the overlay is open. |
| **Show the overlay** | Switches the overlay off and on, as `toggle_key` in `[overlay]` does. The check mark shows the current state. |
| **Open the documentation** | Opens the page of the service for players in the browser: `service_documentation` of the discovery document. The item is in the menu only when the service has this page. |
| **Open configuration** | Opens the configuration file. |
| **Quit** | Stops Custos. |

## Login

**Sign in** opens the login page of the service in the browser. After the login, the browser opens `custos://oauth2callback`, and the desktop gives the link to Custos. The browser can ask before it opens Custos. If the discovery document of the service has a `redirect_uri`, the browser first shows that page of the service. The page tells you that Custos completes the login and that you can close the page, and it opens `custos://oauth2callback`. Custos then shows `Signed in`.

Custos keeps the tokens in the Secret Service on Linux, and in the Credential Manager on Windows. It keeps one entry for each service URL. **Sign out** deletes them. An entry holds at most 2,560 bytes. If the tokens are larger, Custos keeps only the refresh token, and gets a new access token before the next upload.

## Overlay

While Foxhole runs, Custos shows its messages as lines in a corner of the monitor that shows the game. The newest line is at the bottom. A line wraps when it is wider than 15 % of the monitor width. In the top left corner, the default `offset` of 28 % puts the lines below the notifications of the game. The distance from the side of the monitor is 8 pixels, plus `horizontal_offset` in percent of the monitor width. The lines justify to the side of `align`, also the lines of a message that wraps. The overlay looks like an old terminal: green text with a glow, and no background. A dark shadow keeps the text readable on a light scene. Each new line types out after the line above it, as on a ticker tape. While no line types, a prompt shows at the bottom, and its cursor fades in and out. An error line is red. The lines of the input are amber. Set other colors with `text_color`, `error_color`, and `input_color` in `[overlay]`. The font is the first of these that the computer has: JetBrains Mono, Cascadia Mono, Fira Code, Source Code Pro, Hack, and Noto Sans Mono. Without them, it is the default monospace font, for example Consolas on Windows 10.

A message can have more than one line. A line break in the text starts a new line, and each other control character shows as a space. The first line of a message has the prompt. Each next line starts with two spaces, under the text of the first line. The lines of a message type one after the other.

The overlay shows at most `messages` messages and `lines` lines of text, from `[overlay]` in the configuration. The stricter limit applies. A line that wraps counts as more lines, so the overlay is never higher than `lines` lines on the screen. The question and its answer use at most half of `lines`, and the messages use the rest. Each new line pushes the older lines up. A line above the limits is hidden, but it stays. When a newer message goes, a hidden line that is still in its lifetime comes back. A message goes after 20 seconds. An error message, a reminder of the service (kind `reminder`), and an alert of the service (kind `alert`), go after 60 seconds. A new message with the reference of a kept message replaces it in place: the new text types again, and its 20 seconds start again. A message of the service with a reference and no text removes the message with that reference. A completed login removes the line that asks for the login. An accepted upload removes the error lines of the upload and of the service. When the game starts, the overlay shows the problems that are still current. Examples are a service that is not available, and a necessary sign-in. Such an error can show as a desktop notification before.

`monitor` in `[overlay]` sets the monitor of the overlay. With `"game"`, the default on Linux, Custos finds the monitor of the game through the window list of XWayland. If it cannot find the game window, the desktop selects the monitor. Custos cannot find the game window on Windows, so there `"game"` is the primary monitor, and `"primary"` is the default. A number selects a monitor in the order from left to right, then from top to bottom: `1` is the monitor at the left. If the number is larger than the number of monitors, the overlay shows on the primary monitor. On Linux on Wayland, the desktop does not always name a primary monitor. Then `"primary"` is the first monitor of the desktop.

With `hide_after_seconds` in `[overlay]` larger than 0, the overlay hides when it has nothing to show for that time. It has nothing to show when no message shows, no question shows, and you do not type. The prompt and the line with the key do not count. A new message, a change of a message, a change of the question, and the key of a question show the overlay again. While the overlay hides, the messages do not go to desktop notifications.

`toggle_key` in `[overlay]`, `Ctrl+Alt+O` by default, and **Show the overlay** in the tray menu switch the overlay off and on. While the overlay is off, Custos shows desktop notifications, as with `enabled = false`. The switch does not change the configuration file. The next change of the file ends the switch, and `enabled` of the file applies again.

The overlay takes no pointer input, and no keyboard input except while the user types a question ([Query](#query)). Thus the game keeps them. When Foxhole stops, the overlay closes, and Custos shows desktop notifications.

The overlay needs the layer-shell protocol of Wayland. GNOME does not have it. Thus on GNOME on Wayland, Custos starts again with the X11 backend of GTK (`GDK_BACKEND=x11`). The overlay is then an X11 window of XWayland above the other windows. Custos does this only with `enabled = true` in `[overlay]`, and only when `GDK_BACKEND` is not set. Custos decides this when it starts. Thus on GNOME, a change of `enabled` from `false` to `true` needs a restart of Custos. For the same cause, the switch of `toggle_key` cannot open the overlay on GNOME when Custos started with `enabled = false`. The tray, the notifications, and the login link then also use X11. On another desktop without the layer-shell protocol, Custos writes `cannot open the overlay` to the log and shows desktop notifications.

On Windows, the overlay is a transparent webview window above the other windows, with the page in `crates/custos-app/dist/overlay.html`. In Foxhole, select the mode "Windowed Fullscreen" or a windowed mode. A window cannot show above a game in exclusive fullscreen. Nobody tested the overlay on Windows with the game.

## Query

If the discovery document of the service lists the feature `query` in `features_supported`, the user can ask the service a question in plain language ([spec/06-query.md](../spec/06-query.md)). The service answers on its stream. Thus the query needs the stream: Custos shows the answer only while Foxhole runs, the user is signed in, and Custos is not paused.

With each question, Custos sends the time zone of the computer as an IANA name, for example `Europe/Oslo`, and its locale as a BCP 47 tag, for example `nb-NO`. The service uses them for times in the answer and for reminders. On Linux, the time zone comes from `/etc/localtime`, and the locale from the first of `LANGUAGE`, `LC_ALL`, `LC_MESSAGES`, and `LANG` that is set. On Windows, the time zone comes from the time zone setting of Windows, and the locale from the display language of the user. If Custos cannot find a value, or the locale is `C` or `POSIX`, it does not send that value, and the service uses UTC.

The overlay shows the key in amber, for example `> [Ctrl+Alt+K] for input. See /help.`, while the service has a query. When the service refuses a question with `403`, because the user may not ask, the line goes until the next sign-in. On Linux, it shows the key that the desktop bound. Set `hint = false` in `[query]` to remove the line.

1. Push the key, `Ctrl+Alt+K` by default. The overlay takes the keyboard, and you type at its prompt. While you type, the overlay holds the new messages, so that no line moves. It shows the last messages and questions with their answers (see [History](#history)), and the help after `/help`.
2. Type the question, and push Enter. The game gets the keyboard back, and the held messages show.
3. Read the progress and the answer in the overlay.

While you type:

| Input | Result |
|---|---|
| Enter | Sends the question. A new question replaces the open question. |
| `/new <question>` | Sends the question with no context from the earlier questions. |
| `/stop` | Stops the open question. |
| Backspace | Removes the last character. |
| `Y`, with an empty line | Accepts the change that the service asks about. |
| `N`, with an empty line | Refuses the change. |
| `/help` | Shows the commands. |
| PageUp | Shows the older lines, one page up. Set the key with `scroll_up` in `[query]`. |
| PageDown | Shows the newer lines, one page down. Set the key with `scroll_down` in `[query]`. |
| Escape | Cancels. The game gets the keyboard back. |

The input also stops in these conditions:

- Another window takes the keyboard. Examples are Alt+Tab, a mouse click that goes through the overlay to the game, and a push-to-talk key of Discord. The window that took the keyboard keeps it.
- You push no key for 60 seconds. The game gets the keyboard back.

In these conditions, Custos keeps the typed text. The next push of the key opens the prompt with it. Enter and Escape remove the text. While the prompt is open, the key takes the keyboard for the overlay again.

While you type, the area of the query shows the last messages and questions with their full answers, and the amber line `> Awaiting input...`. PageUp and PageDown scroll them ([History](#history)). The cursor at the prompt does not fade.

The overlay shows the question and its state in its own area, at the edge of the anchor. The lines of the events do not move it. The states are:

- `Sent`: Custos sent the question, and waits for the response.
- `Working`: the service works on the question. The line names the current step.
- A question of the service with `[Y/N]` and the remaining time, for example `Set Label? "Main Depot" [Y/N] (42 s)`. Push the key, then `Y` or `N`. With no decision, the question expires.
- `Applying the change`: the service changes the data. The user cannot stop it.
- The answer, or the cause of the end. An end with an error is red.

Each state has a deadline. If the service sends nothing before it, the overlay shows `No contact with the service`.

The answer stays in the overlay until the next question, for `answer_seconds` at most. The question and the answer use at most half of `lines`. A longer answer is cut, and its last line tells the user that the key shows more. While the user types, the last answer can use all of `lines`, less the typed line. Without the overlay, a question of the service and the end of a query show as desktop notifications.

When Custos starts on Linux, it asks the desktop for two keys through the `GlobalShortcuts` portal: the key of the question, and `toggle_key` of `[overlay]`. The desktop can ask the user to confirm the keys. The portal knows Custos by its launcher entry `gg.atlashq.custos.desktop`, which `install.sh` installs. Without the entry, for example with a development build, the key does nothing, and the log shows `cannot register the application ID with the portal`. The desktop keeps the keys, so a later change of `key` or `toggle_key` has no effect: change the key in the settings of the desktop. On KDE Plasma, it is in **System Settings**, **Keyboard**, **Shortcuts**. On Windows, Custos uses `key` and `toggle_key` as hot keys of Windows, and applies a change at once. If another application has the key, Custos writes a warning to the log.

The query needs the overlay. With `enabled = false` in `[overlay]`, or while Foxhole does not run, the key does nothing, and **Ask a question** in the tray menu is not available. On KDE Plasma and Sway, the overlay takes the keyboard with the mode Exclusive of the layer-shell protocol. This mode can make the game leave fullscreen while you type. On GNOME, the X11 window of the overlay takes the focus. Nobody tested the input with the game yet.

## Notifications

Custos shows these messages in the overlay while it is open, and as desktop notifications at other times.

| Notification | Meaning |
|---|---|
| Uploaded 120kB | The service accepted the file. The text shows its size in kilobytes (1,000 bytes). |
| Signed in | The login is complete. |
| Sign in to send stockpile data | Custos has no valid token. Use **Sign in**. |
| The service at … is not available | Custos cannot reach the service URL, or the service gave an error. The text gives the cause, for example `Connection refused`. Custos tries again each minute. When the service is available again, the message goes. |
| An error from the service | The service refused the file, or it failed. |
| An event of the service | A message on the stream of the service, for example a change of a stockpile. The title is the name of the service. A message of the kind `error` shows as an error. |
| The events of … are not available | Custos cannot open the stream two times in a row. The text gives the cause. Custos tries again after a wait of 1 second, doubled after each failure, to 60 seconds at most. When the stream opens, the message goes. |
| … sends no events to this user | The service refused the stream for this user. Custos tries again after the next sign-in. |
| A question or an answer | A question of the service that waits for a decision, or the end of a query. Only while the overlay is not open. The title is the question of the user. |

Custos shows the same error at most one time in 15 minutes.

## Filter

The `[filter]` table sets which messages of the service show, in the overlay and as desktop notifications. An entry of a list is the type of an event, for example `stockpile.changed`, or the kind of a message: `event`, `notice`, `reminder`, or `alert`. With `mode = "blocklist"`, all messages show, except the messages that `blocklist` names. With `mode = "allowlist"`, only the messages that `allowlist` names show. The default is the mode `blocklist` with an empty list, so all messages show.

Errors and the messages of a question always show. The filter does not apply to the messages of Custos, for example `Uploaded 120kB`. A hidden message still goes to the [message log](#message-log). A change of the filter applies at once.

The file that Custos writes at the first start has the known types in a comment of `allowlist`. The service sends the type in the member `type` of a message ([spec/05-stream.md](../spec/05-stream.md#message)). A message with no type matches only the entries with its kind.

## History

The overlay keeps the last `messages` entries (`[overlay]`, default 6): the messages that it showed, and the questions that closed, each with its full answer. An entry stays after its lifetime, and also after the service or Custos removed it. A new message with the reference of a kept message replaces it in place. While you type a question, the overlay shows these entries in place of the current lines, the oldest first, then the question that is still open, the help after `/help`, and the line `Awaiting input...`. The lines do not type.

When the lines do not fit in `lines`, the newest lines show. PageUp shows the older lines, one page up, and PageDown shows the newer lines. One line of the last page stays, so that you keep your place. The first line, `[PageUp] shows older lines`, tells you that older lines are hidden, and the line `[PageDown] shows newer lines` above `Awaiting input...` tells you that newer lines are hidden. `/help` goes back to the bottom. The error of the typed line and `Awaiting input...` always show. With a small `lines`, for example 3, the lines above `Awaiting input...` have room for less than three lines. Then no marker shows, and PageUp and PageDown scroll by one line.

The history is in memory. It goes when the overlay closes, for example when Foxhole stops.

## Message log

Custos writes each message of the stream to a log file, also the messages of a question and its answer. The file is `~/.local/share/custos/messages.jsonl` on Linux, and `%LOCALAPPDATA%\custos\messages.jsonl` on Windows. Each line is one JSON object: `time` (when Custos got the message, in UTC as RFC 3339), and the members of the message (`kind`, `reference`, `text`, `source`, `type`, and for a question `state`, `deadline`, and `cause`). A member that the message does not have is not in the line. For example:

```json
{"time":"2026-12-01T12:00:00.123Z","kind":"event","reference":"stockpile:5f0c","text":"Fort Barley Seaport: 4 items changed.","source":"custos"}
```

When the file becomes larger than 5 MiB, it becomes `messages.1.jsonl`, in place of the older file, and a new file starts. Thus the log uses at most 10 MiB. The log stays on the computer. Custos sends it to no service. If Custos cannot write the file, it writes a warning to its own log and continues.

## Application log

Custos writes its own log to the standard output and to a file. A release build on Windows has no console, so there the file is the only log. The file is `file` in `[log]`, by default `~/.local/share/custos/custos.log` on Linux, and `%LOCALAPPDATA%\custos\custos.log` on Windows. As the message log, the file becomes `custos.1.log` at 5 MiB, and a new file starts.

`level` in `[log]` sets which lines go to the log, in the syntax of the environment variable `RUST_LOG`, for example `"debug"` or `"info,custos=debug"`. Custos applies a new `level` at once. A new `file` applies at the next start. When `RUST_LOG` is set, it replaces `level` for both outputs.

## Build

Requirements: Rust 1.95 or later, and the system packages for your distribution.

Ubuntu or Debian:

```sh
sudo apt install libwebkit2gtk-4.1-dev libayatana-appindicator3-dev librsvg2-dev libssl-dev libxdo-dev libgtk-layer-shell-dev build-essential
```

Fedora:

```sh
sudo dnf install webkit2gtk4.1-devel libappindicator-gtk3-devel librsvg2-devel openssl-devel libxdo-devel gtk-layer-shell-devel
sudo dnf group install c-development
```

Windows: the Visual Studio Build Tools with the workload "Desktop development with C++". This gives the MSVC toolchain, which is the default of `rustup` on Windows. The build links the Visual C++ runtime statically (`build.windows.staticVCRuntime` in `tauri.conf.json`), so the user does not need the Visual C++ Redistributable.

Then install the Tauri command line tool:

```sh
cargo install tauri-cli --version "^2" --locked
```

```sh
cargo test -p custos-core                  # The engine. Needs no GUI libraries.
cargo run -p custos-app                    # The tray application.
cargo tauri build --bundles appimage       # Linux. Run in crates/custos-app.
cargo tauri build --bundles nsis           # Windows. Run in crates/custos-app.
```

Set `RUST_LOG=debug` for more log output.

## Development

Run Custos against a local service. [Optio](../optio/README.md) is the service of Custos. The AppHost of the full system starts Optio, the server, the login, and the event broker ([deploy/system/README.md](../deploy/system/README.md)).

1. Install the packages in [Build](#build). The local service also needs the .NET SDK 10 and Docker.
2. Start the service from the root folder of the repository: `dotnet run --project deploy/system/Custos.AppHost`. For the stream, set the parameters `discord-token`, `optio-discord-token`, and `discord-user-id` in the user secrets of the AppHost. It starts these resources:

   | Resource | URL |
   |---|---|
   | Optio, the service of Custos | `http://localhost:5090` |
   | Server | `http://localhost:5080` |
   | Keycloak | `http://localhost:8180` |
   | Aspire dashboard | `http://localhost:15180` |

   For the query, also set the parameter `claude-api-key` to a key of the Claude API. Without it, the service has no query.

3. Set the service URL in `~/.config/custos/config.toml`: `service_url = "http://localhost:5090"`. Custos accepts HTTP only for `localhost`.
4. Start Custos from the `custos/` folder: `RUST_LOG=debug cargo run -p custos-app`.
5. Use **Sign in** in the tray menu. The user is `dev` and the password is `dev`. Keycloak shows a consent page at the first login.

Notes:

- A development build has no installed desktop file. At startup, Custos registers the `custos://` scheme itself. If the browser does not return to Custos after the login, search the log for `cannot register the custos:// scheme`.
- Custos sends data and opens the stream only while Foxhole runs. Without the game, set `save_dir` in the configuration file to a test folder.
- A guild with no read roles in its settings gives events only to its administrators. To get events as a plain member, give the guild a read role, for example `@everyone`.
- The service imports the Keycloak realm at each start. A change in the Keycloak console lasts for one run.

## Layout

| Folder | Content |
|---|---|
| [crates/custos-core](crates/custos-core) | The engine: configuration, discovery, login, save-file location, process detection, upload, the interval rule, the stream of the service, the query, the key of the query, and the lines of the overlay. |
| [crates/custos-app](crates/custos-app) | The Tauri tray application: menu, overlay window, the input of a question, notifications, and the deep link. |
| [packaging](packaging) | The installer script for Linux, and its test. |
