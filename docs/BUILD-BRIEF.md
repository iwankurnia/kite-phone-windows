# KiteOS Phone for Windows: build brief (shared by every builder)

KiteOS Phone (`kite-phone` 1.2.3) is KiteOS's opt-in package that shows an Android phone's apps as desktop
windows through scrcpy and adb, plus pairing, notifications, clipboard, photos, files, app management, a tray
pill and Quick settings. This repo ports **all of it** to Windows as one portable app.

- What KiteOS does, feature by feature, with file and function names: `docs/linux-inventory.md`. Read it fully.
- The Linux source, to port behaviour and constants exactly (read-only, do not edit):
  `kite-os/packages/kite-phone/usr/lib/kite/phone/`
  (`kitephone\*.py`, `kite-phone` GTK app, `kite-phone-splash`), `...\packages\kite-phone\usr\bin\phonectl`,
  the shell parts in `...\packages\kite-shell\usr\lib\kite\shell\kiteshell\` (`phonelink.py`, `quick.py`,
  `start.py`), the compositor parts in `...\compositor\kite-wayfire\` (`kite-decor`, `kite-phone-keys.cpp`),
  the tests with real-phone fixtures in `...\tests\shell\test_phone_*.py`, and the user guide
  `...\docs\phone\USING.md`.

## Decisions already made (do not reopen)

- **WPF on .NET 10**, `net10.0-windows10.0.19041.0`, self-contained single-file `KitePhone.exe` (see
  `src/KitePhone/KitePhone.csproj`). WinForms only for `NotifyIcon`. Windows 11 Fluent look
  (`Application.ThemeMode = System` is set by the composition root; use theme resources, not hard-coded colours).
- **No new NuGet packages.** Only what the SDK and the Windows SDK projection (`Windows.*` WinRT APIs, already
  restored) give. Write small things yourself (QR encoder, ICO writer, JSON with System.Text.Json).
- **Portable**: the exe runs from any folder with `tools\` beside it (adb.exe + DLLs, scrcpy.exe + DLLs,
  scrcpy-server, kite-phone-companion.apk). Data lives in `%LOCALAPPDATA%\KitePhone` (`Core/Paths.cs`).
  It may write: per-user Start menu folder `KiteOS Phone` (app shortcut + "Apps on <phone>" shortcuts while
  connected), toasts, HKCU Run for start at sign-in. "Remove from this computer" undoes all of it.
- **App windows**: our own WPF frame per phone app with our title bar (Back, Fit, Full screen, minimise,
  maximise, close), its own taskbar button and icon (per-window AppUserModelID), a splash (icon, name, spinner)
  until scrcpy's window is taken in with SetParent. Spike result (2026-12-09, emulator API 37): scrcpy 5.0.1's
  SDL3 window (class `SDL_app`, found by process id with EnumWindows) re-parents into a WinForms panel and keeps
  rendering; styles changed to WS_CHILD; a posted left click reached the phone.
- **adb**: the bundled adb with its own server on port **5039** (`ANDROID_ADB_SERVER_PORT`), as KiteOS.
- **One resident process**: the first `KitePhone.exe` owns the agent, tray, frames and Phone window; later
  invocations (`KitePhone.exe launch <id> <pkg>` from Start shortcuts, CLI commands) talk to it over a named
  pipe (`Paths.PipeName`) and exit.

## The seams

`src/KitePhone/Contracts.cs` (interfaces) and `src/KitePhone/Core/Models.cs`, `Core/Paths.cs`,
`Core/GlobalUsings.cs`. You may **not** change these files. If a seam is truly missing, add what you need in your
own folder and say so in your report; the integrator will reconcile. Threading rule is at the top of
Contracts.cs: UI-thread API, blocking work on Task.Run, events raised on the UI thread.

Parts and owners (each builder writes only in its own folder):

| Folder | Builds | Implements |
|---|---|---|
| `src/KitePhone/Agent/` | the agent + pipe + CLI + Library | `IPhoneAgent`, `ILibrary` |
| `src/KitePhone/Win/` | Windows integration | `IAppFrames`/`IAppFrame`, `IShellLinks`, `INotifier`, `IClipboardHost`, `IPowerInfo`, `ITray`, `IAutostart` |
| `src/KitePhone/UI/` | the Phone window | uses `IPhoneAgent` |

The integrator (not you) writes `Program.cs`, `App.xaml`, the composition root, tools fetching, packaging and
CI. Do not create those in `src/KitePhone/`.

## Building your part on its own

The other parts are being written at the same time, so do not build `src/KitePhone/KitePhone.csproj`.
Make a check project `build/<part>/<Part>Check.csproj` (`<part>` = agent, win or ui) that compiles only
`../../src/KitePhone/Contracts.cs`, `../../src/KitePhone/Core/**/*.cs` and your folder, plus any fakes or a
demo `Main` you keep under `build/<part>/`. Copy the property group of `KitePhone.csproj` (target, UseWPF,
UseWindowsForms, Nullable, ImplicitUsings, the two `<Using Remove>` lines, RuntimeIdentifier win-x64), set
`EnableDefaultCompileItems` false, and do not set PublishSingleFile there. Build with
`dotnet build build/<part>/<Part>Check.csproj -nologo -v q`. Zero warnings in your folder is the bar
(nullable on).

## Shared machine resources (important)

- An Android emulator (`emulator-5554`, Android 17 / API 37) is running and attached to the adb server on port
  5039. Tools: `tools\scrcpy\scrcpy-win64-v5.0.1\` (adb.exe, scrcpy.exe, scrcpy-server) and
  `tools\dl\kite-phone-companion-1.0.32.apk`. Set `ANDROID_ADB_SERVER_PORT=5039` and use that adb.
  **Never** run `adb kill-server`, never stop or restart the emulator, never uninstall apps or change phone
  settings beyond what a test needs and undo it. Another builder uses the same emulator at the same time.
- Close every process you start (scrcpy, test windows, demo exes) before you finish, and list in your report
  anything left running.
- Screenshots: capture only your own window (PrintWindow, see `build/winshot.ps1`), never the whole screen:
  the person's own windows are on it. Delete screenshots when done.
- Do not install anything, do not download anything, do not touch git (no commits, no branches).
- Do not move the mouse or type into the real desktop with SendInput; post window messages to your own
  windows instead.

## Style

- British English in UI text, comments and docs (colour, behaviour, licence, organise); code identifiers in
  American English. Keep KiteOS's wording for user-visible messages (copy them from the Python), changing only
  Linux-specific phrases (e.g. "Quick settings" → "the KiteOS Phone icon in the notification area").
- Battery first (KiteOS rule): events not polling; poll only where KiteOS does, with its intervals; nothing runs
  while not needed. Port the timing constants exactly.
- Port behaviour, constants, parsers and messages faithfully; keep a comment naming the KiteOS function each
  piece comes from (`// KiteOS sessions.stream_profile`).
- Validate everything that comes from the phone (package names, ids, paths: `registry.PKG_RE`, `ID_RE`,
  `phone_path_ok`, `library.safe_name`) and quote every value put into an adb shell command (port
  `shlex.quote`). Never build a command line by string concatenation without quoting (use
  `ProcessStartInfo.ArgumentList`).

## Your report

Files written, what works and how you verified it (with what you actually ran), what is not done or not
verified, anything you added outside the seams, and anything left running.
