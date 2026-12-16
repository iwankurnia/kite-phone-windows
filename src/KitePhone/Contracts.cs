// The seams between the three parts of KiteOS Phone for Windows. Each part is built against these only:
//
//   Agent/   (the agent: adb, pairing, phones, sessions, extras, pipe + CLI)   implements IPhoneAgent
//   Win/     (Windows integration: app frames, Start shortcuts, toasts, tray, clipboard, power, keys)
//            implements IAppFrames, IShellLinks, INotifier, IClipboardHost, IPowerInfo, ITray
//   UI/      (the Phone window: Phone Link layout, pairing, Apps/Photos/Files/Manage, settings)
//            uses IPhoneAgent (and ILibrary for Photos/Files/Manage)
//
// Threading (as KiteOS's GLib main loop): everything here is called and raised on the WPF UI thread.
// The agent does blocking adb work on Task.Run and posts results back with the dispatcher. Events fire on
// the UI thread. Methods that would block return Task.
using KitePhone.Core;

namespace KitePhone;

/// <summary>The agent: KiteOS's org.kiteos.Phone1 (docs/linux-inventory.md §2), one method per D-Bus method.
/// Failures throw PhoneError (same names as the D-Bus errors) or report through Message.</summary>
public interface IPhoneAgent
{
    /// <summary>State changed: re-read State (D-Bus Changed()).</summary>
    event Action? Changed;
    /// <summary>kind: info | error | paired (text = the phone's name for paired).</summary>
    event Action<string, string>? Message;

    AgentState State { get; }
    /// <summary>Resets the idle timer (the resident instance never exits while the tray icon is shown,
    /// but the adb server and watchers follow the same rules as KiteOS).</summary>
    void Ping();

    Task<string> StartPairingAsync();            // returns the QR payload WIFI:T:ADB;S:...;P:...;;
    void CancelPairing();
    Task PairWithCodeAsync(string address, string code);
    Task ConnectAddressAsync(string address);
    IReadOnlyList<AppEntry> ListApps(string phoneId);
    void RefreshApps(string phoneId);
    Task LaunchAppAsync(string phoneId, string package);
    void CloseApp(string phoneId, string package);
    void Forget(string phoneId);
    void Disconnect(string phoneId);
    void SetSetting(string name, bool value);
    /// <summary>Picture quality: what app windows open at from now on, 0 (Automatic) or a step of
    /// ServerArgs.QualitySteps (KiteOS SetSetting "quality"); BadSetting for anything else.</summary>
    void SetQuality(int quality);
    /// <summary>Maximum frame rate of the app windows opened from now on: 0 (Automatic) or one of
    /// PhoneSettings.FpsChoices (KiteOS SetSetting "max_fps"); BadSetting for anything else.</summary>
    void SetMaxFps(int fps);
    /// <summary>Cached status (10 s fresh); a background read is started when older. Null until first read.</summary>
    PhoneStatus? GetPhoneStatus(string phoneId);
    void Reconnect(string phoneId);
    /// <summary>Tray › Restart the connection: adb's server stops and starts again, and the phone is looked for
    /// anew (open phone windows close with it).</summary>
    void RestartConnection();
    Task SwitchToWifiAsync(string phoneId);
    Task MirrorScreenAsync(string phoneId);
    void MediaKey(string phoneId, string key);   // play-pause | next | previous
    string ToggleFit(string phoneId, string package);  // returns "window" | "phone"
    void QualityMenu(string phoneId, string package);  // the window's picture quality menu (our own picture only)
    void SetRinger(string phoneId, string mode);  // normal | vibrate | silent
    void SetVolume(string phoneId, int level);    // the media volume, 0..PhoneStatus.VolumeMax
    void SetActivePhone(string phoneId);

    /// <summary>Photos / Files / Manage for the connected phone (KiteOS library.py + pages.py back ends).</summary>
    ILibrary Library { get; }

    /// <summary>Windows only: undo everything outside the portable folder (Start folder, Run key, toast
    /// registration, AppData) after closing all windows; the tray offers it as "Remove from this computer".</summary>
    Task RemoveFromThisComputerAsync(bool keepPairings);
}

/// <summary>Phone media, storage and packages (companion content URIs + adb pull/push/shell; library.py).</summary>
public interface ILibrary
{
    Task<MediaPage> MediaAsync(string phoneId, int offset, int count, CancellationToken ct = default);
    /// <summary>JPEG thumbnail paths in the cache, keyed by item key ("i&lt;id&gt;" / "v&lt;id&gt;").</summary>
    Task<IReadOnlyDictionary<string, string>> ThumbsAsync(string phoneId, IReadOnlyList<MediaItem> items, CancellationToken ct = default);
    Task<IReadOnlyList<PhoneFile>> ListAsync(string phoneId, string folder, bool hidden, CancellationToken ct = default);
    /// <summary>The phone's mounted memory cards and USB drives (none when it cannot say).</summary>
    Task<IReadOnlyList<PhoneVolume>> VolumesAsync(string phoneId, CancellationToken ct = default);
    Task<IReadOnlyList<PackageInfo>> PackagesAsync(string phoneId, CancellationToken ct = default);
    /// <summary>Copies phone paths into a local folder; returns the local paths. Progress 0..1.</summary>
    Task<IReadOnlyList<string>> PullAsync(string phoneId, IReadOnlyList<string> phonePaths, string localFolder,
        IProgress<double>? progress = null, CancellationToken ct = default);
    Task PushAsync(string phoneId, IReadOnlyList<string> localPaths, string phoneFolder,
        IProgress<double>? progress = null, CancellationToken ct = default);
    Task DeleteAsync(string phoneId, IReadOnlyList<string> phonePaths);
    Task RenameAsync(string phoneId, string phonePath, string newName);
    Task NewFolderAsync(string phoneId, string parent, string name);
    /// <summary>Pulls the APK (a folder of parts for split APKs) into localFolder; returns the path made.</summary>
    Task<string> SaveApkAsync(string phoneId, PackageInfo app, string localFolder, CancellationToken ct = default);
    Task InstallAsync(string phoneId, IReadOnlyList<string> apkPaths, IProgress<double>? progress = null);
    Task UninstallAsync(string phoneId, string package);
    Task StopAsync(string phoneId, string package);
    /// <summary>Pulls into the cache and opens with the Windows default app.</summary>
    Task OpenAsync(string phoneId, string phonePath);
}

public sealed record MediaItem(string Key, long Id, string Kind, string Name, string Mime, long Size, long Taken,
    int Width, int Height, long Duration, string Path, string Album);
public sealed record MediaPage(int Total, int Offset, IReadOnlyList<MediaItem> Items);
/// <summary>A memory card (Card) or USB drive in the phone: its folder (/storage/&lt;id&gt;) and its name ("SD card").</summary>
public sealed record PhoneVolume(string Path, string Name, bool Card);
public sealed record PhoneFile(string Path, string Name, bool IsFolder, long Size, long Modified);
public sealed record PackageInfo(string Package, string Label, string Version, long Code, bool System,
    bool UpdatedSystem, bool Enabled, bool Launchable, long Installed, long Updated, string Apk,
    IReadOnlyList<string> Parts, string IconHash, long AppBytes, long DataBytes, long CacheBytes, string Icon);

// ------------------------------------------------------------------------------------------------------
// Windows integration (Win/), used by the agent.

/// <summary>One frame window per phone app (or the phone's own screen): our title bar (Back, Fit, Full
/// screen, minimise, maximise, close), its own taskbar button and icon (AppUserModelID), a splash with the
/// app's icon and a spinner until scrcpy's window is adopted into it (KiteOS kite-phone-splash + kite-decor).</summary>
public interface IAppFrames
{
    IAppFrame Open(AppFrameRequest request);
    /// <summary>The usable screen for sizing a new display: work area of the monitor the next frame opens on,
    /// in physical pixels, and its scale (1.0 = 96 dpi). KiteOS sessions.screen() / wlr-randr.</summary>
    (int Width, int Height, double Scale) Screen();
}

public sealed record AppFrameRequest(
    string AppId,            // Paths.AppIdFor(...) or Paths.ScreenAppId(...)
    string Title,            // the app's label (or the phone's name for its screen)
    string IconPng,          // 128 px PNG or "" for the generic phone icon
    int ClientWidth,         // wanted client size of the picture area, physical pixels
    int ClientHeight,
    bool ShowFit,            // false for the phone's own screen
    bool FitIsPhone,         // current fit: true = the phone's own size, false = follow the window
    string RelaunchCommand,  // command line Windows uses when the taskbar button is pinned and clicked
    int Quality = 0,         // picture quality in per cent (ServerArgs.QualitySteps); the quality button shows
                             // with our own picture only
    int SplashFps = 30,      // the launch splash's frame rate (SplashLook.FrameRate: 15 in Battery saver)
    bool AtSide = false);    // opens at the bottom right (SideCard): an app's window, not the phone's own screen

public interface IAppFrame
{
    string AppId { get; }
    /// <summary>Takes scrcpy's top-level window (found by process id) into the frame and hides the splash.</summary>
    void Adopt(IntPtr scrcpyWindow);
    /// <summary>Shows our own stream in the frame (GPU picture, our input) in place of scrcpy's window; the splash
    /// goes when the first picture is on the screen.</summary>
    void Attach(KitePhone.Stream.IPhoneStream stream);
    void Activate();
    /// <summary>Closes the frame (the agent ends scrcpy itself).</summary>
    void Close();
    bool IsOpen { get; }
    void SetFit(bool fitIsPhone);
    /// <summary>Opens the title bar's picture quality menu (KitePhone.exe quality); our own picture only.</summary>
    void ShowQualityMenu();
    /// <summary>The picture area changed size (physical pixels): the agent may resize a following display.</summary>
    event Action<int, int>? Resized;
    /// <summary>Back went to the phone: the title bar's Back, and with our own picture also a right click or Escape let
    /// go in it (the agent then checks once that the app is still shown, Streaming.BackCheck).</summary>
    event Action? BackPressed;
    event Action? FitPressed;
    /// <summary>A step was chosen in the picture quality menu (per cent, not the current one): the agent reopens
    /// the window at it (KiteOS session_line QUALITY).</summary>
    event Action<int>? QualityChosen;
    /// <summary>Ctrl+Up / Ctrl+Down while this frame is active: one wheel notch (true = up), already sent
    /// over the picture (PhoneKeymap).</summary>
    event Action<bool>? ScrollKey;
    /// <summary>The person closed the frame (title-bar ×, Alt+F4, taskbar). Not raised by Close().</summary>
    event Action? ClosedByUser;
}

/// <summary>Start menu shortcuts (KiteOS: phone.&lt;id&gt;.&lt;pkg&gt;.desktop launchers, only while connected).</summary>
public interface IShellLinks
{
    /// <summary>"KiteOS Phone" shortcut to the exe (AUMID Paths.AppId, also needed for toasts).</summary>
    void EnsureAppShortcut();
    /// <summary>Writes "Apps on &lt;phoneName&gt;" shortcuts (one per app plus "Phone screen"), each
    /// `KitePhone.exe launch &lt;id&gt; &lt;pkg&gt;` with the app's .ico and AUMID; removes ones no longer listed.</summary>
    void SetLaunchers(string phoneId, string phoneName, IReadOnlyList<AppEntry> apps);
    void RemoveLaunchers(string phoneId);
    /// <summary>Removes the whole Start folder (RemoveFromThisComputer).</summary>
    void RemoveAll();
    /// <summary>Makes (or reuses) Paths.IcoFile from the PNG; returns the .ico path.</summary>
    string IcoFor(string phoneId, string package, string pngPath);
}

/// <summary>Toasts (KiteOS: org.freedesktop.Notifications, notify-send).</summary>
public interface INotifier
{
    /// <summary>An agent message (KiteOS notify-send -a Phone).</summary>
    void Notify(string text);
    /// <summary>A phone notification: sender = app name, icon = app PNG, picture = sender picture PNG or "",
    /// buttons = up to 3 (index, title). Same key replaces. QUIET: one already in the phone's tray when it connected
    /// (companion 1.0.44 "earlier"): into the notification centre only, no pop-up and no sound, at WHEN (the
    /// phone's time, ms since 1970; 0 = unknown).</summary>
    void ShowPhoneNotification(string key, string phoneId, string package, string app, string title, string text,
        string iconPng, string picturePng, IReadOnlyList<(int Index, string Title)> buttons, bool quiet = false,
        long when = 0);
    void RemovePhoneNotification(string key);
    void RemoveAllPhoneNotifications();
    /// <summary>A click on the body (Open).</summary>
    event Action<string>? Activated;
    /// <summary>A button: key, index.</summary>
    event Action<string, int>? ButtonPressed;
    /// <summary>The person dismissed it (KiteOS NotificationClosed reason 2).</summary>
    event Action<string>? Dismissed;
}

/// <summary>The Windows clipboard (KiteOS wl-copy / wl-paste --watch).</summary>
public interface IClipboardHost
{
    /// <summary>Text copied on this computer. Not raised for copies marked
    /// ExcludeClipboardContentFromMonitorProcessing / CanIncludeInClipboardHistory=0 (password managers),
    /// nor for text set by SetText, nor for the clipboard's contents at Start().</summary>
    event Action<string>? Copied;
    void Start();
    void Stop();
    void SetText(string text);
}

/// <summary>KiteOS /run/kite/power: full | ac | balanced | saving (Battery saver = saving; on mains = ac).</summary>
public interface IPowerInfo
{
    string Mode { get; }
    event Action? Changed;
}

/// <summary>The notification-area icon and its flyout: KiteOS's taskbar pill (phonelink.py) and Quick
/// settings (PhoneCard, Phone tile, PhonesPage). Built on IPhoneAgent; opens the Phone window.</summary>
public interface ITray
{
    void Show();
    void Hide();
}

/// <summary>Start in the tray at sign-in: HKCU\Software\Microsoft\Windows\CurrentVersion\Run\KiteOS Phone =
/// "&lt;exe&gt;" --tray (KiteOS: XDG autostart `phonectl start`, only when a phone is paired).</summary>
public interface IAutostart
{
    bool IsOn { get; }
    void Set(bool on);
}
