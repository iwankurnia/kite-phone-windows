// The phone's own state (KiteOS kitephone/status.py): battery, Wi-Fi, mobile network, ringer and what is playing,
// read with one `adb shell` on request. Plain functions over what Android's dumpsys prints.
using System.Text.RegularExpressions;
using KitePhone.Core;

namespace KitePhone.Agent;

/// <summary>What status.parse found (KiteOS: battery, charging, wifi, wifi_bars, mobile, mobile_bars, wifi_link,
/// media, ringer). A part the phone did not answer is null.</summary>
internal sealed record PhoneRead
{
    public int? Battery { get; init; }
    public bool Charging { get; init; }
    public string? Wifi { get; init; }
    public int WifiBars { get; init; }
    public string? Mobile { get; init; }
    public int MobileBars { get; init; }
    public int? WifiLink { get; init; }
    public MediaInfo? Media { get; init; }
    public string? Ringer { get; init; }
}

internal static partial class StatusText
{
    public const string Command =
        "dumpsys battery | grep -E \"level:|status:|AC powered|USB powered|Wireless powered\"; " +
        "echo @@WIFI; dumpsys wifi | grep -m1 \"mWifiInfo\"; " +
        "echo @@TEL; dumpsys telephony.registry | grep -m2 -E \"mSignalStrength=|mServiceState=\"; " +
        // ring, vibrate or silent (0 silent, 1 vibrate, 2 normal)
        "echo @@RINGER; settings get global mode_ringer; " +
        // what the phone plays, from the sessions stack
        "echo @@MEDIA; dumpsys media_session | sed -n \"/Sessions Stack/,\\$p\" | " +
        "grep -E \"package=|active=|state=PlaybackState|description=\"; " +
        // a part with nothing in it (no music: grep finds nothing) is not a failed read
        "true";

    /// <summary>Signal bars 0..4 from the RSSI in dBm (Android's own steps).</summary>
    public static int WifiBars(int? rssi)
    {
        if (rssi is null)
            return 0;
        foreach (var (bars, floor) in new[] { (4, -55), (3, -66), (2, -77), (1, -88) })
            if (rssi >= floor)
                return bars;
        return 0;
    }

    [GeneratedRegex(@"^level:\s*(\d+)")] private static partial Regex Level();
    [GeneratedRegex(@"^(AC|USB|Wireless) powered:\s*true")] private static partial Regex Powered();
    [GeneratedRegex(@"^status:\s*(\d+)")] private static partial Regex BatteryStatus();
    [GeneratedRegex("SSID:\\s*\"?([^\",]*)\"?,")] private static partial Regex Ssid();
    [GeneratedRegex(@"RSSI:\s*(-?\d+)")] private static partial Regex Rssi();
    [GeneratedRegex(@"Max Supported \w+ Link speed:\s*\d+\s*Mbps")] private static partial Regex MaxSpeed();
    [GeneratedRegex(@"Link speed:\s*(\d+)\s*Mbps")] private static partial Regex Speed();
    [GeneratedRegex(@"mOperatorAlphaLong=([^,]+)")] private static partial Regex Operator();
    [GeneratedRegex(@"(?:mLevel|level)=(\d)")] private static partial Regex SignalLevel();
    [GeneratedRegex(@"state=PlaybackState \{state=(\w+)")] private static partial Regex Playback();

    /// <summary>KiteOS status.parse.</summary>
    public static PhoneRead Parse(string? text)
    {
        int? battery = null, rssi = null, linkMbps = null;
        string? wifi = null, carrier = null, ringer = null;
        var charging = false;
        var mobileBars = 0;
        var mobileOn = false;
        var part = "battery";
        var mediaLines = new List<string>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            switch (line)
            {
                case "@@WIFI": part = "wifi"; continue;
                case "@@TEL": part = "tel"; continue;
                case "@@MEDIA": part = "media"; continue;
                case "@@RINGER": part = "ringer"; continue;
            }
            if (part == "ringer")
            {
                ringer = line switch { "0" => "silent", "1" => "vibrate", "2" => "normal", _ => ringer };
                continue;
            }
            if (part == "media")
            {
                mediaLines.Add(line);
                continue;
            }
            if (part == "battery")
            {
                var m = Level().Match(line);
                if (m.Success) battery = int.Parse(m.Groups[1].Value);
                if (Powered().IsMatch(line)) charging = true;
                m = BatteryStatus().Match(line);
                if (m.Success && m.Groups[1].Value == "2") charging = true;    // BATTERY_STATUS_CHARGING
            }
            else if (part == "wifi")
            {
                var m = Ssid().Match(line);
                if (m.Success && m.Groups[1].Value.Length > 0 && m.Groups[1].Value != "<unknown ssid>")
                    wifi = m.Groups[1].Value;
                m = Rssi().Match(line);
                if (m.Success && wifi is not null) rssi = int.Parse(m.Groups[1].Value);
                // the link's speed: the highest of "Link", "Tx Link" and "Rx Link speed"
                var actual = MaxSpeed().Replace(line, "");
                var speeds = Speed().Matches(actual).Select(x => int.Parse(x.Groups[1].Value)).ToList();
                if (speeds.Count > 0 && wifi is not null) linkMbps = speeds.Max();
            }
            else if (part == "tel")
            {
                if (line.Contains("mServiceState=", StringComparison.Ordinal))
                {
                    mobileOn = line.Contains("mDataRegState=0", StringComparison.Ordinal) || line.Contains("mVoiceRegState=0", StringComparison.Ordinal);
                    var m = Operator().Match(line);
                    if (m.Success && m.Groups[1].Value is not ("null" or ""))
                        carrier = m.Groups[1].Value.Trim();
                }
                else if (line.Contains("mSignalStrength=", StringComparison.Ordinal))
                {
                    var levels = SignalLevel().Matches(line).Select(x => int.Parse(x.Groups[1].Value)).ToList();
                    mobileBars = levels.Count > 0 ? levels.Max() : 0;
                }
            }
        }
        return new PhoneRead
        {
            Battery = battery, Charging = charging, Wifi = wifi, WifiBars = wifi is not null ? WifiBars(rssi) : 0,
            Mobile = mobileOn ? carrier : null, WifiLink = wifi is not null ? linkMbps : null,
            MobileBars = mobileOn ? mobileBars : 0, Media = ParseMedia(mediaLines), Ringer = ringer,
        };
    }

    sealed class MediaSession
    {
        public string Package = "";
        public string? State;
        public string? Description;
    }

    /// <summary>KiteOS status.parse_media: the first session playing (else paused) with a title, or null.</summary>
    public static MediaInfo? ParseMedia(IEnumerable<string>? lines)
    {
        var sessions = new List<MediaSession>();
        MediaSession? cur = null;
        foreach (var raw in lines ?? [])
        {
            var line = raw.Trim();
            if (line.StartsWith("package=", StringComparison.Ordinal))
            {
                cur = new MediaSession { Package = line.Split('=', 2)[1].Trim() };
                sessions.Add(cur);
            }
            else if (cur is null)
                continue;
            else if (line.StartsWith("active=", StringComparison.Ordinal))
                continue;
            else if (line.Contains("state=PlaybackState", StringComparison.Ordinal))
            {
                var m = Playback().Match(line);
                cur.State = m.Success ? m.Groups[1].Value : null;
            }
            else if (line.Contains("description=", StringComparison.Ordinal))
            {
                var d = line[(line.IndexOf("description=", StringComparison.Ordinal) + 12)..].Trim();
                cur.Description = d is "" or "null" ? null : d;
            }
        }
        foreach (var want in new[] { "PLAYING", "PAUSED" })
            foreach (var s in sessions)
                if (s.State == want && s.Description is not null)
                {
                    var parts = Text.RSplit(s.Description, ", ", 2).Select(p => p.Trim())
                        .Select(p => p is "" or "null" ? null : p).ToList();
                    while (parts.Count < 3) parts.Add(null);
                    return new MediaInfo
                    {
                        Package = s.Package, Title = parts[0] ?? "", Artist = parts[1] ?? "", Album = parts[2] ?? "",
                        Playing = want == "PLAYING",
                    };
                }
        return null;
    }

    public static readonly string[] MediaKeys = ["play-pause", "next", "previous", "rewind", "fast-forward"];   // the last two: Left and Right in an app frame

    /// <summary>`adb shell` words for a media key, or null.</summary>
    public static string[]? MediaKeyArgs(string key) => MediaKeys.Contains(key) ? ["cmd", "media_session", "dispatch", key] : null;

    /// <summary>KiteOS status.link_words: "Connected by Wi-Fi · 120 ms · 30 fps".</summary>
    public static string LinkWords(LinkInfo? link)
    {
        if (link is null || !link.Connected)
            return "Not connected";
        var words = "Connected by " + (link.How == "wifi" ? "Wi-Fi" : "cable");
        if (link.Ms is { } ms) words += $" · {ms} ms";
        if (link.Fps is { } fps) words += $" · {fps} fps";
        return words;
    }

    /// <summary>KiteOS status.phone_words: "Battery 76 %, charging · Wi-Fi Residence4 · No mobile network".</summary>
    public static string PhoneWords(PhoneRead? st)
    {
        if (st is null)
            return "";
        var parts = new List<string>();
        if (st.Battery is { } b)
            parts.Add($"Battery {b} %" + (st.Charging ? ", charging" : ""));
        parts.Add(st.Wifi is { Length: > 0 } w ? "Wi-Fi " + w : "No Wi-Fi");
        parts.Add(st.Mobile is { Length: > 0 } m ? m : "No mobile network");
        return string.Join(" · ", parts);
    }
}
