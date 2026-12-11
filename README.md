# KiteOS Phone for Windows

Your Android phone's apps as windows on Windows: each app gets its own window, taskbar button and Start entry,
with the phone's sound, notifications, clipboard, photos, files and app management. It is the Windows edition of
[KiteOS](https://github.com/iwankurnia/kite-os)'s KiteOS Phone, ported feature for feature, and uses the same
companion app on the phone ([kite-phone-companion](https://github.com/iwankurnia/kite-phone-companion)).
Underneath it is [scrcpy](https://github.com/Genymobile/scrcpy)'s server over adb: the app windows use our own
client for it (the picture decoded on the GPU by Windows, our own touch, keys, touchpad scrolling and mapped keys),
and scrcpy itself carries the phone's sound. Nothing goes through the internet.

Portable: unzip a release anywhere and run `KitePhone.exe`. The user guide is [docs/USING.md](docs/USING.md).

## Build

Windows with the .NET 10 SDK:

```powershell
.\build.ps1          # tests, fetches the pinned tools (checked by SHA-256), publishes, zips into out\
```

- `src/KitePhone/`: the app. `Contracts.cs` holds the seams between the parts: `Agent/` (adb, pairing, phones,
  sessions, extras, library, the pipe and CLI; KiteOS's kite-phoned and phonectl), `Win/` (app frames, Start
  shortcuts, toasts, clipboard, power, tray; KiteOS's compositor and shell parts) and `UI/` (the Phone window).
- `tests/KitePhone.Tests/`: `dotnet run --project tests/KitePhone.Tests`, ports of KiteOS's phone tests with the
  same real-phone fixtures.
- `tools/tools.conf`: the pinned scrcpy and companion releases. `tools/fetch-tools.ps1` lays them out.
- `docs/linux-inventory.md`: what KiteOS Phone does, feature by feature, the map this port follows.
- Environment for testing: `KITE_PHONE_HOME` (data folder), `KITE_PHONE_TOOLS` (tools folder),
  `KITE_PHONE_SOFTWARE_RENDER=1` (software drawing, for VMs and window captures), `KITE_PHONE_KEEP_ADB=1`,
  `KITE_PHONE_SCRCPY=1` (app windows show scrcpy.exe's own window again, as before 1.1).
- Touchpad scrolling can be tuned in `%LOCALAPPDATA%\KitePhone\scroll.ini` (`speed`, `glide`, `glide_from`,
  `glide_time`); mapped keys are kept per app in `%LOCALAPPDATA%\KitePhone\keys\<package>.json`.

## Releases

Write `docs/release-notes/v<version>.md`, raise `<Version>` in `src/KitePhone/KitePhone.csproj`, tag `v<version>`
and push the tag: GitHub Actions builds and publishes the zip.

MIT licence; the tools folder carries scrcpy (Apache 2.0) and Google's adb.
