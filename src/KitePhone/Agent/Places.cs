// Where the agent keeps things: the same layout as Core/Paths.cs, but under a root that tests can choose
// (Paths.Home is fixed for the life of the process). Places.Default is exactly Paths.
using KitePhone.Core;

namespace KitePhone.Agent;

internal sealed class Places(string home)
{
    public static Places Default { get; } = new(Paths.Home);

    public string Home { get; } = home;
    public string SettingsFile => Path.Combine(Home, "settings.json");
    public string FitFile => Path.Combine(Home, "phone-fit.txt");
    public string StateDir => Path.Combine(Home, "state");
    public string PhonesFile => Path.Combine(StateDir, "phones.json");
    public string PhoneStateDir(string phoneId) => Path.Combine(StateDir, phoneId);
    public string AppsFile(string phoneId) => Path.Combine(StateDir, phoneId, "apps.json");
    public string IconsDir(string phoneId) => Path.Combine(Home, "icons", phoneId);
    public string IconFile(string phoneId, string package) => Path.Combine(IconsDir(phoneId), package + ".png");
    public string IcoFile(string phoneId, string package) => Path.Combine(IconsDir(phoneId), package + ".ico");
    public string WallpaperFile(string phoneId) => Path.Combine(Home, "wallpaper", phoneId + ".jpg");
    public string CacheDir => Path.Combine(Home, "cache");
    public string Cache(params string[] parts) => Path.Combine([CacheDir, .. parts]);
    public string NotesDir => Path.Combine(Home, "notes");
    public string LogFile => Path.Combine(Home, "kitephone.log");
}

/// <summary>A small log of what went wrong in the background (KiteOS logs to the journal).</summary>
internal static class AgentLog
{
    static readonly object Gate = new();
    public static string? File { get; set; }

    public static void Write(string text)
    {
        var file = File;
        if (file is null)
            return;
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var info = new FileInfo(file);
                if (info.Exists && info.Length > 1024 * 1024)
                    info.Delete();
                System.IO.File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
