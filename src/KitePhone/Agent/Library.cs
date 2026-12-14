// The phone's photos, files and apps for the Phone window's Photos, Files and Manage (KiteOS kitephone/library.py
// and the Files back end of pages.py): read through the companion (1.0.27+) and moved with adb.
//   cache\thumbs\<phone>\<i|v><id>.jpg        thumbnails (kept, small)
//   cache\browse\<phone>\<sha1[:16]>\<name>   a file opened from the phone
// Everything from the phone is checked (phone_path_ok, safe_name, PKG_RE) and every shell value quoted.
using System.Text.RegularExpressions;
using KitePhone.Core;

namespace KitePhone.Agent;

internal static partial class LibraryText
{
    public const string PhoneDownloads = "/sdcard/Download";
    /// <summary>Where Files may go on the phone: its shared storage and memory cards.</summary>
    public static readonly string[] PhoneRoots = ["/sdcard", "/storage"];
    /// <summary>Memory cards and USB drives (owner, 2026-12-15: the Files tab shows the microSD card too): Android's
    /// public volumes, mounted at /storage/&lt;id&gt;; block major 179 is an SD/MMC card, anything else a USB drive.</summary>
    public const string CardMajor = "179";
    public const double PullTimeout = 30 * 60;      // a long video over Wi-Fi
    public const double InstallTimeout = 10 * 60;

    [GeneratedRegex("[\\\\/:*?\"<>|\\x00-\\x1f]")] private static partial Regex Unsafe();
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9-]*$")] private static partial Regex VolumeId();

    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>KiteOS library.safe_name: a file name from the phone, safe as one name here. Windows also refuses
    /// trailing dots and spaces and its device names (CON, NUL, ...).</summary>
    public static string SafeName(string? name, string fallback = "file")
    {
        var n = (name ?? "").Replace("\0", "");
        n = n[(n.LastIndexOf('/') + 1)..].Trim();
        n = Unsafe().Replace(n, "_").TrimEnd('.', ' ');
        if (n is "" or "." or "..")
            return fallback;
        var stem = n.Contains('.') ? n[..n.IndexOf('.')] : n;
        return Reserved.Contains(stem.TrimEnd(' ')) ? "_" + n : n;
    }

    /// <summary>KiteOS library.free_path: FOLDER\NAME, or "NAME (2)" and so on when that is taken.</summary>
    public static string FreePath(string folder, string name)
    {
        var ext = Path.GetExtension(name);
        var stem = name[..^ext.Length];
        var path = Path.Combine(folder, name);
        for (var n = 2; File.Exists(path) || Directory.Exists(path); n++)
            path = Path.Combine(folder, $"{stem} ({n}){ext}");
        return path;
    }

    /// <summary>posixpath.normpath for an absolute path without . or .. parts: repeated slashes and a trailing one go.</summary>
    static string Norm(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return "/" + string.Join('/', parts);
    }

    /// <summary>KiteOS library.phone_path_ok: absolute, under PHONE_ROOTS, no . or .. parts and no line breaks.</summary>
    public static bool PhonePathOk(string? path)
    {
        if (path is null || !path.StartsWith('/') || path.Contains('\n') || path.Contains('\0') || path.Contains('\r'))
            return false;
        if ((path + "/").Contains("/../", StringComparison.Ordinal) || (path + "/").Contains("/./", StringComparison.Ordinal))
            return false;
        var norm = Norm(path);
        return PhoneRoots.Any(r => norm == r || norm.StartsWith(r + "/", StringComparison.Ordinal));
    }

    static readonly string[] KeptFolders = ["/sdcard", "/storage", "/sdcard/Android", "/storage/emulated", "/storage/emulated/0",
        "/storage/emulated/0/Android"];

    /// <summary>KiteOS library.kept_path: a folder Files never deletes or renames: a storage root (the phone's, a
    /// memory card's) or its Android folder.</summary>
    public static bool Protected(string path)
    {
        var norm = Norm(path);
        if (KeptFolders.Contains(norm))
            return true;
        var parts = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length is 2 or 3 && parts[0] == "storage" && (parts.Length == 2 || parts[2] == "Android");
    }

    /// <summary>KiteOS library.parse_volumes: `sm list-volumes public` lines ("public:179,2 mounted 6AB8-DE0D") -&gt;
    /// each mounted memory card or USB drive, in order; a second of a kind is numbered ("SD card 2").</summary>
    public static List<PhoneVolume> ParseVolumes(string? text)
    {
        var output = new List<PhoneVolume>();
        int cards = 0, drives = 0;
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || !parts[0].StartsWith("public:", StringComparison.Ordinal) || parts[1] != "mounted")
                continue;
            var id = parts[2];
            if (id == "null" || !VolumeId().IsMatch(id))
                continue;
            var card = parts[0]["public:".Length..].Split(',')[0] == CardMajor;
            var n = card ? ++cards : ++drives;
            var kind = card ? "SD card" : "USB drive";
            output.Add(new PhoneVolume("/storage/" + id, n == 1 ? kind : $"{kind} {n}", card));
        }
        return output;
    }

    public static string Parent(string path)
    {
        var n = Norm(path);
        var i = n.LastIndexOf('/');
        return i <= 0 ? "/" : n[..i];
    }

    public static string Join(string folder, string name) => folder.TrimEnd('/') + "/" + name;

    /// <summary>KiteOS library.parse_listing: `stat -L -c '%F/%s/%Y/%n'` lines, folders first, then by name.</summary>
    public static List<PhoneFile> ParseListing(string? text, string folder)
    {
        var output = new List<PhoneFile>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var parts = line.Split('/', 4);
            if (parts.Length != 4 || parts[3] is "" or "." or "..")
                continue;
            if (!Text.IsDigits(parts[1]) || !Text.IsDigits(parts[2]))
                continue;
            output.Add(new PhoneFile(Join(folder, parts[3]), parts[3], parts[0] == "directory",
                long.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture),
                long.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture)));
        }
        return output.OrderBy(f => !f.IsFolder).ThenBy(f => f.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
    }

    /// <summary>`pm path PACKAGE` -> its APK paths.</summary>
    public static List<string> ApkPaths(string? text) =>
        (text ?? "").Split('\n').Select(l => l.TrimEnd('\r'))
            .Where(l => l.StartsWith("package:", StringComparison.Ordinal) && l[8..].Trim().EndsWith(".apk", StringComparison.Ordinal))
            .Select(l => l[8..].Trim()).ToList();

    /// <summary>Files Windows would run rather than show: never opened straight from the phone.</summary>
    static readonly HashSet<string> Runnable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".scr", ".pif", ".lnk", ".url", ".msi", ".msp", ".mst", ".ps1", ".psm1",
        ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".cpl", ".msc", ".reg", ".jar", ".appref-ms",
        ".application", ".appx", ".appxbundle", ".msix", ".msixbundle", ".gadget", ".inf", ".scf", ".settingcontent-ms",
        ".library-ms", ".search-ms", ".diagcab", ".chm", ".xll", ".dll", ".sys", ".ocx",
    };

    public static bool MayOpen(string name)
    {
        var ext = Path.GetExtension(name);
        if (Runnable.Contains(ext))
            return false;
        var pathext = Environment.GetEnvironmentVariable("PATHEXT") ?? "";
        return !pathext.Split(';', StringSplitOptions.RemoveEmptyEntries).Contains(ext, StringComparer.OrdinalIgnoreCase);
    }
}

internal sealed class PhoneLibrary(PhoneAgent agent) : ILibrary
{
    IAdb Adb => agent.Adb;
    Places Places => agent.Places;

    static PhoneError Failed(string text) => new("Failed", text);

    byte[]? Read(string serial, string uri, double timeout = 60) => Adb.Read(serial, uri, timeout);

    // ------------------------------------------------------------------ photos
    public async Task<MediaPage> MediaAsync(string phoneId, int offset, int count, CancellationToken ct = default)
    {
        var serial = agent.LibrarySerial(phoneId);
        var page = await Task.Run(() => Companion.ParseMedia(Read(serial, Companion.MediaUri(Math.Max(0, offset), Math.Clamp(count, 1, 500)))), ct);
        if (page is null)
            throw Failed("The phone's photos could not be read. The KiteOS app on the phone may need updating: connect the phone again.");
        return new MediaPage(page.Total, page.Offset, page.Items);
    }

    // KiteOS Library.thumbs
    public async Task<IReadOnlyDictionary<string, string>> ThumbsAsync(string phoneId, IReadOnlyList<MediaItem> items,
        CancellationToken ct = default)
    {
        var serial = agent.LibrarySerial(phoneId);
        var folder = Places.Cache("thumbs", phoneId);
        return await Task.Run(() =>
        {
            var output = new Dictionary<string, string>();
            var need = new List<string>();
            foreach (var it in items)
            {
                var name = Companion.ThumbName(it.Kind, it.Id);
                var path = Path.Combine(folder, name + ".jpg");
                if (File.Exists(path) && new FileInfo(path).Length > 0)
                    output[name] = path;
                else if (!need.Contains(name))
                    need.Add(name);
            }
            if (need.Count > 0)
                Directory.CreateDirectory(folder);
            for (var i = 0; i < need.Count; i += Companion.ThumbsAtOnce)
            {
                ct.ThrowIfCancellationRequested();
                var part = need.Skip(i).Take(Companion.ThumbsAtOnce).ToList();
                foreach (var (name, jpeg) in Companion.ParseThumbs(Read(serial, Companion.ThumbsUri(part))))
                {
                    if (!part.Contains(name))
                        continue;
                    var path = Path.Combine(folder, name + ".jpg");
                    File.WriteAllBytes(path + ".tmp", jpeg);
                    File.Move(path + ".tmp", path, true);
                    output[name] = path;
                }
            }
            return (IReadOnlyDictionary<string, string>)output;
        }, ct);
    }

    // ------------------------------------------------------------------ files
    // KiteOS Library.listing (hidden files only when asked)
    public async Task<IReadOnlyList<PhoneFile>> ListAsync(string phoneId, string folder, bool hidden, CancellationToken ct = default)
    {
        var serial = agent.LibrarySerial(phoneId);
        if (!LibraryText.PhonePathOk(folder))
            throw Failed("That folder cannot be shown.");
        var q = Text.ShellQuote(folder);
        var r = await Task.Run(() => Adb.Run(["shell", $"cd {q} && stat -L -c '%F/%s/%Y/%n' -- * .[!.]* ..?* 2>/dev/null; cd {q}"],
            serial, 30, ct: ct), ct);
        if (!r.Ok)
            throw Failed("That folder could not be read.");
        var files = LibraryText.ParseListing(r.Out, folder);
        return hidden ? files : files.Where(f => !f.Name.StartsWith('.')).ToList();
    }

    // KiteOS Library.volumes: asked when the Files tab opens and on its rescan, never polled
    public async Task<IReadOnlyList<PhoneVolume>> VolumesAsync(string phoneId, CancellationToken ct = default)
    {
        var serial = agent.LibrarySerial(phoneId);
        var r = await Task.Run(() => Adb.Shell(serial, 15, "sm", "list-volumes", "public"), ct);
        return r.Ok ? LibraryText.ParseVolumes(r.Out) : [];
    }

    /// <summary>Copies phone files or folders into LOCALFOLDER (a new name when one is taken). Returns the paths made;
    /// fails only when none could be copied. Progress after each item.</summary>
    public async Task<IReadOnlyList<string>> PullAsync(string phoneId, IReadOnlyList<string> phonePaths, string localFolder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var serial = agent.LibrarySerial(phoneId);
        foreach (var p in phonePaths)
            if (!LibraryText.PhonePathOk(p))
                throw Failed("That file cannot be copied.");
        var done = await Task.Run(() =>
        {
            var output = new List<string>();
            for (var i = 0; i < phonePaths.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (PullAny(serial, phonePaths[i], localFolder, null, ct) is { } path)
                    output.Add(path);
                progress?.Report((i + 1) / (double)phonePaths.Count);
            }
            return output;
        }, ct);
        if (done.Count == 0 && phonePaths.Count > 0)
            throw Failed("The files could not be copied from the phone.");
        return done;
    }

    /// <summary>KiteOS Library.pull: REMOTE into FOLDER through a partial file; its path here, or null.</summary>
    string? Pull(string serial, string remote, string folder, string? name, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var target = LibraryText.FreePath(folder, LibraryText.SafeName(name ?? remote[(remote.LastIndexOf('/') + 1)..]));
        var part = Path.Combine(folder, ".kite-phone-" + Guid.NewGuid().ToString("N")[..8] + ".part");
        var r = Adb.Run(["pull", remote, part], serial, LibraryText.PullTimeout, ct: ct);
        if (!r.Ok || !File.Exists(part))
        {
            try { File.Delete(part); } catch (IOException) { }
            return null;
        }
        File.Move(part, target);
        return target;
    }

    /// <summary>KiteOS Library.pull_any: a file or a whole folder.</summary>
    string? PullAny(string serial, string remote, string folder, string? name, CancellationToken ct)
    {
        var r = Adb.Shell(serial, 20, $"test -d {Text.ShellQuote(remote)} && echo dir");
        if (!r.Out.Contains("dir", StringComparison.Ordinal))
            return Pull(serial, remote, folder, name, ct);
        Directory.CreateDirectory(folder);
        var target = LibraryText.FreePath(folder, LibraryText.SafeName(name ?? remote.TrimEnd('/')[(remote.TrimEnd('/').LastIndexOf('/') + 1)..]));
        var p = Adb.Run(["pull", remote, target], serial, LibraryText.PullTimeout, ct: ct);
        return p.Ok && Directory.Exists(target) ? target : null;
    }

    // KiteOS Library.push_into
    public async Task PushAsync(string phoneId, IReadOnlyList<string> localPaths, string phoneFolder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var serial = agent.LibrarySerial(phoneId);
        if (string.IsNullOrEmpty(phoneFolder))
            phoneFolder = LibraryText.PhoneDownloads;
        if (!LibraryText.PhonePathOk(phoneFolder))
            throw Failed("Files cannot be sent to that folder.");
        var failed = await Task.Run(() =>
        {
            var bad = 0;
            for (var i = 0; i < localPaths.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var local = localPaths[i];
                var name = LibraryText.SafeName(Path.GetFileName(local.TrimEnd('\\', '/')));
                var remote = LibraryText.Join(phoneFolder, name);
                var r = Adb.Run(["push", local, remote], serial, LibraryText.PullTimeout, ct: ct);
                if (r.Ok && File.Exists(local))
                    Scan(serial, remote);
                if (!r.Ok)
                    bad++;
                progress?.Report((i + 1) / (double)localPaths.Count);
            }
            return bad;
        }, ct);
        if (failed > 0)
            throw Failed(failed == localPaths.Count ? "The files could not be sent to the phone."
                : $"{failed} of {localPaths.Count} could not be sent to the phone.");
    }

    /// <summary>KiteOS Library.scan: have Android list a file sent to it (or gone) now.</summary>
    void Scan(string serial, string remote) =>
        Adb.Shell(serial, 20, "am", "broadcast", "-a", "android.intent.action.MEDIA_SCANNER_SCAN_FILE",
            "-d", Text.ShellQuote("file://" + remote));

    // KiteOS Library.delete (no bin on the phone)
    public async Task DeleteAsync(string phoneId, IReadOnlyList<string> phonePaths)
    {
        var serial = agent.LibrarySerial(phoneId);
        foreach (var p in phonePaths)
            if (!LibraryText.PhonePathOk(p) || LibraryText.Protected(p))
                throw Failed("That cannot be deleted.");
        var failed = await Task.Run(() => phonePaths.Count(p =>
        {
            var r = Adb.Shell(serial, 120, "rm", "-rf", "--", Text.ShellQuote(p));
            if (r.Ok)
                Scan(serial, p);        // a scan of a gone file takes it out of the gallery's list
            return !r.Ok;
        }));
        if (failed > 0)
            throw Failed("Some of it could not be deleted.");
    }

    // KiteOS Library.rename
    public async Task RenameAsync(string phoneId, string phonePath, string newName)
    {
        var serial = agent.LibrarySerial(phoneId);
        var name = LibraryText.SafeName(newName, "");
        var target = LibraryText.Join(LibraryText.Parent(phonePath), name);
        if (name.Length == 0 || !LibraryText.PhonePathOk(phonePath) || !LibraryText.PhonePathOk(target) || LibraryText.Protected(phonePath))
            throw Failed("That name cannot be used.");
        string q = Text.ShellQuote(target), p = Text.ShellQuote(phonePath);
        var r = await Task.Run(() => Adb.Shell(serial, 20, $"test -e {q} && echo taken || mv -- {p} {q}"));
        if (r.Out.Contains("taken", StringComparison.Ordinal))
            throw Failed("There is already something with that name.");
        if (!r.Ok)
            throw Failed("It could not be renamed.");
    }

    // KiteOS Library.make_folder
    public async Task NewFolderAsync(string phoneId, string parent, string name)
    {
        var serial = agent.LibrarySerial(phoneId);
        var safe = LibraryText.SafeName(name, "");
        var path = LibraryText.Join(parent, safe);
        if (safe.Length == 0 || !LibraryText.PhonePathOk(path))
            throw Failed("That name cannot be used.");
        var r = await Task.Run(() => Adb.Shell(serial, 20, "mkdir", Text.ShellQuote(path)));
        if (!r.Ok)
            throw Failed("The folder could not be made.");
    }

    /// <summary>Pulls into the cache and opens with the Windows default app. A file Windows would run (a program,
    /// a script, a shortcut) is never opened from here; it is marked as from the internet (Mark of the Web).</summary>
    public async Task OpenAsync(string phoneId, string phonePath)
    {
        var serial = agent.LibrarySerial(phoneId);
        if (!LibraryText.PhonePathOk(phonePath))
            throw Failed("That file cannot be opened.");
        var name = LibraryText.SafeName(phonePath[(phonePath.LastIndexOf('/') + 1)..]);
        if (!LibraryText.MayOpen(name))
            throw Failed("Programs and scripts are not opened from the phone. Copy it to this computer first.");
        var folder = Places.Cache("browse", phoneId, Text.Sha1Hex(phonePath)[..16]);
        var path = await Task.Run(() =>
        {
            if (Directory.Exists(folder))
                foreach (var old in Directory.GetFiles(folder))
                    try { File.Delete(old); } catch (IOException) { }
            var got = Pull(serial, phonePath, folder, name, CancellationToken.None);
            if (got is not null)
            {
                try { File.WriteAllText(got + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
            }
            return got;
        });
        if (path is null)
            throw Failed("The file could not be copied from the phone.");
        try
        {
            agent.Rt.OpenWithDefaultApp(path);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw Failed($"No app on this computer opens {name}.");
        }
    }

    // ------------------------------------------------------------------ apps
    /// <summary>KiteOS Library.packages and icons. The companion gives the APK's size, not its path: Apk is "" and
    /// Parts is empty (SaveApkAsync reads the paths); AppBytes falls back to the APK's size without usage access.</summary>
    public async Task<IReadOnlyList<PackageInfo>> PackagesAsync(string phoneId, CancellationToken ct = default)
    {
        var serial = agent.LibrarySerial(phoneId);
        var folder = Places.IconsDir(phoneId);
        return await Task.Run(() =>
        {
            Adb.Shell(serial, 15, Companion.UsageGrantArgs());
            var apps = Companion.ParsePackages(Read(serial, Companion.PackagesUri, 90))
                       ?? throw Failed("The phone's apps could not be read. The KiteOS app on the phone may need updating: connect the phone again.");
            var need = apps.Select(a => a.Package).Where(p => !File.Exists(Places.IconFile(phoneId, p))).ToList();
            if (need.Count > 0)
                Directory.CreateDirectory(folder);
            for (var i = 0; i < need.Count; i += Companion.IconsAtOnce)
            {
                ct.ThrowIfCancellationRequested();
                var part = need.Skip(i).Take(Companion.IconsAtOnce).ToList();
                foreach (var (pkg, png) in Companion.ParseIconBundle(Read(serial, Companion.IconsUri(part))))
                {
                    if (!part.Contains(pkg))
                        continue;
                    var path = Places.IconFile(phoneId, pkg);
                    File.WriteAllBytes(path + ".tmp", png);
                    File.Move(path + ".tmp", path, true);
                }
            }
            return (IReadOnlyList<PackageInfo>)apps.Select(a =>
            {
                var icon = Places.IconFile(phoneId, a.Package);
                return new PackageInfo(a.Package, a.Label, a.Version, a.Code, a.System, a.UpdatedSystem, a.Enabled,
                    a.Launchable, a.Installed, a.Updated, "", [], a.IconHash, a.AppBytes ?? a.Apk, a.DataBytes ?? 0,
                    a.CacheBytes ?? 0, File.Exists(icon) ? icon : "");
            }).ToList();
        }, ct);
    }

    /// <summary>KiteOS Library.save_apk: "&lt;name&gt; &lt;version&gt;.apk", or a folder of parts for split APKs.</summary>
    public async Task<string> SaveApkAsync(string phoneId, PackageInfo app, string localFolder, CancellationToken ct = default)
    {
        var serial = agent.LibrarySerial(phoneId);
        if (!Names.ValidPackage(app.Package))
            throw new PhoneError("BadPackage", "That is not an app name.");
        var made = await Task.Run(() =>
        {
            var r = Adb.Shell(serial, 20, "pm", "path", app.Package);
            var paths = r.Ok ? LibraryText.ApkPaths(r.Out) : [];
            if (paths.Count == 0)
                return null;
            var label = app.Label.Length > 0 ? app.Label : app.Package;
            var title = LibraryText.SafeName($"{label} {app.Version}".Trim(), app.Package);
            if (paths.Count == 1)
                return Pull(serial, paths[0], localFolder, title + ".apk", ct);
            var target = LibraryText.FreePath(localFolder, title);
            Directory.CreateDirectory(target);
            foreach (var p in paths)
                if (Pull(serial, p, target, null, ct) is null)
                    return null;
            return target;
        }, ct);
        return made ?? throw Failed("The app could not be saved.");
    }

    /// <summary>KiteOS Library.install, for each entry: an APK, or a folder of one app's APKs (SaveApkAsync's).</summary>
    public async Task InstallAsync(string phoneId, IReadOnlyList<string> apkPaths, IProgress<double>? progress = null)
    {
        var serial = agent.LibrarySerial(phoneId);
        var problems = await Task.Run(() =>
        {
            var words = new List<string>();
            for (var i = 0; i < apkPaths.Count; i++)
            {
                var path = apkPaths[i];
                List<string> args;
                if (Directory.Exists(path))
                {
                    var parts = Directory.GetFiles(path, "*.apk").Order(StringComparer.Ordinal).ToList();
                    if (parts.Count == 0)
                    {
                        words.Add("No APK in that folder.");
                        continue;
                    }
                    args = ["install-multiple", "-r", .. parts];
                }
                else
                    args = ["install", "-r", path];
                var r = Adb.Run(args, serial, LibraryText.InstallTimeout);
                var said = (r.Out + r.Err).Trim();
                if (!r.Ok || !said.Contains("Success", StringComparison.Ordinal))
                    words.Add(said.Length > 0 ? Text.CleanText(said, 200) : "The app could not be installed.");
                progress?.Report((i + 1) / (double)apkPaths.Count);
            }
            return words;
        });
        if (problems.Count > 0)
            throw Failed(string.Join("\n", problems));
    }

    // KiteOS Library.uninstall
    public async Task UninstallAsync(string phoneId, string package)
    {
        var serial = agent.LibrarySerial(phoneId);
        if (!Names.ValidPackage(package))
            throw new PhoneError("BadPackage", "That is not an app name.");
        var r = await Task.Run(() => Adb.Shell(serial, 60, "pm", "uninstall", package));
        var words = (r.Out + r.Err).Trim();
        if (!r.Ok || !words.Contains("Success", StringComparison.Ordinal))
            throw Failed(words.Length > 0 ? Text.CleanText(words, 200) : "The app could not be removed.");
    }

    // KiteOS Library.stop
    public async Task StopAsync(string phoneId, string package)
    {
        var serial = agent.LibrarySerial(phoneId);
        if (!Names.ValidPackage(package))
            throw new PhoneError("BadPackage", "That is not an app name.");
        await Task.Run(() => Adb.Shell(serial, 20, "am", "force-stop", package));
    }
}
