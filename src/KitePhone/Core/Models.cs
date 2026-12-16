// The data the agent hands to its clients (Phone window, tray, CLI over the pipe).
// Mirrors the JSON of KiteOS's org.kiteos.Phone1 GetState / GetPhoneStatus / ListApps (docs/linux-inventory.md §2),
// so the CLI can print it and the two ports stay comparable.
using System.Text.Json.Serialization;

namespace KitePhone.Core;

/// <summary>Settings and their defaults (KiteOS sessions.DEFAULTS). Stored in Paths.SettingsFile.</summary>
public sealed record PhoneSettings
{
    [JsonPropertyName("screen_off")] public bool ScreenOff { get; init; } = false;
    [JsonPropertyName("sound")] public bool Sound { get; init; } = true;
    [JsonPropertyName("prefer_cable")] public bool PreferCable { get; init; } = true;
    [JsonPropertyName("link")] public bool Link { get; init; } = true;
    [JsonPropertyName("notifications")] public bool Notifications { get; init; } = true;
    [JsonPropertyName("clipboard")] public bool Clipboard { get; init; } = true;
    [JsonPropertyName("vibrate")] public bool Vibrate { get; init; } = true;
    /// <summary>Windows only: start KiteOS Phone in the tray at sign-in (HKCU Run). Default on once a phone is paired.</summary>
    [JsonPropertyName("start_at_sign_in")] public bool StartAtSignIn { get; init; } = true;
    [JsonPropertyName("active")] public string Active { get; init; } = "";
    /// <summary>The picture quality an app window opens at, in per cent (KiteOS "quality", owner 2026-12-15: "set
    /// default picture quality for app streaming"); 0 = Automatic (80 %, 100 % on a screen at 100 % scale). The
    /// window's own quality button still changes that window only.</summary>
    [JsonPropertyName("quality")] public int Quality { get; init; } = 0;

    /// <summary>The most frames a second a window streams (KiteOS "max_fps", owner 2026-12-16: "I also want to set
    /// maximum fps"); 0 = Automatic (Streaming.StreamProfile: 60 by cable, 30 on Wi-Fi and in Battery saver, 20 on a
    /// poor link). One chosen is used whatever the power mode and the link.</summary>
    [JsonPropertyName("max_fps")] public int MaxFps { get; init; } = 0;

    /// <summary>The picture quality choices: Automatic (0), then the window steps (ServerArgs.QualitySteps).</summary>
    public static readonly int[] QualityChoices = [0, 100, 90, 80, 70, 60, 50];

    /// <summary>The maximum frame rate choices: Automatic (0), then KiteOS FPS_STEPS (60 is what Android draws a display
    /// made for another screen at).</summary>
    public static readonly int[] FpsChoices = [0, 60, 45, 30, 20, 15];

    /// <summary>The names SetSetting accepts (all booleans).</summary>
    public static readonly string[] BoolNames =
        ["screen_off", "sound", "prefer_cable", "link", "notifications", "clipboard", "vibrate", "start_at_sign_in"];
}

public sealed record PhoneInfo
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("name")] public string Name { get; init; } = "Phone";
    [JsonPropertyName("android")] public string Android { get; init; } = "";
    /// <summary>device | away | offline | unauthorized | ...</summary>
    [JsonPropertyName("state")] public string State { get; init; } = "away";
    [JsonPropertyName("wifi")] public bool Wifi { get; init; }
    [JsonPropertyName("address")] public string Address { get; init; } = "";
    [JsonPropertyName("serial")] public string Serial { get; init; } = "";
    [JsonPropertyName("refreshing")] public bool Refreshing { get; init; }
    [JsonPropertyName("active")] public bool Active { get; init; }
    /// <summary>Full path of the saved wallpaper JPEG, or "".</summary>
    [JsonPropertyName("wallpaper")] public string Wallpaper { get; init; } = "";
    /// <summary>{package: its notifications shown here now} (PhoneNotes.Counts): the Apps tab's badges.</summary>
    [JsonPropertyName("notes")] public IReadOnlyDictionary<string, int> Notes { get; init; } = new Dictionary<string, int>();
    public bool Connected => State == "device";
}

public sealed record SessionInfo(
    [property: JsonPropertyName("phone")] string Phone,
    [property: JsonPropertyName("package")] string Package,
    [property: JsonPropertyName("label")] string Label);

public sealed record PairingInfo
{
    [JsonPropertyName("payload")] public string Payload { get; init; } = "";
    [JsonPropertyName("status")] public string Status { get; init; } = "";
    [JsonPropertyName("error")] public string Error { get; init; } = "";
}

public sealed record OtherDevice(
    [property: JsonPropertyName("serial")] string Serial,
    [property: JsonPropertyName("why")] string Why);   // unauthorized | no-permissions | second-phone

public sealed record AgentState
{
    [JsonPropertyName("installed")] public bool Installed { get; init; }
    [JsonPropertyName("phones")] public IReadOnlyList<PhoneInfo> Phones { get; init; } = [];
    [JsonPropertyName("sessions")] public IReadOnlyList<SessionInfo> Sessions { get; init; } = [];
    [JsonPropertyName("pairing")] public PairingInfo? Pairing { get; init; }
    [JsonPropertyName("other")] public IReadOnlyList<OtherDevice> Other { get; init; } = [];
    /// <summary>full | ac | balanced | saving (from Win/Power).</summary>
    [JsonPropertyName("power")] public string Power { get; init; } = "balanced";
    [JsonPropertyName("settings")] public PhoneSettings Settings { get; init; } = new();

    public PhoneInfo? ActivePhone => Phones.FirstOrDefault(p => p.Active) ?? Phones.FirstOrDefault();
}

public sealed record AppEntry
{
    [JsonPropertyName("package")] public string Package { get; init; } = "";
    [JsonPropertyName("label")] public string Label { get; init; } = "";
    [JsonPropertyName("system")] public bool System { get; init; }
    [JsonPropertyName("icon_hash")] public string IconHash { get; init; } = "";
    /// <summary>Full path of the 128 px PNG, or "" (generic phone icon).</summary>
    [JsonPropertyName("icon")] public string Icon { get; init; } = "";
}

public sealed record MediaInfo
{
    [JsonPropertyName("package")] public string Package { get; init; } = "";
    [JsonPropertyName("title")] public string Title { get; init; } = "";
    [JsonPropertyName("artist")] public string Artist { get; init; } = "";
    [JsonPropertyName("album")] public string Album { get; init; } = "";
    [JsonPropertyName("playing")] public bool Playing { get; init; }
}

public sealed record LinkInfo
{
    [JsonPropertyName("connected")] public bool Connected { get; init; }
    /// <summary>wifi | cable</summary>
    [JsonPropertyName("how")] public string How { get; init; } = "";
    [JsonPropertyName("ms")] public int? Ms { get; init; }
    [JsonPropertyName("fps")] public int? Fps { get; init; }
}

public sealed record PhoneStatus
{
    [JsonPropertyName("battery")] public int? Battery { get; init; }
    [JsonPropertyName("charging")] public bool Charging { get; init; }
    [JsonPropertyName("wifi")] public string Wifi { get; init; } = "";
    [JsonPropertyName("wifi_bars")] public int? WifiBars { get; init; }
    [JsonPropertyName("mobile")] public string Mobile { get; init; } = "";
    [JsonPropertyName("mobile_bars")] public int? MobileBars { get; init; }
    [JsonPropertyName("wifi_link")] public int? WifiLink { get; init; }
    [JsonPropertyName("media")] public MediaInfo? Media { get; init; }
    /// <summary>normal | vibrate | silent</summary>
    [JsonPropertyName("ringer")] public string Ringer { get; init; } = "";
    /// <summary>The phone's media volume as chosen (0..VolumeMax), from the companion; null until it said it.</summary>
    [JsonPropertyName("volume")] public int? Volume { get; init; }
    [JsonPropertyName("volume_max")] public int? VolumeMax { get; init; }
    [JsonPropertyName("link")] public LinkInfo Link { get; init; } = new();
    [JsonPropertyName("name")] public string Name { get; init; } = "";
}

/// <summary>An error the agent reports to a caller (KiteOS's org.kiteos.Phone1.Error.*).</summary>
public sealed class PhoneError(string name, string message) : Exception(message)
{
    /// <summary>NotInstalled, NoPhone, BadPackage, LinkOff, Away, NotConnected, BadMode, BadKey, BadSetting,
    /// BadAddress, BadCode, NotCable, Failed.</summary>
    public string Name { get; } = name;
}
