// Ports of KiteOS test_phone_core.py's sessions tests: scrcpy's command line, display sizes, stream profiles, and
// the Windows link measurement (per-reply ping times instead of ping's summary line).
using KitePhone.Agent;

namespace KitePhone.Tests;

public static class StreamingTests
{
    static readonly LinkQuality Clean = new(4.0, 2.0, 0.0);
    static readonly LinkQuality Infinix = new(70.793, 57.465, 0.0);     // KiteOS PING fixture, as parse_ping read it

    public static void ScrcpyArgs()
    {
        var a = Streaming.ScrcpyArgs("emulator-5554", "com.whatsapp", "WhatsApp", "saving");
        foreach (var x in new[] { "--serial=emulator-5554", "--start-app=com.whatsapp", "--max-fps=30", "--new-display=360x640/160",
                     "--flex-display", "--no-vd-system-decorations", "--keyboard=sdk", "--raw-key-events", "--display-ime-policy=hide",
                     "--window-title=WhatsApp" })
            Assert.True(a.Contains(x), x);
        Assert.False(a.Contains("--no-audio") || a.Contains("--turn-screen-off"));
        Assert.True(Streaming.ScrcpyArgs("s", "com.x", "X", screenOff: true).Contains("--turn-screen-off"));
        a = Streaming.ScrcpyArgs("s", "com.x", "X\nY", "ac", audio: false, restart: true, size: "720x1280/320");
        foreach (var x in new[] { "--new-display=720x1280/320", "--start-app=+com.x", "--max-fps=30", "--no-audio", "--video-bit-rate=8M", "--window-title=X Y" })
            Assert.True(a.Contains(x), x);
        Assert.True(Streaming.ScrcpyArgs("s", "com.x", "X", "ac", rate: "3M").Contains("--video-bit-rate=3M"));
    }

    public static void BitRateFollowsTheConnection()
    {
        Assert.Equal("16M", Streaming.BitRate("ac", "cable"));
        Assert.Equal("16M", Streaming.BitRate("balanced", "cable"));
        Assert.Equal("6M", Streaming.BitRate("ac", "wifi", 65));
        Assert.Equal("2M", Streaming.BitRate("ac", "wifi", 19));
        Assert.Equal("6M", Streaming.BitRate("ac", "wifi", 390, Clean));
        Assert.Equal("4M", Streaming.BitRate("balanced", "wifi", 390, Clean));
        Assert.Equal("4M", Streaming.BitRate("ac", "wifi", null));
        Assert.Equal("4M", Streaming.BitRate("ac", "wifi", 65, new LinkQuality(0, 120.0, 0.0)));
        Assert.Equal("2M", Streaming.BitRate("saving", "wifi", 65));
        Assert.Equal("2M", Streaming.BitRate("saving", "cable"));
    }

    public static void ListAppsAndFailures()
    {
        var apps = Streaming.ParseListApps("[server] INFO: List of apps:\n" +
                                           " * Settings                        com.android.settings\n" +
                                           " - WhatsApp                        com.whatsapp\n" +
                                           " - Two  Spaces  Name               org.example.two\n" +
                                           " - bad                             ../../x\n");
        Assert.Seq([new AppRecord("com.android.settings", "Settings", true), new AppRecord("com.whatsapp", "WhatsApp"),
            new AppRecord("org.example.two", "Two  Spaces  Name")], apps);
        Assert.Contains("not connected", Streaming.FailureReason("ERROR: Could not find any ADB device"));
        Assert.Contains("allowed", Streaming.FailureReason("adb: device unauthorized."));
        Assert.Equal("Server died", Streaming.FailureReason("ERROR: Something odd\nERROR: Server died"));
        Assert.Equal("The app could not be opened.", Streaming.FailureReason(""));
    }

    public static void DisplayFollowsScreenScale()
    {
        Assert.Equal("360x640/160", Streaming.DisplaySize());
        Assert.Equal("720x1280/320", Streaming.DisplaySize(2));
        Assert.Equal("448x800/200", Streaming.DisplaySize(1.25));
        Assert.Equal("344x608/152", Streaming.DisplaySize(1, 700));
        Assert.Equal("216x384/96", Streaming.DisplaySize(1, 300));
        Assert.Equal("360x640/160", Streaming.DisplaySize(0.5));
    }

    public static void WindowsTakeThePhonesShape()
    {
        var infinix = Streaming.ParsePhoneScreen("Physical size: 1080x2400\nPhysical density: 420")!;
        Assert.Seq([1080, 2400, 420], infinix);
        Assert.Equal((411, 914), Streaming.PhoneScreenDp(infinix));
        Assert.Equal(("1080x2400/420", ((int, int)?)(432, 968)), Streaming.NewDisplay(infinix, 1.25, 864.0, follow: false));
        Assert.Equal(("512x968/200", ((int, int)?)null), Streaming.NewDisplay(infinix, 1.25, 864.0));
        Assert.Equal((410, 774), Streaming.WindowPoints(1.25, 864.0, (411, 914), follow: true));
        Assert.Equal("408x912/160", Streaming.FollowDisplay(1, null, (411, 914)));
        Assert.Equal((346, 774), Streaming.WindowPoints(1.25, 864.0, Streaming.PhoneScreenDp(infinix)));
        Assert.Equal(("448x800/200", ((int, int)?)null), Streaming.NewDisplay(null, 1.25));
        Assert.Seq([720, 1600, 320], Streaming.ParsePhoneScreen("Physical size: 1080x2400\nOverride size: 720x1600\nPhysical density: 420\nOverride density: 320")!);
        Assert.Seq([1080, 2400, 420], Streaming.ParsePhoneScreen("Physical size: 2400x1080\nPhysical density: 420")!);
        Assert.Null(Streaming.ParsePhoneScreen(""));
        var a = Streaming.ScrcpyArgs("s", "com.x", "X", size: "1080x2400/420", window: (432, 968));
        Assert.True(a.Contains("--new-display=1080x2400/420") && a.Contains("--max-size=968") && !a.Contains("--flex-display"));
        Assert.True(Streaming.ScrcpyArgs("s", "com.x", "X").Contains("--flex-display"));
    }

    public static void WindowsTitleRoom()
    {
        // Windows' work area leaves out the taskbar: only the frame's title bar and a margin come off
        var (w, h) = Streaming.Pixels(Streaming.FollowDisplay(1.0, 1040, (411, 914), Streaming.TitleRoomWindows));
        Assert.Equal((408, 912), (w, h));          // room enough for the phone's whole height
        (w, h) = Streaming.Pixels(Streaming.FollowDisplay(1.0, 700, (411, 914), Streaming.TitleRoomWindows));
        Assert.Equal((408, 656), (w, h));          // 700 - 42 = 658 dp, to a multiple of 8
        var hidden = Streaming.HiddenWindowArgs(408, 656);
        Assert.Seq(["--window-borderless", "--window-x=-32000", "--window-y=-32000", "--window-width=408", "--window-height=656"], hidden);
        // scrcpy 5 refuses a window size with --flex-display
        Assert.Seq(["--window-borderless", "--window-x=-32000", "--window-y=-32000"], Streaming.HiddenWindowArgs(408, 656, flex: true));
    }

    public static void CodecFromThePhonesEncoders()
    {
        var infinix = "    --video-codec=h264 --video-encoder=c2.mtk.avc.encoder             (hw) [vendor]\n" +
                      "    --video-codec=h264 --video-encoder=c2.android.avc.encoder         (sw)\n" +
                      "    --video-codec=h265 --video-encoder=c2.mtk.hevc.encoder            (hw) [vendor]\n" +
                      "    --video-codec=h265 --video-encoder=c2.android.hevc.encoder        (sw)\n" +
                      "    --video-codec=av1 --video-encoder=c2.android.av1.encoder          (sw)\n";
        Assert.True(Streaming.ParseEncoders(infinix).SetEquals(["h264", "h265"]));
        Assert.Equal("h265", Streaming.BestCodec(Streaming.ParseEncoders(infinix)));
        Assert.Equal("h264", Streaming.BestCodec(new HashSet<string> { "h264" }));
        Assert.Equal("h264", Streaming.BestCodec(Streaming.ParseEncoders("")));
        Assert.True(Streaming.ScrcpyArgs("s", "com.x", "X", codec: "h265").Contains("--video-codec=h265"));
        Assert.True(Streaming.ScrcpyArgs("s", "com.x", "X", codec: "vp9").Contains("--video-codec=h264"));
    }

    public static void VideoBufferOnlyOverWifi()
    {
        Assert.True(Streaming.VideoBuffer("wifi") == 50 && Streaming.VideoBuffer("cable") == 0);
        Assert.True(Streaming.ScrcpyArgs("s", "com.x", "X", bufferMs: 50).Contains("--video-buffer=50"));
        Assert.True(Streaming.ScrcpyArgs("s", "com.x", "X").Contains("--video-buffer=0"));
    }

    public static void LinkMeasuredByPingReplies()
    {
        // six replies, one lost: delay, jitter (Linux ping's mdev: the standard deviation) and loss
        var q = LinkQuality.FromReplies([10, 20, 30, null, 20, 20])!;
        Assert.Equal(20.0, q.Rtt);
        Assert.Equal(6.325, q.Jitter);
        Assert.Equal(16.667, q.Loss);
        Assert.Null(LinkQuality.FromReplies([null, null, null]));      // unreachable: Linux prints no rtt line
        Assert.Null(LinkQuality.FromReplies([]));
        var steady = LinkQuality.FromReplies([4, 4, 4, 4, 4, 4])!;
        Assert.True(steady.Jitter == 0 && steady.Loss == 0);
        Assert.Seq([10.0, 20.0, 30.0, 20.0, 20.0], q.Rtts);
    }

    // the video buffer from the last five minutes' replies, not from one ping (KiteOS link_spread, pooled_quality)
    public static void BufferFollowsTheLastMinutes()
    {
        Assert.Null(LinkQuality.SpreadOf([5, 9]));                       // too few to say
        Assert.Equal(90.0, LinkQuality.SpreadOf([10, 12, 14, 11, 13, 15, 100, 300, 12, 11, 10]));
        static LinkQuality At(double time, params double?[] rtts) => LinkQuality.FromReplies(rtts)! with { Time = time };
        var rough = At(1000, 10, 80, 150, 200, 30, 90);
        var calm = At(1100, 8, 9, 8, 10, 9, 8);
        Assert.Null(LinkQuality.Pooled([], 1100));
        var pooled = LinkQuality.Pooled([rough, calm], 1100)!;
        Assert.Equal(calm.Rtt, pooled.Rtt);                              // the latest measurement ...
        Assert.Equal(142.0, pooled.Spread);                              // ... with the spread of both (150 less 8)
        Assert.Equal(0, Streaming.StreamProfile("ac", "wifi", 400, calm).BufferMs);
        Assert.Equal(140, Streaming.StreamProfile("ac", "wifi", 400, pooled).BufferMs);
        Assert.Equal(1.0, LinkQuality.Pooled([rough, calm], 1301)!.Spread);   // the rough one is over five minutes old
        Assert.Equal(250, Streaming.StreamProfile("ac", "wifi", 400, pooled with { Spread = 900 }).BufferMs);
    }

    // this computer's own Wi-Fi leg (KiteOS slower_link, on_24ghz; owner, 2026-12-12)
    public static void BitRateFollowsTheSlowerWifiLeg()
    {
        Assert.Equal(40, Streaming.SlowerLink(259, new HostLink(40, true)));
        Assert.Equal(30, Streaming.SlowerLink(30, new HostLink(520, false)));
        Assert.Equal(30, Streaming.SlowerLink(30, null));
        Assert.Equal(520, Streaming.SlowerLink(null, new HostLink(520, false)));
        Assert.Null(Streaming.SlowerLink(null, new HostLink(null, false)));
        Assert.Equal("6M", Streaming.BitRate("ac", "wifi", 259, Clean, new HostLink(520, false)));
        Assert.Equal("4M", Streaming.BitRate("ac", "wifi", 259, Clean, new HostLink(45, false)));
        Assert.Equal("3M", Streaming.BitRate("ac", "wifi", 259, Clean, new HostLink(144, true)));       // on 2.4 GHz
        Assert.Equal("16M", Streaming.BitRate("ac", "cable", null, null, new HostLink(11, true)));
        Assert.Equal("2M", Streaming.BitRate("saving", "wifi", 259, Clean, new HostLink(520, false)));
        Assert.Equal((20, "2M", 0), Streaming.StreamProfile("ac", "wifi", 390, Clean, new HostLink(11, true)));   // a poor one
        // Windows' numbers: channel 1 to 14 is 2.4 GHz, unless it is too fast for it (6 GHz counts from 1 again)
        Assert.Equal(new HostLink(144, true), HostWifi.Link(144, 6));
        Assert.Equal(new HostLink(520, false), HostWifi.Link(520, 40));
        Assert.Equal(new HostLink(2400, false), HostWifi.Link(2400, 5));
        Assert.Equal(new HostLink(null, false), HostWifi.Link(0, null));
    }

    // owner, 2026-12-16: a rate chosen is used in every mode and on every link
    public static void MaximumFrameRate()
    {
        static int Fps(string mode, string how, int most, int link = 390) =>
            Streaming.StreamProfile(mode, how, link, Clean, maxFps: most).Fps;
        foreach (var mode in new[] { "ac", "full", "balanced" })
        {
            Assert.Equal((30, 60), (Fps(mode, "wifi", 0), Fps(mode, "cable", 0)), mode);          // automatic: as before
            Assert.Seq([60, 45, 15], new[] { 60, 45, 15 }.Select(m => Fps(mode, "wifi", m)));     // up as well as down
            Assert.Seq([60, 30, 15], new[] { 60, 30, 15 }.Select(m => Fps(mode, "cable", m)));
        }
        Assert.Equal((30, 30, 20), (Fps("saving", "wifi", 0), Fps("saving", "cable", 0), Fps("ac", "wifi", 0, 11)));
        Assert.Equal((60, 60, 60), (Fps("saving", "wifi", 60), Fps("saving", "cable", 60), Fps("ac", "wifi", 60, 11)));
        // the rest of the profile is the connection's
        Assert.Equal((60, "2M", 0), Streaming.StreamProfile("saving", "wifi", 390, Clean, maxFps: 60));
        Assert.True(Streaming.ScrcpyArgs("s", "com.x", "X", "saving", fps: 60).Contains("--max-fps=60"));
        Assert.True(Streaming.MirrorArgs("s", "P", "saving", fps: 60).Contains("--max-fps=60"));
    }

    public static void StreamAdjustsToTheConnection()
    {
        Assert.Equal((30, "6M", 60), Streaming.StreamProfile("ac", "wifi", 65, Infinix));
        Assert.Equal((60, "16M", 0), Streaming.StreamProfile("ac", "cable"));
        Assert.Equal((30, "2M", 0), Streaming.StreamProfile("saving", "cable"));
        Assert.Equal((30, "6M", 0), Streaming.StreamProfile("ac", "wifi", 400, Clean));
        Assert.Equal((30, "6M", 20), Streaming.StreamProfile("ac", "wifi", 80, new LinkQuality(0, 20.0, 0.0)));
        Assert.Equal((30, "4M", 180), Streaming.StreamProfile("ac", "wifi", 65, new LinkQuality(150.0, 180.0, 3.0)));
        Assert.Equal((20, "2M", 40), Streaming.StreamProfile("ac", "wifi", 19, new LinkQuality(90.0, 40.0, 6.0)));
        Assert.Equal((30, "2M", 60), Streaming.StreamProfile("saving", "wifi", 65, Infinix));
        Assert.Equal((30, "4M", 50), Streaming.StreamProfile("ac", "wifi", null, null));
        var a = Streaming.ScrcpyArgs("s", "com.x", "X", "ac", fps: 20, rate: "2M", bufferMs: 40);
        Assert.True(a.Contains("--max-fps=20") && a.Contains("--video-bit-rate=2M") && a.Contains("--video-buffer=40"));
        Assert.True(Streaming.ScrcpyArgs("s", "com.x", "X", "saving").Contains("--max-fps=30"));
    }

    public static void AudioFollowsTheConnectionAndThePicture()
    {
        Assert.Equal(("256K", 50), Streaming.AudioSettings("cable"));
        Assert.Equal(("128K", 50), Streaming.AudioSettings("wifi", 72, new LinkQuality(0, 20.0, 0.0), 20));
        Assert.Equal(("128K", 50), Streaming.AudioSettings("wifi", 390, new LinkQuality(0, 2.0, 0.0), 0));
        Assert.Equal(("128K", 120), Streaming.AudioSettings("wifi", 72, new LinkQuality(0, 120.0, 0.0), 120));
        Assert.Equal(("64K", 50), Streaming.AudioSettings("wifi", 19, null, 50));
        Assert.Equal(("64K", 60), Streaming.AudioSettings("wifi", 72, new LinkQuality(0, null, 6.0), 60));
        Assert.Equal(("64K", 50), Streaming.AudioSettings("cable", mode: "saving"));
        var a = Streaming.ScrcpyArgs("s", "com.x", "X", audioRate: "64K", audioBufferMs: 120);
        Assert.True(a.Contains("--audio-bit-rate=64K") && a.Contains("--audio-buffer=120"));
        a = Streaming.ScrcpyArgs("s", "com.x", "X", audio: false);
        Assert.True(a.Contains("--no-audio") && !a.Any(x => x.StartsWith("--audio-", StringComparison.Ordinal)));
    }

    public static void PhoneWifiAddress()
    {
        var output = "30: wlan0: <BROADCAST,MULTICAST,UP,LOWER_UP> mtu 1500 qdisc mq state UP group default qlen 3000\n" +
                     "    inet 192.168.0.181/24 brd 192.168.0.255 scope global wlan0\n" +
                     "       valid_lft forever preferred_lft forever";
        Assert.Equal("192.168.0.181", Streaming.ParseWlanIp(output));
        Assert.Null(Streaming.ParseWlanIp("Device \"wlan0\" does not exist."));
    }

    public static void EncoderSettingsForASteadyStream()
    {
        Assert.True(Streaming.ScrcpyArgs("s", "com.x", "X", size: "512x968/200")
            .Contains("--video-codec-options=priority:int=0,i-frame-interval:int=60,latency:int=1"));
        Assert.False(Streaming.ScrcpyArgs("s", "com.x", "X", size: "512x968/200", encoderOptions: false)
            .Any(x => x.StartsWith("--video-codec-options", StringComparison.Ordinal)));
    }

    public static void CloseTaskCommand()
    {
        var cmd = Streaming.CloseTaskCommand("com.twitter.android");
        Assert.Contains("am stack remove", cmd);
        Assert.Contains("com\\.twitter\\.android[ }]", cmd);
        Assert.Contains("*' com.twitter.android/'*) exit 0", cmd);
        Assert.False(Streaming.CloseTaskCommand("com.twitter.android", true).Contains("exit 0"));
    }

    public static void MirrorAndSoundWords()
    {
        var a = Streaming.MirrorArgs("s", "Iwan's Sense 10", window: (432, 968), codec: "h265", fps: 30, rate: "4M", bufferMs: 40);
        Assert.True(a.Contains("--max-size=968") && a.Contains("--no-audio") && a.Contains("--video-codec=h265"));
        Assert.False(a.Any(x => x.StartsWith("--new-display") || x.StartsWith("--start-app") || x.StartsWith("--flex-display")));
        Assert.True(Streaming.MirrorArgs("s", "P", screenOff: true).Contains("--turn-screen-off"));
        var s = Streaming.SoundArgs("s", "64K", 20);
        Assert.True(s.Contains("--no-video") && s.Contains("--no-window") && s.Contains("--audio-buffer=50") && s.Contains("--audio-output-buffer=10"));
    }

    public static void ProtectedVideoSeenAndLeft()
    {
        const string Protected =
            "      2: name=a27a87b com.ss.android.ugc.trill/com.ss.android.ugc.aweme.splash.SplashActivity, id=28179, displayId=65, inputConfig=DROP_INPUT | SENSITIVE_FOR_PRIVACY, alpha=1, frame=[0,0][488,968], globalScale=1, applicationInfo.name=ActivityRecord{127938366 u0 com.ss.android.ugc.trill/com.ss.android.ugc.aweme.splash.SplashActivity t751}, applicationInfo.token=0xb4000077d734c7f0, touchableRegion=[0,0][488,968], ownerPid=15205, ownerUid=10386, dispatchingTimeout=5000ms, token=0xb400007747579850, touchOcclusionMode=BLOCK_UNTRUSTED, canOccludePresentation\n" +
            "      6: name=Background for abadf66 SurfaceView[com.ss.android.ugc.trill/com.ss.android.ugc.aweme.splash.SplashActivity]#28189, id=28189, displayId=65, inputConfig=NO_INPUT_CHANNEL | NOT_VISIBLE | DROP_INPUT | SENSITIVE_FOR_PRIVACY, alpha=1";
        Assert.Seq([new Streaming.AppWindow(65, 751, true, true)], Streaming.AppWindows(Protected, "com.ss.android.ugc.trill"));
        var onPhone = Protected.Replace("displayId=65, inputConfig=DROP_INPUT | SENSITIVE_FOR_PRIVACY", "displayId=0, inputConfig=SENSITIVE_FOR_PRIVACY");
        Assert.Equal(new Streaming.AppWindow(0, 751, true, false), Streaming.AppWindows(onPhone, "com.ss.android.ugc.trill")[0]);
        var normal = Protected.Replace("inputConfig=DROP_INPUT | SENSITIVE_FOR_PRIVACY", "inputConfig=0x0");
        Assert.False(Streaming.AppWindows(normal, "com.ss.android.ugc.trill")[0].Sensitive);
        Assert.Equal(0, Streaming.AppWindows(Protected, "com.other").Count);
        Assert.Equal("com.ss.android.ugc.trill", Streaming.DroppedPackage(
            "W/InputDispatcher( 2666): Dropping MOTION event targeting f9af83d com.ss.android.ugc.trill/com.ss.android.ugc.aweme.splash.SplashActivity as requested by the input configuration {DROP_INPUT | SENSITIVE_FOR_PRIVACY}"));
        Assert.Null(Streaming.DroppedPackage("W/InputDispatcher( 2666): channel is unrecoverably broken"));
    }

    public static void FrameRateReadFromScrcpy()
    {
        Assert.Equal(30, Streaming.FpsOf("INFO: 30 fps"));
        Assert.Equal(58, Streaming.FpsOf("INFO: 58 fps (+2 frames skipped)"));
        Assert.Null(Streaming.FpsOf("INFO: Renderer: opengl"));
        Assert.Null(Streaming.FpsOf(null));
        Assert.True(Streaming.ScrcpyArgs("s", "com.x", "X").Contains("--print-fps") && Streaming.MirrorArgs("s", "P").Contains("--print-fps"));
        Assert.Equal(12, Streaming.NewDisplayId("INFO: New display: 1080x2400/420 (id=12)"));
    }
}
