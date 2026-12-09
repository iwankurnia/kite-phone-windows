// Where KiteOS Phone for Windows keeps things. KiteOS paths (docs/linux-inventory.md §5.2) on the left.
namespace KitePhone.Core;

public static class Paths
{
    /// <summary>Overridable for tests: KITE_PHONE_HOME replaces %LOCALAPPDATA%\KitePhone.</summary>
    public static string Home { get; } = Environment.GetEnvironmentVariable("KITE_PHONE_HOME") is { Length: > 0 } h
        ? h : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KitePhone");

    /// <summary>~/.config/kite/phone.json</summary>
    public static string SettingsFile => Path.Combine(Home, "settings.json");
    /// <summary>~/.config/kite/phone-fit (one package per line: apps kept at the phone's own size)</summary>
    public static string FitFile => Path.Combine(Home, "phone-fit.txt");
    /// <summary>~/.local/state/kite/phone (phones.json, &lt;id&gt;/apps.json)</summary>
    public static string StateDir => Path.Combine(Home, "state");
    public static string PhonesFile => Path.Combine(StateDir, "phones.json");
    public static string AppsFile(string phoneId) => Path.Combine(StateDir, phoneId, "apps.json");
    /// <summary>~/.local/share/kite/phone/icons/&lt;id&gt;/&lt;pkg&gt;.png</summary>
    public static string IconsDir(string phoneId) => Path.Combine(Home, "icons", phoneId);
    public static string IconFile(string phoneId, string package) => Path.Combine(IconsDir(phoneId), package + ".png");
    /// <summary>Windows: the same icon as .ico for Start shortcuts and app frames.</summary>
    public static string IcoFile(string phoneId, string package) => Path.Combine(IconsDir(phoneId), package + ".ico");
    /// <summary>~/.local/share/kite/phone/wallpaper/&lt;id&gt;.jpg</summary>
    public static string WallpaperFile(string phoneId) => Path.Combine(Home, "wallpaper", phoneId + ".jpg");
    /// <summary>~/.cache/kite/phone (thumbs, files, browse, apks)</summary>
    public static string CacheDir => Path.Combine(Home, "cache");
    /// <summary>$XDG_RUNTIME_DIR/kite/phone-notes (notification pictures)</summary>
    public static string NotesDir => Path.Combine(Home, "notes");
    public static string LogFile => Path.Combine(Home, "kitephone.log");

    /// <summary>The portable folder: KitePhone.exe and tools\ beside it. KITE_PHONE_TOOLS overrides tools\.</summary>
    public static string AppDir { get; } = AppContext.BaseDirectory;
    public static string ToolsDir { get; } = Environment.GetEnvironmentVariable("KITE_PHONE_TOOLS") is { Length: > 0 } t
        ? t : Path.Combine(AppDir, "tools");
    public static string Adb => Path.Combine(ToolsDir, "adb.exe");
    public static string Scrcpy => Path.Combine(ToolsDir, "scrcpy.exe");
    public static string ScrcpyServer => Path.Combine(ToolsDir, "scrcpy-server");
    /// <summary>KITE_PHONE_COMPANION overrides it, as on KiteOS.</summary>
    public static string CompanionApk => Environment.GetEnvironmentVariable("KITE_PHONE_COMPANION") is { Length: > 0 } c
        ? c : Path.Combine(ToolsDir, "kite-phone-companion.apk");

    /// <summary>Per-user Start menu folder written while phones are connected (Win/Shell).</summary>
    public static string StartMenuDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), "KiteOS Phone");

    /// <summary>Named pipe the resident instance listens on (CLI and Start shortcuts talk to it).</summary>
    public static string PipeName => "KiteOS.Phone." + Environment.UserName;

    /// <summary>AppUserModelIDs: the Phone app, and one per phone app so each window has its own taskbar
    /// button, icon and pin (KiteOS: SDL_APP_ID phone.&lt;id&gt;.&lt;pkg&gt; + .desktop).</summary>
    public const string AppId = "KiteOS.Phone";
    public static string AppIdFor(string phoneId, string package) => $"KiteOS.Phone.{phoneId}.{package}";
    public static string ScreenAppId(string phoneId) => $"KiteOS.Phone.{phoneId}.screen";
}
