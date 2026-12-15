// The KiteOS companion app on the phone (KiteOS kitephone/companion.py; repo iwankurnia/kite-phone-companion).
// It has no internet permission; only adb's shell may use it (it asks for android.permission.DUMP). Its content
// provider is read with `adb exec-out content read --uri ...`; the computer talks to it with explicit broadcasts.
using KitePhone.Core;
using System.Buffers.Binary;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KitePhone.Agent;

internal sealed record CompanionState(bool AutoConnect, bool Lock, bool UsbOnDemand);
internal sealed record CatalogApp(string Package, string Label, bool System, string IconHash);
internal sealed record NoteAction(int Index, string Title);

/// <summary>One line of the events stream: hello / ringer (Ringer), hello / media (Volume) or posted / removed (Key ...).</summary>
internal sealed record PhoneEvent(string Type)
{
    public string? Ringer { get; init; }
    /// <summary>The phone's media volume as it is (0..VolumeMax): full while windows stream (companion 1.0.39).</summary>
    public int? Volume { get; init; }
    public int? VolumeMax { get; init; }
    public string Key { get; init; } = "";
    public string Package { get; init; } = "";
    public string App { get; init; } = "";
    public string Title { get; init; } = "";
    public string Text { get; init; } = "";
    public long When { get; init; }
    public IReadOnlyList<NoteAction> Actions { get; init; } = [];
    public string? Picture { get; init; }
    /// <summary>Already in the phone's tray when the events stream opened (companion 1.0.44: sent first, newest 24,
    /// oldest first); shown quietly, into the notification centre only.</summary>
    public bool Earlier { get; init; }
}

internal sealed record CompanionMedia(int Total, int Offset, IReadOnlyList<MediaItem> Items);

/// <summary>An app of the packages read; the sizes are null without usage access.</summary>
internal sealed record CompanionPackage(string Package, string Label, string Version, long Code, bool System,
    bool UpdatedSystem, bool Enabled, bool Launchable, long Installed, long Updated, long Apk, long Parts,
    string IconHash, long? AppBytes, long? DataBytes, long? CacheBytes);

internal static partial class Companion
{
    public const string Package = "org.kiteos.phone.companion";
    public const string Authority = Package;
    public const string CatalogUri = "content://" + Authority + "/catalog";
    public const string StateUri = "content://" + Authority + "/state";
    public const string WallpaperUri = "content://" + Authority + "/wallpaper";
    public const string EventsUri = "content://" + Authority + "/events";
    public const string PackagesUri = "content://" + Authority + "/packages";
    /// <summary>44 (1.0.44): the notifications already in the tray when the events stream opens ("earlier"); 43 (1.0.43): double tap to wake while dark (ScreenBridge.Taps); 42 (1.0.42): app displays kept from timing out (ScreenBridge); 41 (1.0.41): managed sleep (ScreenBridge, managed_sleep, dark); 40 (1.0.40): low-latency Wi-Fi only over Wi-Fi (wifi_link), one lock; 39 (1.0.39): the real media volume, full while streaming; 38 (1.0.38): the full-volume hold always released; 37 (1.0.37): MEDIA, the media volume in hello and media events; 36 (1.0.36): media volume full while windows are open; 35 (1.0.35): no app-window detection, keys untouched; 34 (1.0.34): DUMP; 33 (1.0.33): pagers, any video element; 32 (1.0.32): FOCUS, wide videos; 31 (1.0.31): also looks every 2 s while streaming (X); 30 (1.0.30): looks again for videos (Shorts); 29 (1.0.29): what the apps shown here are doing (frame keys); 28 (1.0.28): a computer's USB-C cable that charges fast is a computer's; 27: notifications,
    /// clipboard, ringer, photos, packages; 26: the wallpaper, MIRROR; 25: the KiteOS lock, icon bundles.</summary>
    public const int MinVersion = 44;
    public const string Grant = "android.permission.WRITE_SECURE_SETTINGS";
    public const string SetupActivity = Package + "/.SetupActivity";
    public const string AwakeActivity = Package + "/.AwakeActivity";
    public const string Commands = Package + "/.CommandReceiver";
    public const string Listener = Package + "/" + Package + ".PhoneNotifications";
    public const int MaxWallpaper = 2 * 1024 * 1024;
    public const int MaxIcon = 512 * 1024;
    public const int MaxThumb = 512 * 1024;
    public const int IconsAtOnce = 40;
    public const int ThumbsAtOnce = 40;
    public const int MaxClip = 256 * 1024;
    public static readonly string[] RingerModes = ["normal", "vibrate", "silent"];
    public static readonly byte[] PngMagic = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0d, 0x0a, 0x1a, 0x0a];
    static readonly byte[] JpegMagic = [0xff, 0xd8, 0xff];

    /// <summary>The clipboard bridge, run as adb's shell from the companion's own APK.</summary>
    public const string ClipCommand = "CLASSPATH=$(pm path " + Package + " | sed -n 's/^package://p' | head -n 1) " +
                                      "exec app_process / " + Package + ".ClipBridge";

    /// <summary>Managed sleep (companion 1.0.41+): ScreenBridge, run as adb's shell from the companion's APK for as long
    /// as the phone is connected. It turns every sleep Android would take into a locked, awake phone with its panel
    /// off, so the windows here keep working.</summary>
    public const string ScreenCommand = "CLASSPATH=$(pm path " + Package + " | sed -n 's/^package://p' | head -n 1) " +
                                        "exec app_process / " + Package + ".ScreenBridge";
    /// <summary>To ScreenBridge: lock the phone and switch its panel off now.</summary>
    public const string ScreenDark = "DARK\n";
    /// <summary>To ScreenBridge: the panel on again (the owner must see the phone's own screen).</summary>
    public const string ScreenLight = "LIGHT\n";
    /// <summary>To ScreenBridge: the computer lets go: a dark phone sleeps for real, and it ends.</summary>
    public const string ScreenEnd = "END\n";

    /// <summary>A ScreenBridge line: ready, dark, light or error (with what went wrong); null for anything else.</summary>
    public static (string Kind, string? Value)? ParseScreenLine(string? line)
    {
        line = (line ?? "").Trim();
        return line switch
        {
            "READY" => ("ready", null),
            "DARK" => ("dark", null),
            "LIGHT" => ("light", null),
            _ when line.StartsWith("ERROR", StringComparison.Ordinal) => ("error", line.Length > 6 ? line[6..] : ""),
            _ => null,
        };
    }

    static JsonNode? Json(byte[]? data)
    {
        if (data is null)
            return null;
        try
        {
            return JsonNode.Parse(new UTF8Encoding(false, true).GetString(data));
        }
        catch (Exception e) when (e is JsonException or DecoderFallbackException or ArgumentException)
        {
            return null;
        }
    }

    static JsonNode? Json(string text)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>KiteOS companion.read_state: all false for anything unexpected.</summary>
    public static CompanionState ReadState(byte[]? data)
    {
        var o = Json(data) as JsonObject;
        return new CompanionState(JsonFiles.True(o?["auto_connect"]), JsonFiles.True(o?["lock"]), JsonFiles.True(o?["usb_on_demand"]));
    }

    // ---- shell words ----
    /// <summary>KiteOS companion.connected_args: this computer (NAME) is connected for SECONDS;
    /// STREAMING: it shows the phone's apps now (media volume full meanwhile); WIFI_LINK: over
    /// Wi-Fi, not a cable (companion 1.0.40+: Wi-Fi power saving off only while streaming over
    /// Wi-Fi; over a cable the low-latency lock broke the phone's own Wi-Fi, 2026-12-10);
    /// managed_sleep: no KiteOS lock, ScreenBridge runs the phone's sleep instead (companion 1.0.41+; owner,
    /// 2026-12-14: Windows first, KiteOS and the Mac keep the KiteOS lock until ported); DARK: ScreenBridge has
    /// the phone dark now, so the companion holds the screen on (Android's timeout would really sleep it).</summary>
    public static string[] ConnectedArgs(int seconds, string? name, bool streaming = false, bool vibrate = false, bool wifiLink = false,
        bool dark = false) =>
    [
        "am", "broadcast", "-a", Package + ".CONNECTED", "-p", Package,
        "--ei", "for", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "--es", "name", Text.ShellQuote(string.IsNullOrEmpty(name) ? "KiteOS" : name),
        "--ez", "streaming", streaming ? "true" : "false",
        "--ez", "wifi_link", wifiLink ? "true" : "false",
        "--ez", "vibrate", vibrate ? "true" : "false",
        "--ez", "managed_sleep", "true",
        "--ez", "dark", dark ? "true" : "false",
    ];

    public static string[] DisconnectedArgs() => ["am", "broadcast", "-a", Package + ".DISCONNECTED", "-p", Package];
    public static string[] SetupArgs() => ["am", "start", "-n", SetupActivity];
    public static string[] GrantArgs() => ["pm", "grant", Package, Grant];
    public static string[] WallpaperGrantArgs() => ["appops", "set", Package, "MANAGE_EXTERNAL_STORAGE", "allow"];
    public static string[] UsageGrantArgs() => ["appops", "set", Package, "GET_USAGE_STATS", "allow"];
    public static string[] MirrorArgs(bool on) => ["am", "broadcast", "-a", Package + ".MIRROR", "-p", Package, "--ez", "on", on ? "true" : "false"];

    /// <summary>KiteOS companion.awake_args: start opens the keep-awake screen; renew and stop are broadcasts.</summary>
    public static string[]? AwakeArgs(string what, int seconds = 300)
    {
        var secs = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return what switch
        {
            "start" => ["am", "start", "--display", "0", "-n", AwakeActivity, "--ei", "for", secs],
            "renew" or "stop" => ["am", "broadcast", "-a", $"{Package}.{what.ToUpperInvariant()}", "-p", Package, "--ei", "for", secs],
            _ => null,
        };
    }

    /// <summary>KiteOS companion.command_args: values quoted for the phone's shell (a notification's key has | in it).</summary>
    public static string[] CommandArgs(string action, IEnumerable<(string, string)>? strings = null, IEnumerable<(string, int)>? ints = null)
    {
        var args = new List<string> { "am", "broadcast", "-n", Commands, "-a", $"{Package}.{action}" };
        foreach (var (name, value) in strings ?? [])
            args.AddRange(["--es", name, Text.ShellQuote(value)]);
        foreach (var (name, value) in ints ?? [])
            args.AddRange(["--ei", name, value.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        return [.. args];
    }

    public static string[] DismissArgs(string key) => CommandArgs("DISMISS", [("key", key)]);
    public static string[] PressArgs(string key, int index) => CommandArgs("PRESS", [("key", key)], [("index", index)]);
    /// <summary>The media volume from the slider (the companion keeps it for later while windows hold it at full).</summary>
    public static string[] VolumeArgs(int level) => CommandArgs("MEDIA", ints: [("level", Math.Max(0, level))]);

    /// <summary>KiteOS companion.ringer_args: the shell's ringer (silent is a plain mute, not Do Not Disturb).</summary>
    public static string[] RingerArgs(string mode) =>
        RingerModes.Contains(mode) ? ["cmd", "audio", "set-ringer-mode", mode.ToUpperInvariant()] : throw new ArgumentException(mode);

    public static string[] ListenerArgs(bool allow) => ["cmd", "notification", allow ? "allow_listener" : "disallow_listener", Listener];

    public static string IconUri(string package) => $"content://{Authority}/icon/{package}";
    public static string IconsUri(IEnumerable<string> packages) => $"content://{Authority}/icons/{string.Join('+', packages)}";
    public static string MediaUri(int offset, int count) => $"content://{Authority}/media/{offset}/{count}";
    public static string ThumbsUri(IEnumerable<string> names) => $"content://{Authority}/thumbs/{string.Join('+', names)}";
    /// <summary>A photo or video -> its name in a thumbs read.</summary>
    public static string ThumbName(string kind, long id) => (kind == "video" ? "v" : "i") + id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static bool GoodPng(byte[]? data) => data is not null && data.AsSpan().StartsWith(PngMagic) && data.Length <= MaxIcon;
    public static bool GoodJpeg(byte[]? data) => data is not null && data.AsSpan().StartsWith(JpegMagic) && data.Length <= MaxWallpaper;

    [GeneratedRegex(@"^package:(\S+)\s+versionCode:(\d+)")]
    private static partial Regex VersionLine();

    /// <summary>`pm list packages --show-versioncode PACKAGE` -> versionCode or 0.</summary>
    public static int ParseVersion(string text)
    {
        foreach (var line in (text ?? "").Split('\n'))
        {
            var m = VersionLine().Match(line.Trim());
            if (m.Success && m.Groups[1].Value == Package && int.TryParse(m.Groups[2].Value, out var v))
                return v;
        }
        return 0;
    }

    /// <summary>The catalog's bytes -> apps, or null when it is not the companion's JSON.</summary>
    public static List<CatalogApp>? ParseCatalog(byte[]? data)
    {
        if (Json(data) is not JsonObject doc || doc["apps"] is not JsonArray apps)
            return null;
        var output = new List<CatalogApp>();
        foreach (var a in apps.OfType<JsonObject>())
            if (a["package"] is JsonValue p && p.GetValueKind() == JsonValueKind.String)
                output.Add(new CatalogApp(p.GetValue<string>(), Loose(a["label"]), Truthy(a["system"]), Loose(a["icon_hash"])));
        return output;
    }

    /// <summary>Python's str(x or ""): a value as text.</summary>
    static string Loose(JsonNode? n) => n switch
    {
        null => "",
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        JsonValue v when v.GetValueKind() is JsonValueKind.False or JsonValueKind.Null => "",
        _ => n.ToJsonString(),
    };

    static bool Truthy(JsonNode? n) => n switch
    {
        null => false,
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.Number => v.GetValue<double>() != 0,
            JsonValueKind.String => v.GetValue<string>().Length > 0,
            _ => false,
        },
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        _ => false,
    };

    static bool IsInt(JsonNode? n, out long value)
    {
        value = 0;
        if (n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<long>(out value))
            return true;
        if (n is JsonValue d && d.GetValueKind() == JsonValueKind.Number && d.TryGetValue<double>(out var x) && x == Math.Floor(x))
        {
            value = (long)x;
            return true;
        }
        return false;
    }

    static long Long(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        ? (v.TryGetValue<long>(out var l) ? l : (long)v.GetValue<double>())
        : n is JsonValue s && s.GetValueKind() == JsonValueKind.String && long.TryParse(s.GetValue<string>(), out var p) ? p : 0;

    static int? IntOf(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<double>(out var d) ? (int)d : null;

    /// <summary>KiteOS companion.parse_event: one line of the events stream, or null for anything else.</summary>
    public static PhoneEvent? ParseEvent(string? line)
    {
        if (line is null || Json(line) is not JsonObject doc)
            return null;
        var type = JsonFiles.Str(doc["type"]);
        if (type is not ("hello" or "posted" or "removed" or "ringer" or "media"))
            return null;
        if (type == "media")
            return new PhoneEvent(type) { Volume = IntOf(doc["level"]), VolumeMax = IntOf(doc["max"]) };
        if (type is "hello" or "ringer")
        {
            var mode = JsonFiles.Str(doc[type == "hello" ? "ringer" : "mode"]);
            return new PhoneEvent(type)
            {
                Ringer = RingerModes.Contains(mode) ? mode : null,
                Volume = type == "hello" ? IntOf(doc["media"]) : null,
                VolumeMax = type == "hello" ? IntOf(doc["mediaMax"]) : null,
            };
        }
        var key = JsonFiles.Str(doc["key"]);
        if (key.Length == 0)
            return null;
        if (type == "removed")
            return new PhoneEvent("removed") { Key = key };
        var actions = new List<NoteAction>();
        if (doc["actions"] is JsonArray list)
            foreach (var a in list.OfType<JsonObject>())
            {
                var title = Loose(a["title"]).Trim();
                if (IsInt(a["index"], out var index) && title.Length > 0)
                    actions.Add(new NoteAction((int)index, title.Length > 40 ? title[..40] : title));
            }
        var package = Loose(doc["package"]);
        var app = Loose(doc["app"]);
        return new PhoneEvent("posted")
        {
            Key = key, Package = package, App = app.Length > 0 ? app : package.Length > 0 ? package : "Phone",
            Title = Loose(doc["title"]), Text = Loose(doc["text"]),
            When = IsInt(doc["when"], out var when) ? when : 0,
            Actions = actions.Take(3).ToList(),
            Picture = doc["picture"] is JsonValue pic && pic.GetValueKind() == JsonValueKind.String ? pic.GetValue<string>() : null,
            // only a JSON true counts
            Earlier = doc["earlier"] is JsonValue earlier && earlier.GetValueKind() == JsonValueKind.True,
        };
    }

    /// <summary>Text for the phone's clipboard -> the bridge's input line, or null when empty or too long.</summary>
    public static string? ClipLine(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxClip)
            return null;
        return "S " + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) + "\n";
    }

    /// <summary>A line from the bridge -> ("clip", text), ("ready", null), ("error", what) or null.</summary>
    public static (string Kind, string? Value)? ParseClipLine(string? line)
    {
        line = (line ?? "").Trim();
        if (line == "READY")
            return ("ready", null);
        if (line.StartsWith("ERROR", StringComparison.Ordinal))
            return ("error", line[5..].Trim());
        if (line.StartsWith("C ", StringComparison.Ordinal))
        {
            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(line[2..]));
            }
            catch (Exception e) when (e is FormatException or DecoderFallbackException)
            {
                return null;
            }
            return text.Length > 0 ? ("clip", text.Length > MaxClip ? text[..MaxClip] : text) : null;
        }
        return null;
    }

    /// <summary>KiteOS companion.parse_frames: for each item its name's length (4 bytes, big-endian), the name, the
    /// data's length, the data -> {name: data}, keeping only what GOOD accepts. Whatever is not that ends it.</summary>
    public static Dictionary<string, byte[]> ParseFrames(byte[]? data, Func<byte[], bool> good, int maxSize)
    {
        var output = new Dictionary<string, byte[]>();
        if (data is null)
            return output;
        var i = 0;
        while (i + 4 <= data.Length)
        {
            var n = (long)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(i, 4));
            if (n is <= 0 or > 255 || i + 4 + n + 4 > data.Length)
                break;
            var nameBytes = data.AsSpan(i + 4, (int)n);
            if (nameBytes.ToArray().Any(b => b > 127))
                break;
            var name = Encoding.ASCII.GetString(nameBytes);
            i += 4 + (int)n;
            var size = (long)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(i, 4));
            if (size > maxSize || i + 4 + size > data.Length)
                break;
            var blob = data.AsSpan(i + 4, (int)size).ToArray();
            i += 4 + (int)size;
            if (good(blob))
                output[name] = blob;
        }
        return output;
    }

    public static Dictionary<string, byte[]> ParseIconBundle(byte[]? data) => ParseFrames(data, GoodPng, MaxIcon);
    public static Dictionary<string, byte[]> ParseThumbs(byte[]? data) =>
        ParseFrames(data, b => b.AsSpan().StartsWith(JpegMagic), MaxThumb);

    /// <summary>KiteOS companion.parse_media: {total, offset, items}, or null. Paths must be absolute, no /../.</summary>
    public static CompanionMedia? ParseMedia(byte[]? data)
    {
        if (Json(data) is not JsonObject doc || doc["items"] is not JsonArray items)
            return null;
        var output = new List<MediaItem>();
        foreach (var it in items.OfType<JsonObject>())
        {
            if (!IsInt(it["id"], out var id) || it["path"] is not JsonValue pv || pv.GetValueKind() != JsonValueKind.String)
                continue;
            var path = pv.GetValue<string>();
            if (!path.StartsWith('/') || path.Contains("/../", StringComparison.Ordinal))
                continue;
            var kind = JsonFiles.Str(it["kind"]) == "video" ? "video" : "photo";
            var nameSource = Loose(it["name"]) is { Length: > 0 } nm ? nm : path;
            var name = nameSource[(nameSource.LastIndexOf('/') + 1)..];
            output.Add(new MediaItem(ThumbName(kind, id), id, kind, name.Length > 0 ? name : "file", Loose(it["mime"]),
                Long(it["size"]), Long(it["taken"]), (int)Long(it["width"]), (int)Long(it["height"]), Long(it["duration"]),
                path, Loose(it["album"])));
        }
        return new CompanionMedia((int)Long(doc["total"]), (int)Long(doc["offset"]), output);
    }

    /// <summary>KiteOS companion.parse_packages, or null.</summary>
    public static List<CompanionPackage>? ParsePackages(byte[]? data)
    {
        if (Json(data) is not JsonObject doc || doc["apps"] is not JsonArray apps)
            return null;
        var output = new List<CompanionPackage>();
        foreach (var a in apps.OfType<JsonObject>())
        {
            var pkg = a["package"] is JsonValue p && p.GetValueKind() == JsonValueKind.String ? p.GetValue<string>() : null;
            if (pkg is null || !Names.ValidPackage(pkg))
                continue;
            long? Num(string k) => a[k] is JsonValue v && v.GetValueKind() == JsonValueKind.Number
                ? (v.TryGetValue<long>(out var l) ? l : (long)v.GetValue<double>()) : null;
            var label = Loose(a["label"]);
            output.Add(new CompanionPackage(pkg, label.Length > 0 ? label : pkg, Loose(a["version"]), Num("code") ?? 0,
                Truthy(a["system"]), Truthy(a["updated_system"]), !(a["enabled"] is JsonValue e && e.GetValueKind() == JsonValueKind.False),
                Truthy(a["launchable"]), Num("installed") ?? 0, Num("updated") ?? 0, Num("apk") ?? 0,
                Num("parts") is { } parts && parts != 0 ? parts : 1, Loose(a["icon_hash"]),
                Num("app_bytes"), Num("data_bytes"), Num("cache_bytes")));
        }
        return output;
    }
}
