// The settings file and the fit file (KiteOS sessions.DEFAULTS/load_settings/save_settings and
// kept_phone_size/keep_phone_size).
using System.Text.Json.Nodes;
using KitePhone.Core;

namespace KitePhone.Agent;

internal static class SettingsStore
{
    /// <summary>KiteOS sessions.load_settings: the defaults, with each stored value of the right type over them.</summary>
    public static PhoneSettings Load(string path)
    {
        var s = new PhoneSettings();
        if (JsonFiles.Load(path) is not JsonObject o)
            return s;
        bool B(string key, bool fallback) => o[key] is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? v.GetValue<bool>() : fallback;
        return s with
        {
            ScreenOff = B("screen_off", s.ScreenOff),
            Sound = B("sound", s.Sound),
            PreferCable = B("prefer_cable", s.PreferCable),
            Link = B("link", s.Link),
            Notifications = B("notifications", s.Notifications),
            Clipboard = B("clipboard", s.Clipboard),
            Vibrate = B("vibrate", s.Vibrate),
            StartAtSignIn = B("start_at_sign_in", s.StartAtSignIn),
            Active = o["active"] is JsonValue a && a.GetValueKind() == JsonValueKind.String ? a.GetValue<string>() : s.Active,
            Quality = ChoiceOf(o["quality"], PhoneSettings.QualityChoices),
            MaxFps = ChoiceOf(o["max_fps"], PhoneSettings.FpsChoices),
        };
    }

    /// <summary>A number as saved when it is one of CHOICES, else 0 (Automatic).</summary>
    static int ChoiceOf(JsonNode? node, int[] choices)
    {
        if (node is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<int>(out var n) &&
            Array.IndexOf(choices, n) >= 0)
            return n;
        return 0;
    }

    /// <summary>The picture quality app windows open at (KiteOS SetSetting "quality"); null when it is not one of the choices.</summary>
    public static PhoneSettings? WithQuality(PhoneSettings s, int quality) =>
        Array.IndexOf(PhoneSettings.QualityChoices, quality) >= 0 ? s with { Quality = quality } : null;

    /// <summary>The maximum frame rate (KiteOS SetSetting "max_fps"); null when it is not one of the choices.</summary>
    public static PhoneSettings? WithMaxFps(PhoneSettings s, int fps) =>
        Array.IndexOf(PhoneSettings.FpsChoices, fps) >= 0 ? s with { MaxFps = fps } : null;

    public static void Save(string path, PhoneSettings s) =>
        JsonFiles.Save(path, JsonSerializer.SerializeToNode(s)!);

    /// <summary>A bool setting by its KiteOS name; null for an unknown name.</summary>
    public static PhoneSettings? With(PhoneSettings s, string name, bool value) => name switch
    {
        "screen_off" => s with { ScreenOff = value },
        "sound" => s with { Sound = value },
        "prefer_cable" => s with { PreferCable = value },
        "link" => s with { Link = value },
        "notifications" => s with { Notifications = value },
        "clipboard" => s with { Clipboard = value },
        "vibrate" => s with { Vibrate = value },
        "start_at_sign_in" => s with { StartAtSignIn = value },
        _ => null,
    };

    // ---- the fit file: the apps kept at the phone's own size, one package a line ----
    public static HashSet<string> KeptPhoneSize(string path)
    {
        try
        {
            return File.ReadAllLines(path).Select(l => l.Trim()).Where(Names.ValidPackage).ToHashSet();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static void KeepPhoneSize(string path, string package, bool keep)
    {
        var kept = KeptPhoneSize(path);
        if (keep) kept.Add(package); else kept.Remove(package);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, string.Concat(kept.Order(StringComparer.Ordinal).Select(p => p + "\n")), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}
