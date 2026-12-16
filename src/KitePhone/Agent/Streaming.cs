// One phone app in one window: how scrcpy is started for it (KiteOS kitephone/sessions.py). Each app gets its own
// virtual display on the phone (scrcpy --new-display --start-app), at KiteOS's own size, resized with its window
// (--flex-display) or kept at the phone's own size (the fit switch). Frame rate and bit rate follow the power mode and
// the connection as measured. The Linux-only parts (SDL Wayland, LIBGL, stdbuf, .desktop files) are left out.
using System.Globalization;
using System.Text.RegularExpressions;

namespace KitePhone.Agent;

/// <summary>A link as measured (KiteOS parse_ping's {rtt, jitter, loss}: ms, ms, per cent).</summary>
internal sealed record LinkQuality(double Rtt, double? Jitter, double Loss)
{
    public double Time { get; init; }
    /// <summary>Each reply's round trip, in ms (KiteOS "rtts").</summary>
    public IReadOnlyList<double> Rtts { get; init; } = [];
    /// <summary>How much later than the best the slow replies of the last minutes came (Pooled), in ms.</summary>
    public double? Spread { get; init; }

    /// <summary>KiteOS LINK_MEMORY: how long a measurement counts for the video buffer, in seconds.</summary>
    public const double Memory = 300;

    /// <summary>KiteOS sessions.link_spread: the 90th percentile less the fastest; null under three replies.</summary>
    public static double? SpreadOf(IReadOnlyCollection<double> rtts)
    {
        if (rtts.Count < 3)
            return null;
        var s = rtts.Order().ToList();
        return s[(int)Math.Round(0.9 * (s.Count - 1), MidpointRounding.ToEven)] - s[0];
    }

    /// <summary>KiteOS sessions.pooled_quality: the latest measurement, with the spread over every reply of those
    /// within Memory s of NOW; null without one. The buffer follows what the link did lately, not one ping (owner,
    /// 2026-12-11: a window opened after six quick replies got no buffer, then frames came 80 to 300 ms late).</summary>
    public static LinkQuality? Pooled(IEnumerable<LinkQuality> history, double now)
    {
        var recent = history.Where(q => now - q.Time <= Memory).ToList();
        return recent.Count == 0 ? null : recent[^1] with { Spread = SpreadOf(recent.SelectMany(q => q.Rtts).ToList()) };
    }

    /// <summary>Windows has no mdev in ping's summary: the numbers come from each reply's time instead (null = lost).
    /// Jitter is Linux ping's mdev (the replies' standard deviation), so KiteOS's thresholds keep their meaning.
    /// Null when nothing came back (Linux prints no rtt line then).</summary>
    public static LinkQuality? FromReplies(IReadOnlyList<double?> replies)
    {
        if (replies.Count == 0)
            return null;
        var got = replies.Where(r => r.HasValue).Select(r => r!.Value).ToList();
        if (got.Count == 0)
            return null;
        var loss = Math.Round(100.0 * (replies.Count - got.Count) / replies.Count, 3);
        var avg = got.Average();
        var mdev = Math.Sqrt(Math.Max(0, got.Select(x => x * x).Average() - avg * avg));
        return new LinkQuality(Math.Round(avg, 3), Math.Round(mdev, 3), loss) { Rtts = got };
    }
}

internal static partial class Streaming
{
    // KiteOS sessions.PROFILES: (fps, most bit rate). Battery saver streams at 30 fps too (owner, 2026-12-11: "on
    // battery saver cap app stream to 30fps"; was 15), at the same 2 Mbit/s.
    public static readonly IReadOnlyDictionary<string, (int Fps, string Rate)> Profiles = new Dictionary<string, (int, string)>
    {
        ["full"] = (30, "8M"), ["ac"] = (30, "8M"), ["balanced"] = (30, "4M"), ["saving"] = (30, "2M"),
    };
    public static readonly (int W, int H) PhoneDp = (360, 640);
    /// <summary>KiteOS: title bar, taskbar and a margin, in screen points.</summary>
    public const double TitleRoom = 90;
    /// <summary>Windows: the work area already leaves out the taskbar, so only our 32-point title bar and a margin.</summary>
    public const double TitleRoomWindows = 42;
    public const double QuickFail = 8.0;
    public const int CableFps = 60;
    public const string CableRate = "16M", CableAudio = "256K";
    public const int WifiMostMbps = 6;
    /// <summary>KiteOS HOST_24GHZ_MOST_MBPS: Wi-Fi's most while this computer is on 2.4 GHz (owner, 2026-12-12).</summary>
    public const int Host24GHzMostMbps = 3;
    public const int WifiVideoBufferMs = 50;
    /// <summary>KiteOS WIFI_VIDEO_BUFFER_MOST (owner, 2026-12-11; was 150): scrolling feels this much late at worst.</summary>
    public const int WifiVideoBufferMost = 250;
    public const int AudioBufferMin = 50;
    public const int AudioOutputBuffer = 10;
    public const string EncoderOptions = "priority:int=0,i-frame-interval:int=60,latency:int=1";
    public const string UserStateCommand = "am get-started-user-state $(am get-current-user)";
    /// <summary>The phone's own screen in a window: its session's "package".</summary>
    public const string Screen = "screen";

    static string I(double x) => ((long)x).ToString(CultureInfo.InvariantCulture);
    static int Round(double x) => (int)Math.Round(x, MidpointRounding.ToEven);   // Python's round()
    static double Clamp(double scale) => Math.Min(Math.Max(scale <= 0 ? 1.0 : scale, 1.0), 4.0);

    /// <summary>KiteOS sessions.display_size: the phone's dp shape, as tall as ROOM allows (one dp at most one point,
    /// never under 0.6), shown pixel for pixel at SCALE. Multiples of 8.</summary>
    public static string DisplaySize(double scale = 1.0, double? room = null, (int W, int H)? phoneDp = null,
        double titleRoom = TitleRoom)
    {
        scale = Clamp(scale);
        var (wDp, hDp) = phoneDp ?? PhoneDp;
        var k = 1.0;
        if (room is { } r && r != 0)
            k = Math.Min(1.0, Math.Max(0.6, (r - titleRoom) / hDp));
        int Px(int dp) => Math.Max(8, Round(dp * k * scale / 8.0) * 8);
        return $"{Px(wDp)}x{Px(hDp)}/{Round(160 * k * scale)}";
    }

    /// <summary>(w px, h px, dpi) -> the phone's screen in dp (w, h).</summary>
    public static (int W, int H) PhoneScreenDp(int[] screen) =>
        (Round(screen[0] * 160.0 / screen[2]), Round(screen[1] * 160.0 / screen[2]));

    /// <summary>KiteOS sessions.new_display: (--new-display value, window (w, h) in pixels or null). Follow: the
    /// display follows the window (--flex-display); else the phone's own screen exactly, video scaled by --max-size.</summary>
    public static (string Size, (int W, int H)? Window) NewDisplay(int[]? screen = null, double scale = 1.0, double? room = null,
        bool follow = true, double titleRoom = TitleRoom)
    {
        if (screen is null)
            return (DisplaySize(scale, room, null, titleRoom), null);
        var window = DisplaySize(scale, room, PhoneScreenDp(screen), titleRoom).Split('/')[0].Split('x');
        if (follow)
            return (FollowDisplay(scale, room, PhoneScreenDp(screen), titleRoom), null);
        return ($"{screen[0]}x{screen[1]}/{screen[2]}", (int.Parse(window[0]), int.Parse(window[1])));
    }

    /// <summary>KiteOS sessions.follow_display: one dp a point at SCALE, the phone's width in dp, its height or what
    /// ROOM allows (not under 320 dp), multiples of 8.</summary>
    public static string FollowDisplay(double scale = 1.0, double? room = null, (int W, int H)? phoneDp = null,
        double titleRoom = TitleRoom)
    {
        scale = Clamp(scale);
        var (wDp, hDp) = phoneDp ?? PhoneDp;
        if (room is { } r && r != 0)
            hDp = Math.Min(hDp, Math.Max(320, (int)(r - titleRoom)));
        int Px(int dp) => Math.Max(8, Round(dp * scale / 8.0) * 8);
        return $"{Px(wDp)}x{Px(hDp)}/{Round(160 * scale)}";
    }

    /// <summary>KiteOS sessions.window_points: the window's size in points.</summary>
    public static (int W, int H) WindowPoints(double scale = 1.0, double? room = null, (int W, int H)? phoneDp = null,
        bool follow = false, double titleRoom = TitleRoom)
    {
        var size = (follow ? FollowDisplay(scale, room, phoneDp, titleRoom) : DisplaySize(scale, room, phoneDp, titleRoom))
            .Split('/')[0].Split('x');
        scale = Clamp(scale);
        return (Round(int.Parse(size[0]) / scale), Round(int.Parse(size[1]) / scale));
    }

    /// <summary>The pixel size of a display value "WxH/DPI".</summary>
    public static (int W, int H) Pixels(string display)
    {
        var size = display.Split('/')[0].Split('x');
        return (int.Parse(size[0], CultureInfo.InvariantCulture), int.Parse(size[1], CultureInfo.InvariantCulture));
    }

    [GeneratedRegex(@"(?:Override|Physical) size: (\S+)")] private static partial Regex AnySize();
    [GeneratedRegex(@"Override size: (\S+)")] private static partial Regex OverSize();
    [GeneratedRegex(@"(?:Override|Physical) density: (\S+)")] private static partial Regex AnyDensity();
    [GeneratedRegex(@"Override density: (\S+)")] private static partial Regex OverDensity();

    /// <summary>`wm size; wm density` -> (w px, h px, dpi), portrait, or null. An override counts over the physical.</summary>
    public static int[]? ParsePhoneScreen(string? text)
    {
        text ??= "";
        static string? Last(Regex any, Regex over, string t)
        {
            var o = over.Matches(t);
            if (o.Count > 0) return o[^1].Groups[1].Value;
            var a = any.Matches(t);
            return a.Count > 0 ? a[^1].Groups[1].Value : null;
        }
        var size = Last(AnySize(), OverSize(), text);
        var density = Last(AnyDensity(), OverDensity(), text);
        if (size is null || density is null)
            return null;
        var wh = size.Split('x');
        if (wh.Length != 2 || !int.TryParse(wh[0], out var w) || !int.TryParse(wh[1], out var h) ||
            !int.TryParse(density, out var d) || d <= 0)
            return null;
        return [Math.Min(w, h), Math.Max(w, h), d];
    }

    public static string PowerMode(string? mode) => mode is not null && Profiles.ContainsKey(mode) ? mode : "balanced";

    /// <summary>KiteOS sessions.wifi_poor: under 20 Mbit/s, or 5 % of the pings lost.</summary>
    public static bool WifiPoor(int? linkMbps, LinkQuality? q) => (linkMbps is { } l && l < 20) || (q?.Loss ?? 0) >= 5;

    /// <summary>KiteOS sessions.wifi_shaky: jitter over 100 ms or 2 % lost.</summary>
    public static bool WifiShaky(LinkQuality? q) => q is not null && ((q.Jitter is { } j && j > 100) || q.Loss >= 2);

    /// <summary>KiteOS sessions.slower_link: the slower of the phone's sending speed and this computer's own, of those
    /// known; null when neither is.</summary>
    public static int? SlowerLink(int? linkMbps, HostLink? host)
    {
        int? phone = linkMbps is > 0 ? linkMbps : null, own = host?.Mbps is > 0 ? host.Mbps : null;
        return phone is { } p && own is { } o ? Math.Min(p, o) : phone ?? own;
    }

    /// <summary>KiteOS sessions.bit_rate: a cable's 16 Mbit/s; over Wi-Fi a tenth of the slower leg's sending speed (the
    /// phone's or this computer's own, HOST), 2 to 6 Mbit/s, 3 at most while this computer is on 2.4 GHz.</summary>
    public static string BitRate(string mode, string how = "wifi", int? linkMbps = null, LinkQuality? q = null,
        HostLink? host = null)
    {
        if (mode == "saving")
            return Profiles["saving"].Rate;
        if (how == "cable")
            return CableRate;
        linkMbps = SlowerLink(linkMbps, host);
        var most = int.Parse(Profiles.GetValueOrDefault(mode, Profiles["balanced"]).Rate.TrimEnd('M'));
        var rate = Math.Min(most, linkMbps is null or 0 ? 4 : Math.Min(WifiMostMbps, Math.Max(2, linkMbps.Value / 10)));
        if (host is { On24GHz: true })
            rate = Math.Min(rate, Host24GHzMostMbps);
        if (WifiShaky(q))
            rate = Math.Max(2, rate - 2);
        return $"{rate}M";
    }

    [GeneratedRegex(@"--video-codec=(\w+)\s+--video-encoder=\S+\s+\(hw\)")] private static partial Regex HwEncoder();

    /// <summary>`scrcpy --list-encoders` -> the codecs the phone encodes in hardware.</summary>
    public static HashSet<string> ParseEncoders(string? text) =>
        HwEncoder().Matches(text ?? "").Select(m => m.Groups[1].Value).ToHashSet();

    public static string BestCodec(ISet<string>? hardware) => hardware?.Contains("h265") == true ? "h265" : "h264";

    public static int VideoBuffer(string how = "wifi") => how == "wifi" ? WifiVideoBufferMs : 0;

    /// <summary>KiteOS sessions.audio_settings: (audio bit rate, audio buffer ms).</summary>
    public static (string Rate, int BufferMs) AudioSettings(string how = "wifi", int? linkMbps = null, LinkQuality? q = null,
        int videoBufferMs = 0, string mode = "balanced")
    {
        string rate;
        if (mode == "saving") rate = "64K";
        else if (how != "wifi") rate = CableAudio;
        else rate = WifiPoor(linkMbps, q) ? "64K" : "128K";
        return (rate, Math.Max(AudioBufferMin, videoBufferMs));
    }

    /// <summary>KiteOS sessions.stream_profile: (fps, bit rate, video buffer ms). MAXFPS (PhoneSettings.FpsChoices) is
    /// the frame rate whatever the mode and the link (owner, 2026-12-16: "battery saver, poor link and wifi fps only
    /// apply when I choose automatic"), 0 the connection's own; the bit rate and the buffer stay the connection's.</summary>
    public static (int Fps, string Rate, int BufferMs) StreamProfile(string mode, string how = "wifi", int? linkMbps = null,
        LinkQuality? q = null, HostLink? host = null, int maxFps = 0)
    {
        var rate = BitRate(mode, how, linkMbps, q, host);
        linkMbps = SlowerLink(linkMbps, host);
        int fps;
        if (mode == "saving")
            fps = Profiles["saving"].Fps;
        else if (how != "wifi")
            fps = CableFps;
        else
        {
            fps = Profiles.GetValueOrDefault(mode, Profiles["balanced"]).Fps;
            if (WifiPoor(linkMbps, q))
                fps = Math.Min(fps, 20);
        }
        if (maxFps > 0)
            fps = maxFps;
        if (how != "wifi")
            return (fps, rate, 0);
        int buffer;
        if ((q?.Spread ?? q?.Jitter) is not { } late)
            buffer = WifiVideoBufferMs;
        else
            buffer = late < 10 ? 0 : Math.Min(WifiVideoBufferMost, Round(late / 10.0) * 10);
        return (fps, rate, buffer);
    }

    /// <summary>What a window's stream gets (KiteOS agent.stream_settings' dict).</summary>
    internal sealed record StreamSettings(int Fps, string Rate, int BufferMs, string AudioRate, int AudioBufferMs);

    /// <summary>KiteOS sessions.scrcpy_args (an app on its own display).</summary>
    public static List<string> ScrcpyArgs(string serial, string package, string label, string mode = "balanced",
        bool audio = true, bool restart = false, string? size = null, (int W, int H)? window = null, bool screenOff = false,
        string? rate = null, string codec = "h264", int bufferMs = 0, int? fps = null, string audioRate = "128K",
        int audioBufferMs = AudioBufferMin, bool encoderOptions = true)
    {
        var (modeFps, most) = Profiles.GetValueOrDefault(mode, Profiles["balanced"]);
        var f = fps ?? modeFps;             // StreamProfile's, Battery saver's 30 in it
        rate ??= most;
        size ??= DisplaySize();
        var args = new List<string> { "--serial=" + serial, "--new-display=" + size };
        args.Add(window is { } w ? $"--max-size={Math.Max(w.W, w.H)}" : "--flex-display");
        args.AddRange([
            "--no-vd-system-decorations",
            // every key goes to the phone as a key event, letters and symbols too (the phone makes the characters,
            // as with a hardware keyboard); the phone's own keyboard is hidden. Not --prefer-text: scrcpy's window
            // sits inside the frame, SDL then never sees it as focused and drops all text input, so letters were
            // lost while Backspace and the arrows worked (2026-12-10)
            "--keyboard=sdk", "--raw-key-events", "--display-ime-policy=hide",
            "--start-app=" + (restart ? "+" : "") + package,
            // the app's name only: scrcpy cannot change a title later
            "--window-title=" + (Text.CleanText(label) is { Length: > 0 } l ? l : package),
            $"--max-fps={f}",
            "--video-codec=" + (codec is "h264" or "h265" ? codec : "h264"),
            $"--video-buffer={Math.Max(0, bufferMs)}",
            "--video-bit-rate=" + rate,
            "--no-terminal-title",
            // the frame rate shown, once a second, for the link's figures (fps_of)
            "--print-fps",
        ]);
        if (encoderOptions)
            args.Add("--video-codec-options=" + EncoderOptions);
        if (!audio)
            args.Add("--no-audio");
        else
            args.AddRange(["--audio-bit-rate=" + audioRate, $"--audio-buffer={Math.Max(AudioBufferMin, audioBufferMs)}"]);
        if (screenOff)
            args.Add("--turn-screen-off");
        return args;
    }

    /// <summary>KiteOS sessions.mirror_args: the phone's own screen, no sound (the sound has its own stream).</summary>
    public static List<string> MirrorArgs(string serial, string label, string mode = "balanced", (int W, int H)? window = null,
        bool screenOff = false, string? rate = null, string codec = "h264", int bufferMs = 0, int? fps = null,
        bool encoderOptions = true)
    {
        var (modeFps, most) = Profiles.GetValueOrDefault(mode, Profiles["balanced"]);
        var f = fps ?? modeFps;             // StreamProfile's, Battery saver's 30 in it
        var args = new List<string> { "--serial=" + serial };
        if (window is { } w)
            args.Add($"--max-size={Math.Max(w.W, w.H)}");
        args.AddRange([
            "--keyboard=sdk", "--raw-key-events",             // as for apps: text input is lost when embedded
            "--window-title=" + (Text.CleanText(label) is { Length: > 0 } l ? l : "Phone"),
            $"--max-fps={f}",
            "--video-codec=" + (codec is "h264" or "h265" ? codec : "h264"),
            $"--video-buffer={Math.Max(0, bufferMs)}",
            "--video-bit-rate=" + (rate ?? most),
            "--no-audio", "--no-terminal-title", "--print-fps",
        ]);
        if (encoderOptions)
            args.Add("--video-codec-options=" + EncoderOptions);
        if (screenOff)
            args.Add("--turn-screen-off");
        return args;
    }

    /// <summary>KiteOS sessions.sound_args: the phone's sound on its own, one per phone while it is connected.</summary>
    public static List<string> SoundArgs(string serial, string audioRate = "128K", int audioBufferMs = AudioBufferMin) =>
    [
        "--serial=" + serial, "--no-video", "--no-window", "--no-control",
        "--audio-bit-rate=" + audioRate,
        $"--audio-buffer={Math.Max(AudioBufferMin, audioBufferMs)}",
        $"--audio-output-buffer={AudioOutputBuffer}",
        "--no-terminal-title",
    ];

    /// <summary>Windows: scrcpy's own window starts off-screen (it is taken into the frame as soon as it shows), so
    /// it never flashes on screen on its own. The size only goes with a fixed display: scrcpy 5 refuses
    /// --window-width/--window-height with --flex-display (found on the emulator, 2026-12-09); the frame sizes the
    /// adopted window either way.</summary>
    public static List<string> HiddenWindowArgs(int width, int height, bool flex = false) => flex
        ? ["--window-borderless", "--window-x=-32000", "--window-y=-32000"]
        :
        [
            "--window-borderless", "--window-x=-32000", "--window-y=-32000",
            $"--window-width={Math.Max(1, width)}", $"--window-height={Math.Max(1, height)}",
        ];

    [GeneratedRegex(@"inet (\d+\.\d+\.\d+\.\d+)/")] private static partial Regex Inet();

    /// <summary>`ip -f inet addr show wlan0` -> the phone's Wi-Fi address, or null.</summary>
    public static string? ParseWlanIp(string? text)
    {
        var m = Inet().Match(text ?? "");
        return m.Success ? m.Groups[1].Value : null;
    }

    [GeneratedRegex(@"^\s*([-*])\s+(.*?)\s{2,}([A-Za-z][\w.]*)\s*$")] private static partial Regex ListLine();

    /// <summary>`scrcpy --list-apps`: " * Label   package" (system app) or " - Label   package".</summary>
    public static List<AppRecord> ParseListApps(string? text)
    {
        var output = new List<AppRecord>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var m = ListLine().Match(raw.TrimEnd('\r'));
            if (m.Success && Names.ValidPackage(m.Groups[3].Value))
                output.Add(new AppRecord(m.Groups[3].Value, m.Groups[2].Value.Trim(), m.Groups[1].Value == "*"));
        }
        return output;
    }

    [GeneratedRegex(@"ERROR:\s*(.*)")] private static partial Regex ErrorLine();

    /// <summary>KiteOS sessions.failure_reason: the words when a phone app would not open, from scrcpy's log.</summary>
    public static string FailureReason(string log)
    {
        var low = log.ToLowerInvariant();
        if (low.Contains("device") && (low.Contains("not found") || low.Contains("disconnected") || low.Contains("offline")
                                       || low.Contains("could not find any adb device")))
            return "The phone is not connected.";
        if (low.Contains("unauthorized"))
            return "The phone has not allowed this computer yet. Check the phone's screen.";
        if (low.Contains("new-display") && (low.Contains("not supported") || low.Contains("android 10")))
            return "This phone cannot open apps in their own window (Android 10 or newer is needed).";
        if (low.Contains("start-app") && low.Contains("android 11"))
            return "This phone cannot open apps from here (Android 11 or newer is needed).";
        var errors = log.Split('\n').Select(l => ErrorLine().Match(l)).Where(m => m.Success).ToList();
        if (errors.Count > 0)
            return Text.CleanText(errors[^1].Groups[1].Value, 160);
        return "The app could not be opened.";
    }

    [GeneratedRegex(@"Dropping \w+ event targeting \S+ ([A-Za-z][\w.]*)/\S+ .*DROP_INPUT")] private static partial Regex Dropped();
    [GeneratedRegex(@"name=[0-9a-f]+ ([A-Za-z][\w.]*)/\S+, id=\d+, displayId=(\d+), inputConfig=([^,]*),.*?ActivityRecord\{\S+ u\d+ \S+ t(\d+)\}")]
    private static partial Regex WindowLine();

    /// <summary>A logcat line of InputDispatcher dropping input for a protected window -> that app's package.</summary>
    public static string? DroppedPackage(string? line)
    {
        var m = Dropped().Match(line ?? "");
        return m.Success ? m.Groups[1].Value : null;
    }

    internal sealed record AppWindow(int Display, int Task, bool Sensitive, bool Drop);

    /// <summary>`dumpsys input` -> PACKAGE's windows.</summary>
    public static List<AppWindow> AppWindows(string? text, string package)
    {
        var output = new List<AppWindow>();
        foreach (Match m in WindowLine().Matches(text ?? ""))
            if (m.Groups[1].Value == package)
            {
                var config = m.Groups[3].Value;
                output.Add(new AppWindow(int.Parse(m.Groups[2].Value), int.Parse(m.Groups[4].Value),
                    config.Contains("SENSITIVE_FOR_PRIVACY", StringComparison.Ordinal), config.Contains("DROP_INPUT", StringComparison.Ordinal)));
            }
        return output;
    }

    [GeneratedRegex(@"^INFO: (\d+) fps\b")] private static partial Regex FpsLine();

    /// <summary>scrcpy --print-fps's line ("INFO: 30 fps") -> the frames shown in the last second, else null.</summary>
    public static int? FpsOf(string? line)
    {
        var m = FpsLine().Match((line ?? "").Trim());
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    [GeneratedRegex(@"\(id=(\d+)\)")] private static partial Regex DisplayId();

    /// <summary>scrcpy's "New display: 1080x2400/420 (id=12)" -> 12 (for the Back key fallback).</summary>
    public static int? NewDisplayId(string? line)
    {
        if (line is null || !line.Contains("New display", StringComparison.Ordinal))
            return null;
        var m = DisplayId().Match(line);
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    // Back at an app's first screen (owner, 2026-12-15: "dont let the app back to blank screen"; KiteOS
    // client/server.py): Android closes the app, or puts its task behind, and the app's own display is left empty.
    // A moment after the last Back the agent asks the phone once whether the app still shows there
    // (AppShownCommand: its displays and their tasks), and if not starts it again on that display (START_APP
    // without "+", so it is never stopped first): its task comes back, or the app opens at its first screen.
    public const string AppShownCommand = "dumpsys activity activities | grep -E '^Display #|\\* Task\\{'";
    /// <summary>Seconds after the last Back before the phone is asked (Android's closing animation first).</summary>
    public const double BackCheck = 0.7;

    /// <summary>KiteOS app_shown: in `dumpsys activity activities` (or AppShownCommand's lines), does PACKAGE have a
    /// visible task on DISPLAY_ID? False when that display lists none (the app closed) or only hidden ones (its task
    /// put behind).</summary>
    public static bool AppShown(string? text, int displayId, string package)
    {
        bool mine = false;
        var tag = $"Display #{displayId.ToString(CultureInfo.InvariantCulture)} ";
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("Display #", StringComparison.Ordinal))
                mine = line.StartsWith(tag, StringComparison.Ordinal);
            else if (mine && line.Contains("* Task{", StringComparison.Ordinal))
            {
                var cut = line.IndexOf("visibleRequested", StringComparison.Ordinal);
                if (!(cut < 0 ? line : line[..cut]).Contains("visible=true", StringComparison.Ordinal))
                    continue;
                if (line.Contains($":{package} ", StringComparison.Ordinal) || line.Contains($"={package}/", StringComparison.Ordinal) ||
                    line.Contains($":{package}}}", StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    /// <summary>KiteOS sessions.close_task_command: takes PACKAGE's tasks off the phone's recent apps, unless the
    /// phone's own screen shows that app (EVEN_IN_USE: it is there only because KiteOS handed it over).</summary>
    public static string CloseTaskCommand(string package, bool evenInUse = false)
    {
        var pat = package.Replace(".", "\\.");
        var keep = evenInUse ? "" :
            "top=$(dumpsys activity activities 2>/dev/null | grep -m1 topResumedActivity); " +
            $"case \"$top\" in *' {package}/'*) exit 0;; esac; ";
        return keep + "for t in $(dumpsys activity recents 2>/dev/null | " +
               $"sed -n 's/.*Task{{[0-9a-f]* #\\([0-9]*\\) .*[AI]=[0-9]*:{pat}[ }}].*/\\1/p'); " +
               "do am stack remove $t; done";
    }

    // Kept for the tests and the Back fallback: the integer as text.
    public static string Num(double x) => I(x);
}
