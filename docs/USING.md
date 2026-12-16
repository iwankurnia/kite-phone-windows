# Your phone's apps on Windows: KiteOS Phone

KiteOS Phone shows your Android phone's apps as windows on the computer. Each app gets its own window and
taskbar button, and you can open them from Start. You use them with the mouse, keyboard and touch screen, and the
phone's sound plays on the computer. Underneath it is scrcpy over adb (Android's developer connection). Nothing
goes through the internet. It is the Windows edition of KiteOS's KiteOS Phone and works the same way.

It is a portable app: unzip the folder anywhere (your Documents, a USB stick) and run **KitePhone.exe**. Nothing
is installed. It brings scrcpy, adb and the phone's companion app in its `tools` folder. It keeps its data in
`%LOCALAPPDATA%\KitePhone`, adds a **KiteOS Phone** folder to your Start menu (the app and, while a phone is
connected, its apps), and starts in the notification area when you sign in (you can switch that off).
**Remove from this computer** (in the KiteOS Phone icon's menu in the notification area) takes all of that away
again; then delete the folder.

You need Windows 10 (2004) or later, 64-bit, and Android 11 or later. Phone apps on separate windows need
Android 13 or later. For a cable, Windows may need the phone maker's USB driver (Google's for Pixel phones).

## Connecting a phone for the first time

**On the phone:**

1. Settings › About phone › tap **Build number** seven times. This turns on Developer options.
2. Settings › System › Developer options:
   - **Wireless debugging** on (computer and phone on the same Wi-Fi), or
   - **USB debugging** on, if you use a cable.

**On Windows**, open **KiteOS Phone**:

- **Wi-Fi, QR code:** choose **Pair a phone**. On the phone, go to Wireless debugging › **Pair device with QR
  code** and scan the code on the screen.
- **Wi-Fi, pairing code:** if the phone can't scan, choose Wireless debugging › **Pair device with pairing code**
  on the phone. Open **Use a code or an address instead**, type the address and the six digits it shows,
  and click **Pair with code**.
- **Cable:** plug the phone in and tap **Allow** on the phone when it asks about USB debugging. That's all.

The first time, Windows Firewall may ask whether adb may use the network: allow it on private networks, or the
phone cannot be found over Wi-Fi.

Pairing gives this computer full control of the phone. Only pair computers you trust.

From a terminal (in the portable folder):

```
KitePhone pair                    # shows the QR code to scan
KitePhone pair-code ADDR CODE     # "Pair device with pairing code"
KitePhone connect ADDR            # an already-paired phone at ip:port
KitePhone quit                    # quit it (windows close, adb stops), e.g. before updating
KitePhone help                    # every command
```

## After that

- On Wi-Fi the phone reconnects by itself whenever both are on the same network and Wireless debugging is on.
  Android switches Wireless debugging off after a restart or a Wi-Fi change on some phones. If that happens,
  switch it on again.
- The phone's apps are in Start (folder **KiteOS Phone › Apps on <phone>**, and search finds them) and in the
  Phone app only **while the phone is connected**. They leave the moment it goes away, and come back when it
  reconnects. A phone app pinned to the taskbar stays pinned.
- **On the phone** (companion setup, opened after pairing): the KiteOS accessibility service, no battery
  restrictions, auto-start and the **KiteOS** Quick Settings tile. Then the phone **locks and goes dark** as
  soon as the computer connects, and from then on sleeps as usual, but its apps keep working here (see
  [When the phone is locked](#when-the-phone-is-locked)). With the tile on, the phone switches Wireless
  debugging on whenever it joins Wi-Fi, so the computer finds it again by itself.
- Open an app from Start or from the Phone app. Opening it again brings its window forward.
  The app's icon shows at once, on a round backdrop with a ring turning round it (and in the taskbar), and the
  app's window opens in its place, centred on it, when the phone has started the app. Windows open at the bottom
  right of the screen, just above the taskbar; drag them anywhere. If nothing comes within
  20 seconds the window shows "Could not open <app>." with a Close button.
  Closing the window closes the app on the phone too (it leaves the phone's recent apps), unless the phone's
  own screen is showing it.
- **An app's window** has Android's **Back** at the left of its title bar (a right click in the picture is Back
  too). Back at the app's first screen no longer leaves the window empty: a moment later KiteOS Phone asks the
  phone once whether the app still shows there, and if not opens it again in its window. While the app shows a video
  (a player such as YouTube's, or a video filling the window as in TikTok, Reels and Shorts), **Up and Down**
  swipe to the previous or next video, **Space** plays and pauses, and **Left and Right** rewind and go
  forward. Everywhere else these keys are the app's, and always while you type in a text field.
  **Ctrl+Up and Ctrl+Down** scroll one step in any app's window. This needs the companion 1.0.29 or newer. The **fit** button sets how the app fits its window:
  **following the window** (the default: it lays out again when you resize it) or **the phone's own size**
  (for apps such as TikTok that come out too big when they follow it). The app reopens the new way, and KiteOS
  Phone remembers the choice for that app. The button beside it shows the app on the **whole screen**; **F11**
  brings the window back.
- **Picture quality:** the gauge button (left of the keyboard button) opens a menu of steps, 100 % to 50 %. The
  phone then draws that share of the window's pixels and Windows scales the picture up: the layout stays the
  same, the picture gets softer and the phone and Wi-Fi carry less. The app reopens at the step you chose (about
  a second). It is for that window only: every app opens at the Phone app's **picture quality** next time
  (**Automatic**: 80 %, or 100 % on a screen at 100 % scale, where 80 % would be under one pixel a point).
  `KitePhone quality APP-ID` opens the same menu. Not in scrcpy's windows (`KITE_PHONE_SCRCPY=1`).
- **What app windows open at:** the two drop-downs at the top right of the Phone app, beside the tabs (one button
  with both when there is no room).
  - **Picture quality:** **Automatic** (80 %, 100 % on a screen at 100 % scale) or 100 % down to 50 %. Lower is
    lighter on the phone's battery and the Wi-Fi. A window's own quality button still changes that window only.
    From a terminal: `KitePhone set picture-quality 70` (or `auto`).
  - **Maximum frame rate:** **Automatic** (60 by cable, 30 on Wi-Fi and in Battery saver, 20 on a poor link) or
    60, 45, 30, 20 or 15 fps. A rate you choose is always used, in Battery saver and on a poor link too.
    From a terminal: `KitePhone set max-fps 45` (or `auto`).

  Both count for the windows you open from then on; open ones stay as they are.
- **The phone's own screen:** click the phone in the Phone app (it shows your wallpaper) or choose **Phone screen**
  in Start: its whole screen in a window. A locked phone shows its lock screen there, and you can unlock it
  in the window while the phone itself stays dark; closing the window locks it again.
- **What the phone plays** shows under the phone in the Phone app and in the notification-area flyout, with
  previous, play/pause and next. The phone's sound plays here for the whole connection (**Play the phone's
  sound here**).
- **Protected videos** (DRM) are black here and Android refuses input to them; the app then moves to the phone's
  own screen so you can unlock the phone and scroll there, and comes back here when the next video can be shown.
- **The notification area** shows the KiteOS Phone icon. Point at it to see how the phone is connected and how
  quickly it answers ("19 ms"; "USB" on a cable); click it for the phone's status, what is playing, the
  **Phone** switch and your phones.
- **The phone's status** is beside its name in the Phone app and at the top of the flyout (only while it is
  connected): Wi-Fi, mobile network and battery as in Android's status bar, and how quickly the phone answers.
  It is read from the phone only while one of the two is open.
- **Notifications:** the phone's notifications come up here while it is connected, with the sender's picture or
  the app's icon. A click opens the app here; buttons that need no typing (such as *Mark as read*) work from
  here; closing one here closes it on the phone too, and one gone on the phone goes here too. Ongoing ones
  (music, downloads, calls) and silent ones are left on the phone. Those already on the phone when it connects
  go quietly into Windows' notification centre with the time the phone got them: no pop-ups and no sound
  (companion 1.0.44 or newer). A reconnect does not add them twice.
- **Badges:** in the Phone app's Apps tab a red number on an app's icon counts its notifications shown here
  ("9+" over nine); it goes down as they are opened on the phone, dismissed here or cleared there.
- **Clipboard:** text copied on the phone can be pasted here, and text copied here can be pasted on the phone.
  A password manager's copies stay on this computer. Text only.
- **Ring, Vibrate, Mute** under the phone in the Phone app sets the phone's ringer (Mute is Android's own mute,
  not Do Not Disturb). While it is connected a ringing phone vibrates instead (**Vibrate while connected**) and
  rings again when it goes; a mode you choose in between is left as it is.
- **Photos** (the tab at the top of the Phone app): the phone's photos and videos, newest first. Double-click
  opens one here; drag one, or a selection, into File Explorer to copy it there; **Save to Pictures** puts the
  selection in Pictures › Phone. Drop files on the page (or **Send to phone**) to put them in the phone's
  Download folder. A copy of several files shows a bar at the foot of the page ("Copying from the phone: 3 of
  12"), counting the files as each one ends.
- **Files** (the next tab): the phone's storage, folder by folder (**Hidden files** shows the rest). Double-click
  a folder to open it and a file to open it here; drag one into File Explorer to copy it there; drop files or
  folders on the page (or **Send here**) to put them in the folder shown. Each one's menu saves it to
  Downloads, renames or deletes it; deleting is for good, the phone has no bin for it. A copy of several files
  shows the same bar at the foot of the page.
- **A memory card or USB drive in the phone** shows in Files too. The line under the **Files** title starts with
  a button naming the storage shown (**Phone**, **SD card** or **USB drive**); choose it to switch between
  **Phone storage** and each card or drive, and the folder you are in follows it (› DCIM › Camera). Up stops at
  the top of each storage. The cards are looked for when the tab opens and when you read the phone again (the
  round arrow), never in the background; if the card you were in is taken out, Files goes back to the phone's
  storage. A card's top folder and its Android folder cannot be deleted.
- **Manage** (the next tab): every app on the phone with its version and size, **User** (the apps you
  installed), **System** (the phone's own) or **All**, by name or size. Open, Stop, Save APK and Uninstall are
  on each app's menu (right-click or the ... button); drag an app into File Explorer to save its APK there.
  Drop an APK on the page, or choose **Install**, to install it on the phone.
- **Several phones, one at a time:** pair as many phones as you like (**Add a phone** under the phone's name, or
  in Phone settings › Phones); one is connected at a time. Choose it with **Switch phone** under its name, in
  Phone settings › Phones, or in the notification-area flyout. Switching closes the first phone's windows and
  lets go of it, then connects the chosen one. A phone plugged in that already allows this computer is
  remembered, not taken into use.
- **The Phone switch** in the flyout switches the link: off closes the phone's windows, drops the connection
  (cable too) and stops looking for the phone, so nothing runs for it; on looks for it at once.
- **Reconnect:** a phone that is away is looked for by itself (soon, then every 15 s; every minute in Battery
  saver), by its Wi-Fi announcement and at its last address. The Phone app's **Reconnect** button, or
  `KitePhone reconnect`, tries at once and says so when the phone cannot be reached.

## Phone settings

Open **KiteOS Phone** and click **Phone settings**.

- **Connection:** the phone's name and how it is connected. **Disconnect** drops a Wi-Fi connection and closes
  its windows. **Connect by address** connects to a phone that is already paired, at the ip:port shown in
  Wireless debugging. **Use the cable when it is plugged in**, and **Carry on over Wi-Fi** to move from the
  cable to Wi-Fi so you can unplug it.
- **Turn off the phone's screen:** the phone's own screen goes dark while its apps are open here. The apps keep
  running and the windows keep working. This saves the phone's battery. From a terminal:
  `KitePhone set screen-off on`. With the companion 1.0.42 or newer the phone is dark anyway (see
  [When the phone is locked](#when-the-phone-is-locked)), and this matters only before its setup is finished.
- **Play the phone's sound here:** the phone's sound plays here for the whole connection. Turn it off to keep
  the sound on the phone. From a terminal: `KitePhone set sound off`.
- **Shared with this computer:** **Phone notifications**, **Share the clipboard** and **Vibrate while
  connected** (all on at first). Phone notifications needs the companion's notification access on the phone,
  which KiteOS Phone gives it over adb (and takes back when you switch this off).
- **On this computer:** **Start at sign-in** (KiteOS Phone waits in the notification area so the phone's apps
  are in Start as soon as it connects).
- **Read the app list again** and **Forget this phone**.

## When the phone is locked

While the computer is connected, the phone looks and behaves as usual: it goes dark after its own screen
timeout, the power button switches it off and on, and it is locked with your PIN, pattern or fingerprint. But it
never really sleeps: KiteOS Phone switches its screen off and keeps it awake underneath, because a sleeping phone
switches every display off and its apps' windows here would go black. This needs the companion 1.0.42 or newer
(KiteOS Phone installs it on the phone by itself) and its accessibility service on.

- **Double tap** the dark screen to show the lock screen, as the power button does (companion 1.0.43 or newer).
  A single tap, a long press or a swipe does nothing.

- **When the computer connects** the phone locks and goes dark at once.
- **The power button** on the dark phone shows the lock screen, as always; pressed again, or left alone until
  the screen timeout, it goes dark and locked again. Each time it goes dark the windows here pause for about half
  a second.
- **The phone's own screen** in a window here shows the lock screen and works while the phone stays dark.
- **A protected video** moved to the phone lights its screen; it goes dark again when the video comes back here.
- **When the computer goes away** the phone goes to sleep for real, locked.

**After the phone restarts, unlock it once.** Until the first unlock Android runs no ordinary app, so a window
would stay empty. KiteOS Phone tells you when that is the case.

## Battery

- **Computer:** while a phone is paired, KiteOS Phone and adb wait for it in the notification area (no polling:
  adb reports changes). With **Phone** off nothing waits: adb is stopped after a few idle minutes. While the
  phone is connected three idle processes wait for its notifications and the two clipboards (no polling: each
  is told when something changes). Each open window costs about as much as a video playing. In Battery saver
  the windows stream at 2 Mbit/s and at most 30 frames a second (unless you choose a frame rate yourself).
- **Phone:** each open window encodes video, and the screen stays awake while windows are open. The
  notification listener and the clipboard bridge only wait. Turn on **Turn off the phone's screen** to save
  the phone's battery.

## Known limits

- One phone connected at a time (several can be paired).
- Android Studio's own adb takes a USB phone away from KiteOS Phone while it runs (KiteOS Phone's adb uses its
  own port, 5039, so Wi-Fi phones are not disturbed).
- The phone's power button puts it to sleep, and the windows go black until you wake it.
- Notifications that arrived while KiteOS Phone was not running cannot be acted on from Windows' notification
  centre after it starts again; they are cleared when it starts (and those still on the phone come back quietly
  when it connects).
- Windows does not always tell KiteOS Phone when a phone notification is cleared in its notification centre
  (closing a pop-up is told): one cleared there may stay on the phone, and in its app's badge, until it goes
  from the phone.
- Back's check (that the app still shows) works in KiteOS Phone's own windows, not in scrcpy's
  (`KITE_PHONE_SCRCPY=1`).
