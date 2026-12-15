// What the agent asks scrcpy for (Streaming.ScrcpyArgs / MirrorArgs: the scrcpy.exe command line) as our own
// client's request and scrcpy-server's command line (scrcpy app/src/server.c execute_server, server Options.java;
// the macOS edition's ServerArguments.swift). The agent keeps building scrcpy's arguments, so both ways of showing
// a phone app (our own picture, or scrcpy.exe as before) start from the same settings.
//
//   --new-display=WxH/dpi       new_display=WxH/dpi         (apps)
//   --flex-display              flex_display=true           (the display follows the window: RESIZE_DISPLAY)
//   --max-size=N                max_size=N
//   --no-vd-system-decorations  vd_system_decorations=false
//   --display-ime-policy=hide   display_ime_policy=hide
//   --max-fps, --video-codec, --video-bit-rate, --video-codec-options   the same, bit rates in bits
//   --start-app=[+]pkg          a START_APP control message once connected
//   --turn-screen-off           SET_DISPLAY_POWER(off) once connected
//   --video-buffer=N            our own picture's buffer (client side)
//   (always)                    audio=false (the sound is its own scrcpy), clipboard_autosync=false (the companion)
using System.Globalization;

namespace KitePhone.Stream;

public sealed record StreamRequest
{
    public string Serial { get; init; } = "";
    public string? NewDisplay { get; init; }
    public bool Flex { get; init; }
    public int MaxSize { get; init; }
    public int MaxFps { get; init; }
    public string Codec { get; init; } = "h264";
    public long BitRate { get; init; }
    public string CodecOptions { get; init; } = "";
    public string? StartApp { get; init; }
    public bool ScreenOff { get; init; }
    public int VideoBufferMs { get; init; }
    public bool SystemDecorations { get; init; } = true;
    public string? ImePolicy { get; init; }
    public string Title { get; init; } = "";
    /// <summary>The phone's own screen in pixels (either order), or null: a display or video is never asked for
    /// beyond it (owner, 2026-12-11: the laptop scales the picture up instead).</summary>
    public (int W, int H)? PhoneScreen { get; init; }
    /// <summary>The share of the window's pixels the phone draws (its picture quality / 100, ServerArgs.Shared);
    /// a following display keeps it when the window changes size.</summary>
    public double Share { get; init; } = ServerArgs.Share;

    /// <summary>The app's package (an app on its own display), else null (the phone's own screen).</summary>
    public string? Package => StartApp is { Length: > 0 } s ? s.TrimStart('+') : null;
}

public static class ServerArgs
{
    public const string ServerVersion = "5.0.1";

    /// <summary>"8M", "256K", "4000000" -> bits per second; 0 when it does not read.</summary>
    public static long Rate(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
            return 0;
        long k = 1;
        var last = char.ToUpperInvariant(text[^1]);
        if (last == 'K') { k = 1000; text = text[..^1]; }
        else if (last == 'M') { k = 1_000_000; text = text[..^1]; }
        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v > 0 ? v * k : 0;
    }

    /// <summary>scrcpy.exe's arguments as a request (arguments for scrcpy's own window and keyboard are left out).</summary>
    public static StreamRequest FromScrcpyArgs(IEnumerable<string> argv)
    {
        var r = new StreamRequest();
        foreach (var a in argv)
        {
            var eq = a.IndexOf('=');
            var (name, value) = eq < 0 ? (a, "") : (a[..eq], a[(eq + 1)..]);
            int Int() => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
            r = name switch
            {
                "--serial" => r with { Serial = value },
                "--new-display" => r with { NewDisplay = value },
                "--flex-display" => r with { Flex = true },
                "--max-size" => r with { MaxSize = Int() },
                "--max-fps" => r with { MaxFps = Int() },
                "--video-codec" => r with { Codec = value == "h265" ? "h265" : "h264" },
                "--video-bit-rate" => r with { BitRate = Rate(value) },
                "--video-codec-options" => r with { CodecOptions = value },
                "--start-app" => r with { StartApp = value },
                "--turn-screen-off" => r with { ScreenOff = true },
                "--video-buffer" => r with { VideoBufferMs = Math.Max(0, Int()) },
                "--no-vd-system-decorations" => r with { SystemDecorations = false },
                "--display-ime-policy" => r with { ImePolicy = value },
                "--window-title" => r with { Title = value },
                _ => r,
            };
        }
        return r;
    }

    /// <summary>One file per session on the phone: the server deletes its own file as it starts.</summary>
    public static string DevicePath(uint scid) => $"/data/local/tmp/kitephone-{scid:x8}.jar";

    public static string SocketName(uint scid) => $"scrcpy_{scid:x8}";

    /// <summary>scrcpy's validate_string: no shell-special characters in a value.</summary>
    public static bool ValidValue(string s) => s.IndexOfAny(" ;'\"*$?&`#\\|<>[]{}()!~\r\n".ToCharArray()) < 0;

    /// <summary>The server's own arguments (after com.genymobile.scrcpy.Server): the version, then key=value, only
    /// what differs from the server's defaults (as scrcpy does).</summary>
    public static List<string> ServerOptions(StreamRequest r, uint scid)
    {
        var a = new List<string> { ServerVersion, $"scid={scid:x8}", "log_level=info", "audio=false" };
        if (r.BitRate > 0) a.Add($"video_bit_rate={r.BitRate}");
        if (r.Codec == "h265") a.Add("video_codec=h265");
        if (r.MaxSize > 0) a.Add($"max_size={r.MaxSize}");
        if (r.MaxFps > 0) a.Add($"max_fps={r.MaxFps}");
        a.Add("tunnel_forward=true");
        if (r.CodecOptions.Length > 0)
        {
            if (!ValidValue(r.CodecOptions))
                throw new ArgumentException($"Invalid server param: [{r.CodecOptions}]");
            a.Add("video_codec_options=" + r.CodecOptions);
        }
        a.Add("clipboard_autosync=false");
        if (r.NewDisplay is { Length: > 0 } nd)
        {
            if (!ValidValue(nd))
                throw new ArgumentException($"Invalid display size: {nd}");
            a.Add("new_display=" + nd);
            if (r.Flex) a.Add("flex_display=true");
            if (r.ImePolicy is { Length: > 0 } ime && ValidValue(ime)) a.Add("display_ime_policy=" + ime);
            if (!r.SystemDecorations) a.Add("vd_system_decorations=false");
        }
        return a;
    }

    /// <summary>adb's words after "shell": CLASSPATH=... app_process / com.genymobile.scrcpy.Server options. adb
    /// joins them with spaces for the phone's sh; every value is checked above, so none needs quoting.</summary>
    public static List<string> ShellWords(StreamRequest r, uint scid) =>
        ["CLASSPATH=" + DevicePath(scid), "app_process", "/", "com.genymobile.scrcpy.Server", .. ServerOptions(r, scid)];

    /// <summary>A window's picture quality, chosen from its title bar's quality button (KiteOS QUALITY_STEPS, owner
    /// 2026-12-14: "the % quality like in the kiteos"): the share of the window's pixels the phone draws, for that
    /// window only. Every window opens at Settings' Picture quality, or with Automatic at DefaultQuality (QualityFor).</summary>
    public static readonly int[] QualitySteps = [100, 90, 80, 70, 60, 50];
    public const int DefaultQuality = 80;

    /// <summary>How much of the window's pixels the phone draws when nothing else is said (DefaultQuality): asking
    /// a phone for a whole full-screen window makes its encoder struggle or fail (a green picture), so it draws
    /// fewer and Windows scales the picture up on the GPU. The dpi falls with the pixels, so one dp stays the same
    /// size on the screen. (70 % until 1.1.4, as the macOS edition; 80 % since, as KiteOS.)</summary>
    public const double Share = DefaultQuality / 100.0;

    /// <summary>KiteOS default_quality: a window's quality when it opens on a screen at SCALE (1.0 = 96 dpi):
    /// DefaultQuality, or the next step up that still draws one pixel a point (100 on a screen at 1x).</summary>
    public static int QualityFor(double scale) => QualityFor(scale, 0);

    /// <summary>KiteOS default_quality(scale, chosen): CHOSEN when it is a step (Settings' Picture quality), else as
    /// QualityFor(SCALE) (Automatic, 0).</summary>
    public static int QualityFor(double scale, int chosen)
    {
        if (IsQualityStep(chosen))
            return chosen;
        scale = Math.Min(Math.Max(scale <= 0 ? 1.0 : scale, 1.0), 4.0);
        foreach (var q in QualitySteps.Where(q => q >= DefaultQuality).OrderBy(q => q))
            if (scale * q / 100.0 >= 1.0 - 1e-9)
                return q;
        return 100;
    }

    public static bool IsQualityStep(int quality) => Array.IndexOf(QualitySteps, quality) >= 0;

    /// <summary>scrcpy's own advice when an encoder refuses a size (doc/video.md, "-m1920"): the longest side.</summary>
    public const int MaxSide = 1920;

    /// <summary>The flex display's size for a picture area of W × H screen pixels: SHARE of them, then both sides
    /// shrink together so the longer is at most MAXSIDE (scrcpy-server only clips the long side, which changes the
    /// shape), multiples of 8 (what encoders like), at least 8.</summary>
    public static (int W, int H)? DisplayPixels(int w, int h, int maxSide = MaxSide, double share = Share,
        (int W, int H)? phoneScreen = null)
    {
        if (w < 1 || h < 1)
            return null;
        double fw = w * share, fh = h * share, longSide = Math.Max(fw, fh);
        double k = 1;
        if (maxSide > 0 && longSide > maxSide)
            k = maxSide / longSide;
        // never wider or taller than the phone's own screen as it stands (a landscape window on a portrait phone
        // is limited by its width: encoders are made for the screen they sit behind)
        if (phoneScreen is { W: > 0, H: > 0 } ps)
            k = Math.Min(k, Math.Min(ps.W / (fw * k) * k, ps.H / (fh * k) * k));
        fw *= k;
        fh *= k;
        int Eight(double v) => Math.Max(8, (int)Math.Round(v / 8) * 8);
        return (Math.Min(Eight(fw), 0xFFF8), Math.Min(Eight(fh), 0xFFF8));
    }

    /// <summary>The request with the phone drawing SHARE of the window's pixels: a following display's "WxH/dpi"
    /// (the dpi scaled the same way), the video's max_size, and Share for later resizes. A display of the phone's own size (phone-size mode)
    /// is the phone's and stays; its video is scaled through max_size.</summary>
    public static StreamRequest Shared(StreamRequest r, double share = Share)
    {
        r = r with { Share = share };
        if (r.Flex && r.NewDisplay is { } nd && ParseDisplay(nd) is { } d &&
            DisplayPixels(d.W, d.H, MaxSide, share, r.PhoneScreen) is { } px)
        {
            var k = (double)Math.Max(px.W, px.H) / Math.Max(d.W, d.H);
            var dpi = Math.Max(60, (int)Math.Round(d.Dpi * k));
            r = r with { NewDisplay = $"{px.W}x{px.H}/{dpi}" };
        }
        if (r.MaxSize > 0)
        {
            var most = r.PhoneScreen is { W: > 0, H: > 0 } ps ? Math.Min(MaxSide, Math.Max(ps.W, ps.H)) : MaxSide;
            r = r with { MaxSize = Math.Min(most, Math.Max(8, (int)Math.Round(r.MaxSize * share / 8) * 8)) };
        }
        return r;
    }

    /// <summary>"WxH/dpi" as numbers, or null.</summary>
    public static (int W, int H, int Dpi)? ParseDisplay(string text)
    {
        var parts = text.Split('/');
        var size = parts[0].Split('x');
        if (parts.Length != 2 || size.Length != 2 ||
            !int.TryParse(size[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) ||
            !int.TryParse(size[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var dpi) ||
            w < 1 || h < 1 || dpi < 1)
            return null;
        return (w, h, dpi);
    }
}
