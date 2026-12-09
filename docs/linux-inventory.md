# KiteOS Phone: full feature inventory for a Windows port (read-only; nothing modified)

Package `kite-phone` 1.2.3 (optional, not on the ISO). Repo root: `the kite-os repository (github.com/iwankurnia/kite-os)`.

## Orientation

All paths below are relative to the repo root.

- `P/` = `packages/kite-phone/usr/lib/kite/phone/`.
- `K/` = `P/kitephone/`.
- `SHELL/` = `packages/kite-shell/usr/lib/kite/shell/kiteshell/`.
- `COMP/` = `compositor/kite-wayfire/`.
- Python files: `agent.py`, `sessions.py`, `companion.py`, `extras.py`, `library.py`, `pages.py`, `status.py`, `registry.py`, `pairing.py`, `adb.py` (all in `K/`).
- GTK app: `P/kite-phone`. Launch window: `P/kite-phone-splash`. Agent entry: `P/kite-phoned`.
- CLI: `packages/kite-phone/usr/bin/phonectl`.
- **There is no `kite-phone-tools` script in the package.** It existed in 1.0.0 and was removed in 1.1.0. Tools are now fetched at build time by `scripts/fetch-phone-tools.sh`, pinned in `scripts/phone-tools.conf`.
- **`pkexec` is listed in the deb Depends, but no polkit action or `pkexec` call exists anywhere in the package.**
- The pinned tools are scrcpy 5.0.1 (Linux x86_64 release, SHA-256 pinned). It bundles adb 37 (Google platform-tools r37.0.1), `scrcpy-server` and licences.
- The companion APK is `kite-phone-companion-1.0.31.apk` from github.com/iwankurnia/kite-phone-companion (SHA-256 pinned). `companion.MIN_VERSION = 31`.
- The APK is installed to `/usr/lib/kite/phone/tools/kite-phone-companion.apk`. Override with env `KITE_PHONE_COMPANION`.

**Architecture.** One agent, `kite-phoned`, owns all state and talks to the phones. It is a Python and Gio main loop owning `org.kiteos.Phone1` on the session bus. The GTK Phone app, `phonectl`, the shell's quick settings and the taskbar are thin clients.

Sessions are `scrcpy` child processes. Everything on the phone goes through `adb` plus a small Android companion app.

---

## 1. User-visible features, with file:function

### 1.1 Install and removal
- **Install and remove from App Centre**: `packages/kite-storage/usr/bin/kite-app-centre` has `KITE_EXTRAS` ("KiteOS extras" section) and `extra_installed()`. It runs `kite-update --add|--remove kite-phone` (`packages/kite-system/usr/bin/kite-update`, `EXTRAS=("kite-phone",)`, function `extra()`).
  - Add: downloads the `.deb` from the installed release (checked like every update).
  - Remove: `apt-get purge`.
  - Afterwards `kite-update` keeps it current.
- **After install or update**: `DEBIAN/postinst` runs `systemctl --user --machine=$user@.host try-restart kite-phoned.service` for every logged-in user (via `loginctl list-users`).
- **Before removal**: `DEBIAN/prerm` stops `kite-phoned.service` for every user. Pairing data in `~/.local/state/kite/phone` is kept.
- **On purge**: `DEBIAN/postrm` deletes `/opt/kite-phone` and `/var/cache/kite/scrcpy-linux-*.tar.gz*` (legacy 1.0.0 downloads).
- **If the tools are missing**: `kite-phone:build_tools` shows "The phone tools are missing" and tells the user to run `sudo apt install --reinstall kite-phone`. `agent.state()["installed"]` comes from `adb.installed()`.

### 1.2 Pairing and connecting
- **QR pairing**: Phone app "Pair a phone" (`kite-phone:build_pair`, `start_pairing`, `QRCode` drawing area, `qr_matrix` using python3-qrcode).
  - Agent side: `agent.m_StartPairing` → `pair_worker` → `pairing.make_name/make_password/qr_payload`.
  - Name is `kiteos-` plus 8 chars. Password is 12 letters and digits. Payload is `WIFI:T:ADB;S:<name>;P:<pw>;;`.
  - The agent polls `adb mdns services` once a second for up to 120 s (`pairing.TIMEOUT`) for `_adb-tls-pairing._tcp` with that name.
  - It then runs `adb pair ip:port <pw>`, then `connect_after_pair` (up to 30 s) looks for `_adb-tls-connect._tcp` and runs `adb connect`.
  - Status words: "Waiting for the phone to scan the code...", "Pairing...", "Paired. Connecting...", "Paired." Failure messages are in `pair_fail`. Cancel is `m_CancelPairing`.
  - CLI: `phonectl pair` prints an ASCII QR and polls GetState.
  - The QR is drawn black on white even in dark mode.
- **Pairing code and manual address**: expander "Use a code or an address instead" in the pair page. "Pair with code" calls `PairWithCode(addr, 6 digits)` → `code_worker`. "Connect" calls `ConnectAddress` → `adb connect`.
  - Validation: `adb.valid_address` (IPv4:port), six digits.
  - Also in Phone settings: "Connect by address" row.
  - CLI: `phonectl pair-code ADDR CODE`, `phonectl connect ADDR`.
- **Security warning banner** on the pair page: "Pairing lets this computer control the phone fully...". A page of Developer options steps is also shown.
- **USB cable**: tap Allow on the phone. A new device in state `device` gets identified (`agent.identify_worker`). `ro.serialno` gives the phone id (`registry.phone_id_for`).
- **Other-device warnings** (`agent.on_devices` fills `self.unknown`, shown as banners by `kite-phone:show_other` using `OTHER_WORDS`): `unauthorized` ("Allow USB debugging on its screen"), `no-permissions`, `second-phone`.
- **Auto reconnect over Wi-Fi** (`agent.watch_away`, `on_away_check`, `away_worker`):
  - First look 3 s after the phone goes away, then every 15 s (60 s in Battery saver).
  - It uses the mDNS name `adb-<serial>-<tag>._adb-tls-connect._tcp` (`pairing.away_targets`/`announced`). If that fails, it connects to the last saved ip:port (`registry.set_address`).
  - Only the phone in use is looked for, and only if it was connected over Wi-Fi before.
- **Reconnect button / `phonectl reconnect`**: `m_Reconnect` → `away_worker(only=)`. After 2 s it says "... could not be reached..." if the phone is still away. The button reads "Turn on" if the link is off, "Reconnecting...", and refreshes after 8 s.
- **Connection choice** (`agent.on_devices` ranking): a working connection beats an offline one, and USB beats Wi-Fi unless setting `prefer_cable` is off. Settings row: "Use the cable when it is plugged in".
- **Switch to Wi-Fi from the cable**: `m_SwitchToWifi`. It runs `ip -f inet addr show wlan0` on the phone, then `adb tcpip 5555`, then `adb connect ip:5555` (up to 5 tries, 1.5 s apart). It then sets `prefer_cable` to false and says "Now connected by Wi-Fi: you can unplug the cable." Settings row "Carry on over Wi-Fi" shows only on a cable.
- **Disconnect**: `m_Disconnect`. It closes the phone's windows, tells the companion DISCONNECTED, and runs `adb disconnect` (Wi-Fi only). Shown as a settings button for Wi-Fi.
- **Forget**: `m_Forget`.
  - It closes the windows, unlinks, disconnects and calls `registry.forget`.
  - That removes `<state>/<id>/apps.json`, the icon folder, the wallpaper and all `phone.<id>.*.desktop`.
  - Message: "Forgotten. To take this computer's access away on the phone too: Developer options > Wireless debugging > Paired devices, and Revoke USB debugging authorisations."
  - UI: confirm dialog in `kite-phone:forget`. `phonectl forget`.
- **Several phones, one at a time**:
  - `m_SetActivePhone`, `use_phone`, `let_go`. The old phone's windows, sound, notifications and clipboard end and a Wi-Fi link is dropped.
  - UI: "Switch phone" / "Add a phone" button with a radio menu (`kite-phone:on_switch_phone`, `add_phone`), settings "Phones" card (Use, Forget, Add a phone).
  - A newly paired phone becomes active if it is the first or was paired deliberately. A phone that allows USB while another is active is only remembered ("... is paired too. Choose it...", with a desktop notification).
  - Setting `active` stores the phone id.
- **Phone link on/off** (setting `link`; Quick Settings tile "Phone"): `agent.link_switched`.
  - Off: closes all windows, unlinks, stops sound, notifications and clipboard, kills `adb track-devices`, empties `live`, removes launchers, runs `adb kill-server`. The agent then idles out.
  - On: starts tracking and an immediate away look. `want_link()` turns it back on when the user pairs or connects.
  - `LaunchApp` with the link off fails with "The phone link is off. Switch Phone on in Quick settings first."

### 1.3 Phone app (GTK window "Phone", app id `org.kiteos.Phone`, `P/kite-phone`)
Layout is like Windows Phone Link: a left column for the phone, with the content on the right.

- **Phone art** (`PhoneArt`): a drawn phone frame showing the phone's wallpaper when connected (accent gradient before it is read, dark when away). A click opens the phone's own screen (`MirrorScreen`).
- **Left column**:
  - Name and "Android N".
  - State line: "Connected by Wi-Fi|cable", "Reading its apps...", plus " · N ms · N fps".
  - Status pill: Wi-Fi icon (bars via RSSI), mobile icon (only when a mobile network is registered), battery icon and %, all with tooltips.
  - Ring / Vibrate / Mute toggle pill (`on_ring`, `SetRinger`). It follows the phone's actual mode.
  - "What is playing" card: app icon, title, artist · album, previous / play-pause / next (`MediaKey`).
  - "Open on this computer" list of open sessions, each with a Close button (`CloseApp`).
  - "Reconnect" button.
  - "Phone settings" button.
- **Right side, tabs Apps / Photos / Files / Manage** (pill group in the title bar):
  - **Apps**: sticky "Apps" title, search box, refresh button (`RefreshApps`, with a spinning icon while reading), and a grid of 48 px icon tiles with labels. A tile click calls `LaunchApp`. Tiles are hidden while the phone is away, with an empty-state message.
  - **Photos** (`pages.PhotosPage`): 132 px thumbnail grid, newest first, 120 per page with infinite scroll, a video badge with duration, and a rescan button.
    - Multi-select. Double-click opens the file (copied to cache, then `Gio.AppInfo.launch_default_for_uri`).
    - "Save to Pictures" copies to `~/Pictures/Phone`.
    - Right-click gives Open, Save to Pictures, Delete (a confirm dialog).
    - Drag out to Files: pulls into cache on drag start and gives `text/uri-list`.
    - Drop files, or "Send to phone...", pushes to `/sdcard/Download`.
  - **Files** (`pages.FilesPage`): browses `/sdcard` and `/storage`.
    - Up button, breadcrumb, "Hidden files" switch, "New folder", "Send here...".
    - Click selects, double-click opens, right-click menu: Open, Save to Downloads, Rename, Delete (permanent, `rm -rf`).
    - Drag out copies files or folders. Drop files or folders on the page to upload into the shown folder.
  - **Manage** (`pages.ManagePage`): all apps with version, size, "Off" flag, filter All / System / User (default User), sort Name / Size, and a search box.
    - Per app: Open (if launchable) and a menu of Open, Stop (`am force-stop`), Save APK, Uninstall (only if not a system app, or a system app with updates; a confirm dialog).
    - Drag an app out to save its APK (split APKs become a folder). Drop an APK or folder on the page, or "Install...", to install.
- **Settings page** (`build_settings`, `show_settings`):
  - Connection: name, state, Disconnect, Connect by address, cable preference, Switch to Wi-Fi.
  - "While its apps are open": "Turn off the phone's screen" (`screen_off`, default off) and "Play the phone's sound here" (`sound`, default on).
  - "Shared with this computer": Phone notifications, Share the clipboard, Vibrate while connected (all default on).
  - This phone: "Read the app list again", "Forget this phone".
  - Phones list.
  - Back button goes to the apps page.
- **Banners** (`show_banner`): the newest agent `Message` shows as a closable banner. "... is not connected" auto-clears when the phone returns. Pairing success ("X is paired.").
- **Keep-alive**: `Ping` every 120 s while the window is open, so the agent does not idle out.
- **Status polling**: `GetPhoneStatus` every 15 s only while the Apps page is mapped and visible.
- Handles agent restart (D-Bus errors NoReply, ServiceUnknown, NameHasNoOwner, Disconnected): it retries `GetState` after 2 s silently.
- **Launch splash window** (`P/kite-phone-splash`): a GTK window with the same app id as the future scrcpy window.
  - It shows the app icon (96 px, or the generic phone icon), the name and a spinner. Title bar is drawn like kite-decor's, with a Back button and a 32 px bar.
  - The size comes from `--size=WxH`. It lives at most 20 s on its own (`LONGEST_S`).
  - Agent side: `agent.splash`, `look_for_window`, `end_splash`.
    - It polls every 250 ms via Wayfire IPC `wf.views()` for a second view with the same app-id and a different pid.
    - It then moves the app window to the splash's x,y (`window-rules/configure-view`), focuses it (`window-rules/focus-view`), and SIGTERMs the splash 150 ms later.
    - It gives up after 10 s (`SPLASH_MAX`).

### 1.4 Phone app windows (streaming)
- **Open an app**: `agent.m_LaunchApp` → `start_session` → `splash` + `spawn_measured` → `spawn`.
  - If the app is already open, it is focused (`agent.focus` via Wayfire IPC `window-rules/focus-view`).
  - If the phone is not connected yet, it waits up to 15 s (`LAUNCH_WAIT`) and then notifies "... is not connected. Unlock it and check that it is on the same Wi-Fi, or plug it in."
  - Each launch wakes the phone (`input keyevent KEYCODE_WAKEUP`), checks it has been unlocked since boot, and starts the keep-awake.
- **Locked-after-reboot check** (`check_unlocked`, `sessions.USER_STATE_COMMAND`): if `am get-started-user-state $(am get-current-user)` prints `RUNNING_LOCKED`, the user is told "Unlock X once: after a restart its apps cannot open until it has been unlocked." This is also a desktop notification.
- **Window titles and icons**: window title is the app label. The app id is `phone.<phoneid>.<package>` (`SDL_APP_ID`). A `.desktop` is written before launch so the taskbar and Start show the name and icon (`sessions.write_desktop`, `desktop_entry`).
- **Virtual display per app**: sized from the phone's real screen (`wm size; wm density`, stored in `phones.json` as `screen`). The default is 360x640 dp.
  - Follow mode (default): one dp per screen point, with the phone's dp width and a height limited by the screen's free height (`room` less 90 for the title bar), minimum 320 dp. Uses `--flex-display`, so the app re-lays out on resize.
  - Phone-size mode: the display is exactly the phone's w x h / dpi. Video is scaled by `--max-size` to the window's long side and there is no `--flex-display`. For apps such as TikTok that read the main screen's size.
  - The window size is computed from `wlr-randr --json` (scale and smallest free height) in `sessions.screen/parse_outputs`.
- **Fit switch** (title bar, drawn by kite-decor `button_t::FIT`): runs `phonectl fit phone.<id>.<pkg>`, which calls `m_ToggleFit`. This stores the package in `~/.config/kite/phone-fit` (one package name per line). If the app is open, it is closed and reopened the other way (`s.reopen`).
- **Back button** on the title bar (kite-decor `button_t::BACK`) sends Android Back. Implemented as a synthetic right-click inside the window (scrcpy's right-click is Back) via a virtual pointer in `COMP/src/kite-phone-keys.cpp` `send_back`, after an idle call.
- **Up / Down keys** in a phone window become one wheel notch (`kite-phone-keys.cpp`). This gives next/previous video in TikTok, Reels and Shorts, and scrolling.
  - Only with no Shift, Ctrl, Alt or Super held, and only when a `phone.*` window has focus.
  - Key repeat: first after 400 ms, then every 120 ms.
  - The pointer is warped into the window and back.
  - Reason: Android apps react to wheel events from scrcpy, not arrow keys.
- **Full-screen button** (kite-decor `FULLSCREEN`, left of minimise) calls Wayfire's `fullscreen_request`. F11 returns. A following app re-lays out for the whole screen.
- **Close**: a window close, or CloseApp / `phonectl close`, sends SIGTERM to scrcpy.
  - `on_session_end` then runs `close_on_phone` in a thread: it pauses media if this package is what is playing (`cmd media_session dispatch pause`), then removes the app's tasks from recents (`sessions.close_task_command`: `dumpsys activity recents | sed ... ; am stack remove <task>`). This is skipped if the package is the top-resumed activity on the phone's own screen (unless handed over for DRM).
  - Failure messages come from `sessions.failure_reason(log)` (not connected, unauthorised, needs Android 10 or 11, or the last `ERROR:` line), as a message plus a desktop notification.
- **Failed-start retries** (`on_session_end`, within `QUICK_FAIL` = 8 s):
  1. First retry without `ENCODER_OPTIONS`.
  2. Then retry once with the app force-stopped (`+package` in `--start-app`). This is the "empty home screen" fix. If the codec was H.265, it falls back to H.264 and saves that.
- **Phone's own screen** (`m_MirrorScreen`, Phone app click on the art, Start's "Phone screen", `phonectl screen`):
  - A scrcpy mirror of display 0 with app id `phone.<id>.screen`. No fit switch.
  - It wakes the phone and tells the companion MIRROR on, so the KiteOS lock steps aside. On close it sends MIRROR off.
- **Sound for the whole connection** (`agent.sound_on/off/on_sound_end`): a separate sound-only scrcpy (`--no-video --no-window --no-control`), one per phone, started when the phone connects (if setting `sound` is on).
  - It restarts at once if it dies after 8 s or more, or after 30 s if it dies immediately (Android only allows capture from an unlocked phone).
  - It moves with the connection (cable to Wi-Fi and back).
  - Windows carry `--no-audio`.
- **Protected (DRM) video handling** (`watch_drops`, `to_phone`, `check_on_phone`, `back_here`):
  - While any app window is open, `adb logcat -T 1 -v brief InputDispatcher:W *:S` is read. A line matching `Dropping ... DROP_INPUT` identifies the package (`sessions.DROPPED_RE`).
  - The agent reads `dumpsys input`, finds the app's window on a non-zero display (`sessions.app_windows`), sends MIRROR on, then `input keyevent KEYCODE_WAKEUP; am display move-stack <task> 0`, and notifies "X is showing a protected video, which cannot be shown here: carry on on your phone..."
  - Every 2 s (up to 15 min) it checks whether the window is still `SENSITIVE_FOR_PRIVACY`. If not, it runs `am display move-stack <task> <display>`, sends MIRROR off, says "X is back here." and focuses the window.
- **Stream adaptation** (`sessions.stream_profile/bit_rate/audio_settings/video_buffer`, `agent.measure_link/stream_settings`):
  - Cable: 60 fps, 16M video, 256K audio, no buffer.
  - Wi-Fi, balanced: 30 fps (20 on a poor link, meaning under 20 Mbit/s or 5 % loss). Bit rate is a tenth of the phone's Wi-Fi link speed, clamped to 2–6M (4M unknown), minus 2M if jitter is over 100 ms or loss is 2 % or more. Buffer is the jitter rounded (none under 10 ms, up to 150 ms, 50 ms unmeasured). Audio is 128K, or 64K on a poor link.
  - Battery saver: 15 fps, 2M, audio 64K.
  - Link is measured with six pings (`ping -n -q -c 6 -i 0.2 -W 1`) just before the stream starts. One ping is used for the status RTT.
  - Codec: H.265 if the phone has a hardware encoder for it (`scrcpy --list-encoders`), else H.264. Stored per phone.
- **Wi-Fi low-latency on the phone**: `renew_link(streaming=True)` tells the companion that a window is streaming, so it turns phone Wi-Fi power saving off.

### 1.5 Start menu, taskbar, Quick Settings
- **Start**: a section "Apps on <phone name>" under All apps (`SHELL/start.py`: `classify`, `phone_sections`, `PHONE_CATEGORY`).
  - Phone apps are not in All apps, folders or your arrangement. They cannot be dragged into folders and have no right-click menu in the "phone" flow. They appear in search results.
  - Launchers exist only while the phone is connected (`agent.update_launchers/show_launchers/hide_launchers`), with no grace period.
  - Includes "Phone screen" (`sessions.screen_entry`).
- **Taskbar tray pill** (`SHELL/phonelink.py`, `panel.py`): `phone-symbolic` icon first (left of network) only while connected.
  - Beside it: "N ms" over Wi-Fi, "USB" on a cable, plus " · N fps" while streaming (`response_text`).
  - Tooltip line (`tooltip_line`): "Name: connected by Wi-Fi|cable [N Mbit/s] · N ms · N fps, battery N %, charging".
  - Polling: every 30 s while connected, every 5 s while streaming. Nothing runs if the agent is absent or no phone is paired.
- **Quick Settings** (`SHELL/quick.py`):
  - **PhoneCard** at the top while connected: name, link line (`status.link_words`), Wi-Fi, mobile and battery pill, and a now-playing row with previous / play-pause / next. A click opens `org.kiteos.Phone.desktop`. It asks for status every 15 s only while the popup is open.
  - **Tile "Phone"** (`phone_tile`, `toggle_phone`, `switch_link` → `SetSetting link`): on/off link switch, only shown when a phone is paired and the package is installed. Subtitle is the name, "Not connected" or "Phone". Its › opens **PhonesPage**.
  - **PhonesPage** has a switch, a list of phones with "In use · Connected|Not connected|Phone link off" or "Paired", a click to switch (`use_phone` → `SetActivePhone`), and an "Open Phone" button. It works from files when the agent is off.
  - Quick settings never starts the agent except when the user switches the link on or picks a phone.
- **Desktop notifications from the agent** (`agent.message(..., notify=True)`): `notify-send -a Phone -i phone Phone <text>`. `phonectl` also uses `notify-send` on a launch or screen error when stdout is not a tty.

### 1.6 Notifications from the phone (`K/extras.py`)
- Source: the companion's `/events` stream, read by `adb -s S exec-out content read --uri content://org.kiteos.phone.companion/events`. One JSON line per event.
- **Shown** through the shell's notification server with `org.freedesktop.Notifications.Notify`:
  - App name as sender, app icon (`~/.local/share/kite/phone/icons/<id>/<pkg>.png`), title as summary, text as body (HTML-escaped).
  - Hint `category=im.received`, `desktop-entry=phone.<id>.<pkg>` (so Settings > Notifications has per-app control), and `image-path` for the sender's picture (decoded to `$XDG_RUNTIME_DIR/kite/phone-notes/<sha1>.png`).
  - Actions: `default` ("Open"), then `press-<index>` for up to 3 buttons that need no typing. Timeout is -1.
- **Interactions**:
  - `ActionInvoked default` launches the app here (`m_LaunchApp`).
  - `press-N` runs `companion.press_args` as an adb shell command.
  - `NotificationClosed` with reason 2 (dismissed) sends DISMISS to the companion. Other reasons are kept.
  - `removed` events close the matching notification here.
  - A re-posted key replaces the old one. Up to 200 are remembered.
  - If the shell restarts (`NameOwnerChanged`), all ids are forgotten.
- Ongoing and silent notifications are filtered on the phone side (documented in `USING.md`).
- Switching the setting off runs `cmd notification disallow_listener`.

### 1.7 Clipboard
- Phone to PC: on the phone, `adb shell -T "CLASSPATH=$(pm path org.kiteos.phone.companion | sed ... | head -n 1) exec app_process / org.kiteos.phone.companion.ClipBridge"`. Protocol, one line each:
  - Phone to PC: `READY`, `ERROR ...`, `C <base64 text>`.
  - PC to phone: `S <base64 text>\n`.
  - Limits: text only, max 256 KB.
- On the PC the agent sets the clipboard with `wl-copy --type text/plain;charset=utf-8`. It watches PC copies with `wl-paste --no-newline --type text/plain;charset=utf-8 --watch sh -c 'if [ "$CLIPBOARD_STATE" = data ]; then printf "C "; base64 -w 0; echo; else echo N; fi'`.
- `CLIPBOARD_STATE=sensitive` copies, as a password manager sets them, are not sent.
- Echo suppression: `clip_last`. The first line after start (what was already copied) is not sent. A 150 ms settle delay (`CLIP_SETTLE_MS`) means only the last of a quick series is sent.
- Restarts after 30 s if the bridge ends.

### 1.8 Ringer, media keys, other controls
- **Ringer** (`extras.m_SetRinger`): `adb shell cmd audio set-ringer-mode NORMAL|VIBRATE|SILENT`. This is a plain mute, not Do Not Disturb. The ringer is also read from `settings get global mode_ringer` in the status command and from events (`hello` and `ringer`). The status is read again after a change.
- **Vibrate while connected**: the `vibrate` setting is passed in the CONNECTED broadcast (`--ez vibrate`). The companion vibrates instead of ringing while linked and restores the ringer afterwards.
- **Media keys** (`m_MediaKey` → `status.media_key_args`): `adb shell cmd media_session dispatch play-pause|next|previous`, then a status read after 0.6 s.
- **Phone status** (`status.COMMAND`, `status.parse`, `agent.status_worker`): one `adb shell` with:
  - `dumpsys battery`, `dumpsys wifi`, `dumpsys telephony.registry`, `settings get global mode_ringer`, `dumpsys media_session`. It yields battery %, charging, SSID, RSSI → bars, link speed, carrier, mobile bars, ringer, and now playing.
  - It is cached 10 s (`STATUS_FRESH`). RTT is a single ping on Wi-Fi, or the read's own duration on a cable.
  - It is read only when a client asks (Phone app, Quick Settings, taskbar).

### 1.9 Keep-awake and the "KiteOS lock" (companion behaviour driven by the agent)
- **Linked mode** (companion state `lock` true):
  - `agent.link/renew_link` sends an `am broadcast` CONNECTED every 30 s (`LINK_RENEW`) with `for=75` (`LINK_FOR`), `name=<hostname>`, `streaming`, `vibrate`. The companion's accessibility service then keeps the phone awake and unlocked-looking, and shows the KiteOS lock after a quiet spell.
  - DISCONNECTED is sent on unlink or agent stop.
- **Legacy keep-awake** (no lock service, or auto-connect only): `awake_args("start")` runs `am start --display 0 -n <pkg>/.AwakeActivity --ei for 300`. The agent renews every 120 s with an `AWAKE_RENEW` broadcast and stops it with a `STOP` broadcast. It closes itself after 300 s.
- **Screen-off**: setting `screen_off` adds `--turn-screen-off` to scrcpy.
- **Auto-connect** (companion "KiteOS" Quick Settings tile): the companion enables Wireless debugging whenever the phone joins Wi-Fi.
  - The computer grants `pm grant org.kiteos.phone.companion android.permission.WRITE_SECURE_SETTINGS`.
  - Also `usb_on_demand` (companion 24+): the companion turns USB debugging on with a cable and off without.
  - If the companion lacks `usb_on_demand` and `settings get global adb_enabled` is 0 on a Wi-Fi connection, the agent runs `settings put global adb_enabled 1`.
- **First pairing** opens the companion's setup: `am start -n org.kiteos.phone.companion/.SetupActivity` (once, via the `just_paired` set).

### 1.10 Wallpaper and the phone picture
- On each connection the agent reads `content://org.kiteos.phone.companion/wallpaper` (JPEG, max 2 MB). It saves it to `~/.local/share/kite/phone/wallpaper/<id>.jpg`.
- It is drawn in `PhoneArt`. This needs a companion with `MANAGE_EXTERNAL_STORAGE` granted via `appops`.

### 1.11 CLI (`phonectl`)
Commands: `state` (default), `pair`, `pair-code ADDR CODE`, `connect ADDR`, `apps [PHONE]`, `refresh`, `launch [PHONE] PKG`, `close`, `forget`, `disconnect`, `reconnect`, `screen`, `fit APP-ID`, `set screen-off|sound on|off`, `start`, and `help`.

- `phonectl start` (autostart at login) pings the agent only if `phones.json` lists a paired phone.
- `PHONE` may be omitted and defaults to the phone in use.
- `phonectl` is the `Exec=` of every phone-app `.desktop` and of the Start phone-screen launcher.

---

## 2. D-Bus: `org.kiteos.Phone1`

- **Bus name**: `org.kiteos.Phone1` on the session bus. **Object path**: `/org/kiteos/Phone1`. **Interface**: `org.kiteos.Phone1`.
- **Errors**: names under `org.kiteos.Phone1.Error.` (see the end of this section).
- **Activation**: `/usr/share/dbus-1/services/org.kiteos.Phone1.service` has `Exec=/usr/lib/kite/phone/kite-phoned` and `SystemdService=kite-phoned.service`.
- **Properties**: none. The interface exports no D-Bus properties.
- **Clients that do not start the agent**: the shell watches with `DO_NOT_AUTO_START` / `NO_AUTO_START` (`phonelink.py`, `quick.PhoneCard`).
  - The shell only starts the agent when the user switches the link on, or picks a phone in Quick Settings.

**Methods.** All arguments are strings. State and results are JSON strings in `(s)` replies.

| Method | Args → returns | Meaning |
|---|---|---|
| `GetState` | → s (JSON) | `{installed, phones:[{id,name,android,state(device\|away\|offline\|unauthorized...),wifi,address,serial,refreshing,active,wallpaper}], sessions:[{phone,package,label}], pairing:{payload,status,error}\|null, other:[{serial,why}], power, settings{...}}` |
| `Ping` | – | Resets the idle timer. |
| `StartPairing` | → s (QR payload) | Starts QR pairing (the link is turned on if it was off). |
| `CancelPairing` | – | Cancels pairing. |
| `PairWithCode` | address, code | `adb pair`, then connect. |
| `ConnectAddress` | address | `adb connect` (replies by a `Message`). |
| `ListApps` | phone → s (JSON list) | `[{package,label,system?,icon_hash?,icon(path)}]`. |
| `RefreshApps` | phone | Re-reads the catalogue and icons (companion, else `scrcpy --list-apps`). |
| `LaunchApp` | phone, package | Opens or focuses the window. Queues it for up to 15 s if the phone is not yet connected. |
| `CloseApp` | phone, package | SIGTERM to that session's scrcpy. |
| `Forget` | phone | Forgets the phone and everything kept for it. |
| `Disconnect` | phone | Closes windows and drops Wi-Fi. |
| `SetSetting` | name, "true"\|"false" | Valid names are the `DEFAULTS` keys. Side effects: `sound` starts or stops the sound; `prefer_cable` re-evaluates the connection; `notifications`, `clipboard`, `vibrate` apply at once; `link` runs `link_switched`. |
| `GetPhoneStatus` | phone → s (JSON) | `{battery,charging,wifi,wifi_bars,mobile,mobile_bars,wifi_link,media{package,title,artist,album,playing},ringer,link{connected,how(wifi\|cable),ms,fps},name}`. Triggers a background read if older than 10 s. |
| `Reconnect` | phone | Tries to reach it now. |
| `SwitchToWifi` | phone | `adb tcpip` hand-over from a cable. |
| `MirrorScreen` | phone | The phone's own screen in a window. |
| `MediaKey` | phone, key | `play-pause`, `next` or `previous`. |
| `ToggleFit` | phone, package → s | Returns "window" or "phone". |
| `SetRinger` | phone, mode | `normal`, `vibrate` or `silent`. |
| `SetActivePhone` | phone | Switches the phone in use. |

**Signals:**
- `Changed()`: no args. State changed, so clients re-read with `GetState`. It is emitted very often, for example after every status read.
- `Message(kind s, text s)`: `kind` is `info`, `error` or `paired`. For `paired`, `text` is the phone's name.

**Error names** (`org.kiteos.Phone1.Error.*`): `NotInstalled`, `NoPhone`, `BadPackage`, `LinkOff`, `Away`, `NotConnected`, `BadMode`, `BadKey`, `BadSetting`, `BadAddress`, `BadCode`, `NotCable`, `Failed`.

**Not on D-Bus but part of the same contract:**
- The shell reads `~/.local/state/kite/phone/phones.json` directly with an inotify file monitor.
- It also reads `~/.config/kite/phone.json` (`link`, `active`) when the agent is off.
- A signal-less poll of `GetState` happens every 15 s in Quick Settings.

---

## 3. adb, scrcpy and companion interactions

### 3.1 adb (the bundled `tools/adb`)
- **Environment**: `ANDROID_ADB_SERVER_PORT=5039` (its own server, so Android Studio's adb on 5037 is not disturbed). Skipped if `ADB_SERVER_SOCKET` is set (a test rig).
- **Server lifecycle**:
  - `adb start-server`.
  - `adb kill-server` on link-off or agent end.
  - `adb track-devices -l` is a long-lived process. It prints length-prefixed device lists, parsed by `adb.TrackParser`. If it ends it restarts after 5 s while still needed.
- **Host commands**:
  - `adb devices -l`, `adb mdns services` (tab-separated, `parse_mdns`).
  - `adb pair ADDR CODE` (success is judged by the words "Successfully paired to ... [guid=...]" because the exit code is unreliable).
  - `adb connect ADDR` (judged by words "connected to" or "already connected", with no failed, cannot or unable).
  - `adb connect adb-<serial>-<tag>._adb-tls-connect._tcp`, `adb disconnect SERIAL`, `adb tcpip 5555`.
  - `adb -s S install -r APK` (120 s), `adb install -r <apk>`, `adb install-multiple -r <parts>` (600 s).
  - `adb pull REMOTE LOCAL` and `adb push LOCAL REMOTE` (30 min timeouts).
- **Shell and exec-out**: `adb -s S shell ...` for text, `adb -s S exec-out ...` for binary or streaming. These are the commands the agent runs:
  - Identification: `getprop ro.serialno; getprop ro.product.model; getprop ro.build.version.release; settings get global device_name`.
  - Companion version: `pm list packages --show-versioncode org.kiteos.phone.companion`.
  - Setup: `am start -n .../.SetupActivity`.
  - Permission grants: `pm grant ... WRITE_SECURE_SETTINGS`, `appops set ... MANAGE_EXTERNAL_STORAGE allow`, `appops set ... GET_USAGE_STATS allow`.
  - Notification listener: `cmd notification allow_listener|disallow_listener org.kiteos.phone.companion/org.kiteos.phone.companion.PhoneNotifications`.
  - Screen and device: `wm size; wm density`, `input keyevent KEYCODE_WAKEUP`, `am get-started-user-state $(am get-current-user)`, `settings get|put global adb_enabled`, `ip -f inet addr show wlan0`.
  - Closing apps: `dumpsys activity activities | grep -m1 topResumedActivity`, `dumpsys activity recents | sed ... ; am stack remove <task>`.
  - Media and ringer: `cmd media_session dispatch pause|play-pause|next|previous`, `cmd audio set-ringer-mode NORMAL|VIBRATE|SILENT`.
  - Library: `am force-stop PKG`, `pm path PKG`, `pm uninstall PKG`.
  - Files: `stat -L -c '%F/%s/%Y/%n' -- * .[!.]* ..?*`, `test -d`, `mkdir`, `mv --`, `rm -rf --`. All are guarded by `phone_path_ok` (under `/sdcard` or `/storage`, no `..`) and `shlex.quote`.
  - Gallery refresh: `am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d file://<path>` after a push or delete.
  - Protected video: `dumpsys input`, `am display move-stack <task> <display>`.
  - Status (one combined shell): `dumpsys battery | grep ...`, `dumpsys wifi | grep -m1 mWifiInfo`, `dumpsys telephony.registry | grep ...`, `settings get global mode_ringer`, `dumpsys media_session | sed ...`.
- **Streaming adb processes held open while connected**:
  - `adb -s S exec-out content read --uri .../events` (notifications and ringer).
  - `adb -s S shell -T "<CLIP_COMMAND>"` (clipboard bridge, stdin and stdout).
  - `adb -s S logcat -T 1 -v brief InputDispatcher:W *:S` (only while an app window is open).
- Windows uses `ping` too: `ping -n -q -c N -i 0.2 -W 1 host` (Linux flags).

### 3.2 scrcpy
Env set in `sessions.scrcpy_env`:
- `SDL_APP_ID=phone.<id>.<package>` (or `.sound`).
- `SDL_VIDEO_WAYLAND_SCALE_TO_DISPLAY=1`.
- `SDL_VIDEO_DRIVER=wayland` if `WAYLAND_DISPLAY` is set.
- `ADB=<adb path>`, `SCRCPY_SERVER_PATH=<tools/scrcpy-server>`.
- `LIBGL_ALWAYS_SOFTWARE=1` when the GPU driver is `vmwgfx`.
- Output is line-buffered with `stdbuf -oL`.

**App window** (`sessions.scrcpy_args`):
- `--serial=S`
- `--new-display=WxH/DPI`
- `--flex-display` (follow mode), or `--max-size=N` (phone-size mode)
- `--no-vd-system-decorations`
- `--keyboard=sdk --prefer-text --display-ime-policy=hide`
- `--start-app=[+]<package>` (`+` forces a stop first, used on retry)
- `--window-title=<label>`
- `--max-fps=N`
- `--video-codec=h264|h265`
- `--video-buffer=ms`
- `--video-bit-rate=NM`
- `--no-terminal-title --print-fps` (stdout `INFO: N fps` is parsed for the fps figure)
- `--video-codec-options=priority:int=0,i-frame-interval:int=60,latency:int=1` (dropped on retry if the encoder refuses)
- `--no-audio` (windows never carry sound)
- `--turn-screen-off` if the setting is on

**Phone's own screen** (`mirror_args`): same as above but without `--new-display`, `--start-app` and `--flex-display`. It always has `--max-size`, `--no-audio` and the same keyboard options.

**Sound** (`sound_args`): `--serial=S --no-video --no-window --no-control --audio-bit-rate=NK --audio-buffer=ms --audio-output-buffer=10 --no-terminal-title`.

**Other**:
- `scrcpy --serial=S --list-encoders` (parsed for `--video-codec=h265 --video-encoder=... (hw)`).
- `scrcpy --serial=S --list-apps` (fallback, lines like ` * Label   package`).
- Frame-rate figures come only from `--print-fps`.

### 3.3 Companion app (`org.kiteos.phone.companion`, versionCode 28)
- It has no internet permission. Everything is invoked by adb's shell, which holds `android.permission.DUMP`.
- **Content provider, read by `adb exec-out content read --uri <uri>`**:
  - `.../catalog` (JSON `{version, apps:[{package,label,system,icon_hash}]}`).
  - `.../icon/<package>` (128 px PNG, max 512 KB).
  - `.../icons/<p1>+<p2>+...` (up to 40 per read, binary frames: 4-byte big-endian name length, name, 4-byte length, PNG).
  - `.../state` (JSON `{auto_connect, lock, usb_on_demand}`).
  - `.../wallpaper` (JPEG, max 2 MB).
  - `.../events` (a continuous JSON line stream: `hello` (with `ringer`), `ringer` (with `mode`), `posted`, `removed`). A `posted` event carries `key, package, app, title, text, when, actions[{index,title}]` and optional `picture` (base64 PNG).
  - `.../media/<offset>/<count>` (JSON `{total, offset, items:[{id,kind,name,mime,size,taken,width,height,duration,path,album}]}`).
  - `.../thumbs/<i|v><id>+...` (JPEG frames, up to 40).
  - `.../packages` (JSON apps with `version, code, system, updated_system, enabled, launchable, installed, updated, apk, parts, icon_hash, app_bytes, data_bytes, cache_bytes`).
- **Intents (explicit, `-p <pkg>` or `-n <receiver>`)**:
  - `am broadcast -a org.kiteos.phone.companion.CONNECTED -p org.kiteos.phone.companion --ei for 75 --es name '<host>' --ez streaming true|false --ez vibrate true|false`
  - `am broadcast -a ....DISCONNECTED -p <pkg>`
  - `am broadcast -a ....MIRROR -p <pkg> --ez on true|false`
  - `am broadcast -a ....RENEW|STOP -p <pkg> --ei for 300`
  - `am start --display 0 -n <pkg>/.AwakeActivity --ei for 300`
  - `am start -n <pkg>/.SetupActivity`
  - `am broadcast -n <pkg>/.CommandReceiver -a <pkg>.DISMISS --es key '<notification key>'` and `-a <pkg>.PRESS --es key '<key>' --ei index N`
- **Process-level**: `app_process / org.kiteos.phone.companion.ClipBridge` runs as adb's shell with the companion's APK on `CLASSPATH`.
- **Settings the computer changes on the phone**:
  - `adb_enabled` (global, set to 1 only for old companions).
  - Grants: `WRITE_SECURE_SETTINGS`, `MANAGE_EXTERNAL_STORAGE` and `GET_USAGE_STATS` (appops).
  - Notification listener allow and disallow.
  - Ringer mode through `cmd audio set-ringer-mode`.
  - The companion itself changes Wireless debugging and USB debugging.
- **Version management**: on each connection `ensure_companion` runs `pm list packages --show-versioncode`. If the version is under `MIN_VERSION` and the APK file exists, it runs `adb install -r`. This is how an update of KiteOS Phone updates the phone.
- **Phone-side requirement**: the user must finish the companion's setup. That means the accessibility service, battery exemption, auto-start, and the "KiteOS" Quick Settings tile.

---

## 4. Linux desktop integration and what each gives the user

| Integration | Where | What it does |
|---|---|---|
| **systemd user unit** | `usr/lib/systemd/user/kite-phoned.service`: `Type=dbus`, `BusName=org.kiteos.Phone1`, `Restart=no`, `PartOf/After=graphical-session.target`, not enabled | D-Bus activation starts the agent on first use. |
| **D-Bus activation** | `org.kiteos.Phone1.service` | Opening the Phone app, `phonectl`, or a phone launcher starts the agent. |
| **XDG autostart** | `etc/xdg/autostart/org.kiteos.Phone.agent.desktop` (`OnlyShowIn=KiteOS`, `Exec=phonectl start`, `NoDisplay`) | At login the agent starts only if a phone is paired, so apps appear in Start and the taskbar shows the phone. |
| **Idle exit** | `agent.check_idle` (30 s timer) | Exits after 300 s idle (60 s in Battery saver). It stays while a phone is paired and the link is on (watching adb), while sessions or pairing are active, or while an app list is refreshing. On exit it hides launchers, stops notifications and clipboard, sends DISCONNECTED, and kills its adb server. |
| **App .desktop** | `usr/share/applications/org.kiteos.Phone.desktop` (Name Phone, Icon `phone`, `StartupWMClass=org.kiteos.Phone`) | The Phone app in Start. |
| **Per-app launchers** | `~/.local/share/applications/phone.<id>.<pkg>.desktop` (`sessions.desktop_entry`) | `Exec=phonectl launch <id> <pkg>`, `TryExec=phonectl`, `StartupWMClass=phone.<id>.<pkg>`, `Categories=X-KiteOS-Phone;`, `X-KiteOS-Phone=<id>`, `X-KiteOS-Phone-Name=<name>`, icon is the pulled PNG. Gives the taskbar grouping and icon, Start tiles, taskbar pins that survive a reboot, and the notification `desktop-entry` hint. |
| **Wayfire IPC (via `kiteshell.wf`)** | `agent.look_for_window`, `agent.focus` | `wf.views()` finds windows by `app-id`. `window-rules/focus-view` focuses an existing window. `window-rules/configure-view` positions the real window over the splash. |
| **Compositor plug-ins** | `kite-decor.cpp` and `kite-phone-back.hpp` | Back, Fit and Full-screen buttons on `phone.*` windows. `kite-phone-keys.cpp`/`.xml` gives Up/Down as a wheel step and the Back right-click. `kite-shell-config` loads `kite-phone-keys` (needs `ipc`). Needs sign-out and in after an update. |
| **Notifications** | `extras.py` (see 1.6); `notify-send` for agent messages | Phone notifications appear natively with the app's icon and the sender's picture. They are controllable per app in Settings > Notifications. |
| **Power modes** | `sessions.power_mode()` reads `/run/kite/power` (`full`, `ac`, `balanced`, `saving`; default `balanced`; env `KITE_POWER_FILE`) | Read when a window is opened. `saving` gives 15 fps and 2M. It also slows the away poll to 60 s and the idle exit to 60 s, and lowers audio bit rate. Exposed in the state as `power`. |
| **Quick Settings** | `quick.py` | Phone tile, PhonesPage, PhoneCard with now-playing. |
| **Taskbar pill** | `panel.py` + `phonelink.py` | See 1.5. |
| **Clipboard** | `wl-copy`, `wl-paste --watch` | See 1.7. |
| **File drops, drag and drop** | `pages.py` (GTK `text/uri-list` drag sources and drop targets) | Drag from the Photos, Files and Manage tabs to Files and others. Drop onto tabs to upload or install. |
| **Photos and APK output** | `~/Pictures/Phone`, `~/Downloads` (XDG user dirs through GLib) | Save results. Opening files uses the system default handler (`Gio.AppInfo.launch_default_for_uri`). |
| **TLP** | `packages/kite-system/etc/tlp.d/60-kite.conf`: `USB_EXCLUDE_PHONE=1` | A phone on the cable is not USB-autosuspended. This fixed adb dropping every few seconds. |
| **udev** | Depends `android-sdk-platform-tools-common` | USB access for adb without root. |
| **Screen scale and size** | `wlr-randr --json` in `sessions.screen()` | Sizes the virtual display. |
| **Software GL for VMs** | `sessions.SOFTWARE_GL_DRIVERS` | A VMware workaround. |

**Checked and found no phone-specific code in:** `osd.py`, `tablet.py`, `drives.py`, `hotspot.py`, `oskmodel.py`. They mention "phone" only generically. The on-screen keyboard works with phone windows only indirectly, because scrcpy uses `--keyboard=sdk --prefer-text`, so OSK text commits arrive as text. Drives and MTP are not used by KiteOS Phone, which uses adb pull and push.

**Polkit:** none (`pkexec` is a Depends only).

---

## 5. Settings, defaults, files, battery

### 5.1 Settings (`sessions.DEFAULTS`, stored in `~/.config/kite/phone.json`, atomic write)
| Key | Default | Meaning |
|---|---|---|
| `screen_off` | false | `--turn-screen-off` while apps are open. |
| `sound` | true | The phone's sound plays here. |
| `prefer_cable` | true | A cable beats Wi-Fi. |
| `link` | true | The Phone tile. Off means no phone activity at all. |
| `notifications` | true | Phone notifications shown here. |
| `clipboard` | true | Clipboard bridge. |
| `vibrate` | true | A ringing phone vibrates instead while connected. |
| `active` | "" | The phone id in use (empty or unknown means the first). |

`phonectl set` only exposes `screen-off` and `sound`.

### 5.2 Files
- `~/.config/kite/phone.json` (settings) and `~/.config/kite/phone-fit` (packages kept at phone size, one per line; also read by kite-decor).
- `~/.local/state/kite/phone/phones.json` (`{"version":1,"phones":{<id>:{name,android,serials(last 6),guid,added,seen,address,screen[w,h,dpi],codec}}}`, mode 0700 folder).
- `~/.local/state/kite/phone/<id>/apps.json` (`{source, time, apps:[{package,label,system?,icon_hash?}]}`).
- `~/.local/share/kite/phone/icons/<id>/<pkg>.png` and `~/.local/share/kite/phone/wallpaper/<id>.jpg`.
- `~/.local/share/applications/phone.<id>.<pkg>.desktop` (and `phone.<id>.screen.desktop`).
- Cache `~/.cache/kite/phone/`: `thumbs/<id>/<i|v><id>.jpg`, `files/<id>/<mediaid>/<name>` (opened or dragged photos), `browse/<id>/<sha1[:16]>/`, `apks/<id>/<pkg>/`.
- `$XDG_RUNTIME_DIR/kite/phone-notes/<sha1>.png` (notification pictures, deleted when the notification is forgotten).
- adb's own key lives in `~/.android` (not touched). adb server port is 5039.
- Package tools: `/usr/lib/kite/phone/tools/` (adb, scrcpy, scrcpy-server, kite-phone-companion.apk, licences/, README).
- Env overrides: `KITE_PHONE_OPT`, `KITE_PHONE_COMPANION`, `KITE_PHONE_IDLE`, `KITE_POWER_FILE`, `KITE_SYS`, `KITE_PHONE_DEBUG`, `KITE_PHONE_AGENT`, `KITE_PHONE_ANYWAY`.
- Validation: `registry.PKG_RE`, `ID_RE` (`[a-z0-9]{1,16}`), `clean_text`. File and label names from the phone are sanitised (`library.safe_name`, `phone_path_ok`).

### 5.3 Battery and timing constants
- No polling except the following:
  - The pairing window polls mDNS every 1 s for up to 120 s.
  - The away look runs every 15 s (60 s in Battery saver), only while a paired Wi-Fi phone is away.
  - `LINK_RENEW` is 30 s and `AWAKE_RENEW` is 120 s.
  - The status refresh and the taskbar poll are 15 s, 30 s and 5 s as above, and only while the UI is open or the phone is connected.
  - On-phone DRM check is every 2 s for up to 15 min, and only while handed over.
  - The agent's `check_idle` timer is 30 s.
- While connected, three idle child processes run: `exec-out content read .../events`, the clipboard `adb shell`, and `wl-paste --watch`. Plus the sound-only scrcpy, and `logcat` only while an app window is open.
- Each window is a video decode (about "a video playing" cost).
- Wi-Fi pings run only when an app is about to open.
- Phone-side costs: encode per window, screen kept awake, Wi-Fi power saving off while streaming.
- `screen_off` saves the phone's battery.

---

## 6. Linux-only items needing a different approach on Windows

1. **Display server and window system** (largest item). The app id `SDL_APP_ID` → Wayland app-id, `.desktop` `StartupWMClass` matching, and Wayfire IPC to focus or reposition views have no Windows equivalent.
   - Use window titles plus `SetWindowPos` / `SetForegroundWindow`, or enumerate scrcpy windows by PID.
   - Taskbar identity per phone app needs an AppUserModelID plus shortcut (`.lnk`) per app. scrcpy's windows can be grouped using `SetCurrentProcessExplicitAppUserModelID` only if you wrap scrcpy or use a custom client.
   - The splash needs a new implementation: a native or Tk window.
2. **Compositor plug-ins** (`kite-decor` Back / Fit / Fullscreen buttons and `kite-phone-keys` Up/Down wheel and Back).
   - No equivalent. Replace with a global low-level keyboard hook (`SetWindowsHookEx`) scoped to scrcpy windows, plus injected wheel events.
   - The Back button needs a custom title bar or a small floating overlay or toolbar, or a right-click.
   - Fit toggle needs a UI replacement.
   - Alternatively use scrcpy's own shortcuts such as `Alt+B`/`Alt+Backspace` for Back.
3. **D-Bus and the systemd user unit**. Replace with a Windows service, a tray process or a single instance, plus a named pipe or local socket / gRPC for the same method list, and a pub-sub for `Changed` and `Message`. The autostart `.desktop` becomes a Run registry key, Startup folder or Task Scheduler entry. The D-Bus-activate-on-demand model needs a launch-if-not-running client.
4. **Packaging and tools**: the scrcpy Linux tarball becomes the Windows release (`scrcpy-win64`, which bundles adb.exe).
   - ADB port 5039 isolation works the same through `ANDROID_ADB_SERVER_PORT`.
   - USB drivers: the Google USB driver or the OEM's is needed (Linux uses udev).
   - `SCRCPY_SERVER_PATH` and `ADB` env vars work the same.
   - Remove `stdbuf` and `LIBGL_ALWAYS_SOFTWARE`, and decide on the Windows GPU decode flags. The SDL env vars `SDL_VIDEO_WAYLAND_SCALE_TO_DISPLAY` and `SDL_VIDEO_DRIVER` are irrelevant.
5. **Display scale and size**: `wlr-randr --json` becomes Win32 monitor DPI and work area (`GetDpiForMonitor`, `SystemParametersInfo`/`MonitorInfo`). `sessions.new_display/follow_display/window_points` need monitor DPI scaling.
6. **Clipboard**: `wl-copy` / `wl-paste --watch` and the sensitive-copy hint (`CLIPBOARD_STATE`) become the Win32 clipboard (`AddClipboardFormatListener`). Windows marks password-manager copies with the `ExcludeClipboardContentFromMonitorProcessing` / `CanIncludeInClipboardHistory` format. Use that for the "sensitive" rule.
7. **Notifications**: `org.freedesktop.Notifications` (Notify, actions, replaces-id, `NotificationClosed` reason 2, `desktop-entry`, `image-path`) becomes Windows toast notifications (WinRT `ToastNotificationManager`). Needs an AppUserModelID, with an icon file for the app and sender image. Actions and dismissal events are supported through toast activation callbacks. The per-app notification settings integration would be through app-specific toast identity.
8. **Taskbar tray and Quick Settings**: `phonelink.py` pill, the Quick Settings tile and PhoneCard have no equivalent. Replace with a notification-area icon and flyout window: link on/off, phone switch, status (battery, Wi-Fi, ms, fps) and the now-playing controls.
9. **Start menu "Apps on <phone>" section**: use per-app Start Menu `.lnk` shortcuts in a "Phone" folder, written and removed as the phone connects and disconnects. Or a launcher inside the app.
10. **Power mode** (`/run/kite/power` from KiteOS `kite-power`) needs the Windows power API: `GetSystemPowerStatus` or the power-mode and battery-saver notifications (`PowerSettingRegisterNotification`, `GUID_POWER_SAVING_STATUS`). Map to the `full`, `ac`, `balanced`, `saving` profile table.
11. **`ping`**: Linux flags (`-c`, `-i 0.2`, `-W`, `-n -q`) differ. On Windows use `ping -n 6 -w 1000`, the ICMP API, or measure over TCP. `sessions.parse_ping` expects the Linux summary line `X% packet loss`, `rtt min/avg/max/mdev`.
12. **File dialogs, drag and drop, default opener**: GTK `text/uri-list` DnD, `FileChooserNative` and `launch_default_for_uri` become the OS's equivalents (OLE drag-drop with virtual files for lazy pull on drag, `ShellExecute`). The XDG dirs `~/Pictures`, `~/Downloads`, `~/.cache`, `~/.config` and `~/.local/*` map to Known Folders and `%LOCALAPPDATA%` / `%APPDATA%`. Note the drag-out design pulls the files on drag start and blocks while waiting, up to 30 min.
13. **Signals**: SIGTERM to scrcpy and the splash. Use `TerminateProcess` or a graceful close (`WM_CLOSE`). scrcpy on Windows handles Ctrl+C events differently.
14. **GTK UI toolkit** (GTK3, kiteui widgets, cairo-drawn phone). The Phone app needs a rewrite. Keep the information architecture: left column plus Apps / Photos / Files / Manage tabs plus Settings. QR drawing, wallpaper cropping and the thumbnail grid all need a new implementation.
15. **Packaging hooks**: `postinst`, `prerm`, `postrm` using `loginctl` and `systemctl --user` become installer actions, such as stopping the agent. A portable app would drop them.
16. **mDNS**: `adb mdns services` works on Windows adb, but behaviour with Windows firewalls and Bonjour needs testing. `adb track-devices -l` output framing is the same.
17. **Things that port as they are** (all device-side, via adb): everything in section 3.1, 3.2 and 3.3, the companion APK and its content URIs and broadcasts, the pairing QR payload, the parsers in `adb.py`, `status.py`, `companion.py`, `registry.py`, `library.py`, and the scrcpy argument and profile logic in `sessions.py` minus the Linux specifics.
18. **Wi-Fi interface name `wlan0`**: used on the phone (Android), not the PC, so it is fine.
19. **Unrealistic on Windows without extra work**: the "app opens in its own window with a Back title-bar button and fit switch" experience. scrcpy's `--new-display` windows are plain SDL windows with no custom decorations, so the Windows port decides between a wrapper host window (embedding scrcpy's HWND via `SetParent`, with its own title bar) or accepting scrcpy's native chrome.

**Facts a porter should not rely on:**
- No `kite-phone-tools` script exists in this tree.
- Phone apps are not in KiteOS's All apps grid. They appear only in their own Start section and in search.
- Notification-related and Photos/Files/Manage features need companion 27 or newer (the APK pinned is 28).
- Android requirements: 11 or newer to pair over Wi-Fi, and 13 or newer for separate-display apps (the docs say "Phone apps on separate windows need Android 13 or later").

---

## 7. Docs status
- `docs/phone/USING.md` is the user guide (current for 1.2.x).
- `docs/phone/PLAN.md` is a draft plan from 2026-12-07. Section 3b says phases 1–5 were built and tested in a VM, with open items: the companion repo, pinning the APK, and real-phone testing. Release notes 2.1.5 to 2.1.14 describe the later phases as shipped. Notably the plan's "one phone at a time, several out of v1" was superseded in 2.1.10 by several paired phones with one in use.
- `docs/phone/phone-integration-handoff.md` and `phone-integration-work-items.md` are the earlier source documents (not read in full for this report).
- Tests: `tests/shell/test_phone_core.py`, `test_phone_agent.py`, `test_phone_extras.py`, `test_phone_status.py`. They are useful as parser fixtures from a real phone (Infinix HOT 60 Pro+, Android 16).