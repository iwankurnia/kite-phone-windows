// Start menu shortcuts (KiteOS: org.kiteos.Phone.desktop, and the phone.<id>.<pkg>.desktop launchers written
// only while the phone is connected, sessions.write_desktop / desktop_entry / screen_entry). On Windows:
// the per-user Start menu folder "KiteOS Phone" with "KiteOS Phone.lnk" and a subfolder "Apps on <phone>"
// with one shortcut per app plus "Phone screen", each with the app's .ico and its AppUserModelID, so the
// app's window groups under it on the taskbar and pins with its own icon.
using System.Text.RegularExpressions;
using KitePhone.Core;

namespace KitePhone.Win;

public sealed partial class ShellLinks : IShellLinks
{
    const string AppShortcut = "KiteOS Phone.lnk";
    const string AppsPrefix = "Apps on ";
    const string ScreenName = "Phone screen";       // sessions.screen_entry Name

    [GeneratedRegex("^[a-z0-9]{1,16}$")] private static partial Regex IdRe();                       // registry.ID_RE
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+$")] private static partial Regex PkgRe(); // registry.PKG_RE

    static string Exe => Environment.ProcessPath ?? Path.Combine(Paths.AppDir, "KitePhone.exe");

    public void EnsureAppShortcut()
    {
        try
        {
            Directory.CreateDirectory(Paths.StartMenuDir);
            var path = Path.Combine(Paths.StartMenuDir, AppShortcut);
            var now = File.Exists(path) ? ShellInterop.ReadShortcut(path) : null;
            // rewritten when the portable folder moved (or the shortcut was changed)
            if (now is { } n && string.Equals(n.Target, Exe, StringComparison.OrdinalIgnoreCase) && n.Arguments == ""
                && n.AppId == Paths.AppId)
                return;
            ShellInterop.WriteShortcut(path, Exe, "", null, "Your phone's apps on this computer", Paths.AppId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Trace.WriteLine("KiteOS Phone: Start shortcut: " + e.Message);
        }
    }

    public void SetLaunchers(string phoneId, string phoneName, IReadOnlyList<AppEntry> apps)
    {
        if (!IdRe().IsMatch(phoneId))
            return;
        try
        {
            EnsureAppShortcut();
            var folderName = SafeName(AppsPrefix + Clean(phoneName, "Phone"), AppsPrefix + "Phone");
            var folder = Path.Combine(Paths.StartMenuDir, folderName);
            // the phone renamed: its old folder goes
            foreach (var old in FoldersOf(phoneId))
                if (!string.Equals(old, folder, StringComparison.OrdinalIgnoreCase))
                    TryDelete(old);
            Directory.CreateDirectory(folder);

            // name -> (arguments, icon, app id); a label used twice gets its package added
            var want = new Dictionary<string, (string Args, string Icon, string AppId, string Desc)>(StringComparer.OrdinalIgnoreCase);
            var name = Clean(phoneName, "Phone");
            foreach (var app in apps)
            {
                if (!PkgRe().IsMatch(app.Package))
                    continue;
                var label = Clean(app.Label, app.Package);
                var file = SafeName(label, app.Package);
                if (want.ContainsKey(file))
                    file = SafeName($"{label} ({app.Package})", app.Package);
                if (want.ContainsKey(file))
                    continue;
                var ico = IcoFor(phoneId, app.Package, app.Icon);
                want[file] = ($"launch {phoneId} {app.Package}", ico, Paths.AppIdFor(phoneId, app.Package),
                    $"{label} on {name}");                          // desktop_entry Comment
            }
            if (!want.ContainsKey(ScreenName))
                want[ScreenName] = ($"screen {phoneId}", ScreenIco(phoneId), Paths.ScreenAppId(phoneId),
                    $"{name}'s own screen, here");                  // screen_entry Comment

            foreach (var lnk in Directory.EnumerateFiles(folder, "*.lnk"))
                if (!want.ContainsKey(Path.GetFileNameWithoutExtension(lnk)))
                    TryDeleteFile(lnk);
            foreach (var (file, w) in want)
            {
                var path = Path.Combine(folder, file + ".lnk");
                if (File.Exists(path) && ShellInterop.ReadShortcut(path) is { } now
                    && string.Equals(now.Target, Exe, StringComparison.OrdinalIgnoreCase) && now.Arguments == w.Args
                    && string.Equals(now.Icon, w.Icon, StringComparison.OrdinalIgnoreCase) && now.AppId == w.AppId)
                    continue;
                ShellInterop.WriteShortcut(path, Exe, w.Args, w.Icon == "" ? null : w.Icon, w.Desc, w.AppId);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Trace.WriteLine("KiteOS Phone: launchers: " + e.Message);
        }
    }

    public void RemoveLaunchers(string phoneId)
    {
        foreach (var folder in FoldersOf(phoneId))
            TryDelete(folder);
    }

    public void RemoveAll() => TryDelete(Paths.StartMenuDir);

    public string IcoFor(string phoneId, string package, string pngPath)
    {
        if (!IdRe().IsMatch(phoneId) || !PkgRe().IsMatch(package))
            return Images.GenericPhoneIco();
        return Images.IcoFrom(pngPath, Paths.IcoFile(phoneId, package));
    }

    static string ScreenIco(string phoneId) => Images.GenericPhoneIco();

    /// <summary>The "Apps on ..." folders whose shortcuts launch PHONEID's apps (found by their arguments,
    /// so a renamed phone's folder is found too).</summary>
    static List<string> FoldersOf(string phoneId)
    {
        var found = new List<string>();
        if (!Directory.Exists(Paths.StartMenuDir))
            return found;
        foreach (var dir in Directory.EnumerateDirectories(Paths.StartMenuDir, AppsPrefix + "*"))
        {
            foreach (var lnk in Directory.EnumerateFiles(dir, "*.lnk"))
            {
                var args = ShellInterop.ReadShortcut(lnk)?.Arguments.Split(' ');
                if (args is { Length: >= 2 } && args[0] is "launch" or "screen")
                {
                    if (args[1] == phoneId)
                        found.Add(dir);
                    break;
                }
            }
        }
        return found;
    }

    /// <summary>registry.clean_text: no control characters, single spaces, trimmed, at most 80.</summary>
    static string Clean(string? text, string fallback)
    {
        var t = Regex.Replace(text ?? "", @"[\x00-\x1f\x7f]", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        if (t.Length > 80)
            t = t[..80];
        return t == "" ? fallback : t;
    }

    /// <summary>A label as one file name (library.safe_name, plus Windows' own rules).</summary>
    static string SafeName(string name, string fallback)
    {
        var s = Regex.Replace(name, @"[\\/:*?""<>|\x00-\x1f]", "_").Trim().TrimEnd('.', ' ');
        var stem = s.Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || Regex.IsMatch(stem, "^(COM|LPT)[0-9]$"))
            s = "_" + s;
        return s is "" or "." or ".." ? fallback : s;
    }

    static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine("KiteOS Phone: remove " + dir + ": " + e.Message);
        }
    }

    static void TryDeleteFile(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine("KiteOS Phone: remove " + file + ": " + e.Message);
        }
    }
}
