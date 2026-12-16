// Our own scrcpy client (Stream\*): the wire format against scrcpy 5.0.1's (control_msg.c, demuxer.c), the server's
// arguments read back from scrcpy.exe's, key codes, tuned touchpad scrolling, and the agent's own-picture path.
using KitePhone.Agent;
using KitePhone.Core;
using KitePhone.Fakes;
using KitePhone.Stream;

namespace KitePhone.Tests;

public static class StreamTests
{
    static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    public static void SessionAndPacketHeaders()
    {
        // session: the top bit set, bit 0 of byte 3 = the client asked for the size, then width and height
        byte[] s = [0x80, 0, 0, 1, 0x00, 0x00, 0x02, 0xD0, 0x00, 0x00, 0x06, 0x40];
        var h = StreamProtocol.ParseHeader(s);
        Assert.True(h.Session && h.ClientResized);
        Assert.Equal((720, 1600), (h.Width, h.Height));
        // a key frame of 5 bytes at pts 1000 µs
        byte[] p = [0x20, 0, 0, 0, 0, 0, 0x03, 0xE8, 0, 0, 0, 5];
        h = StreamProtocol.ParseHeader(p);
        Assert.True(!h.Session && !h.Config && h.KeyFrame);
        Assert.Equal(1000L, h.Pts);
        Assert.Equal(5, h.Size);
        byte[] c = [0x40, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 30];
        h = StreamProtocol.ParseHeader(c);
        Assert.True(h.Config && !h.Session);
        Assert.Equal("h264", StreamProtocol.CodecName(0x68323634));
        Assert.Equal("h265", StreamProtocol.CodecName(0x68323635));
        Assert.Equal("disabled", StreamProtocol.CodecName(0));
        Assert.Equal("error", StreamProtocol.CodecName(1));
        Assert.Null(StreamProtocol.CodecName(0x12345678));
        var name = new byte[64];
        "Pixel 9"u8.CopyTo(name);
        Assert.Equal("Pixel 9", StreamProtocol.DeviceName(name));
    }

    public static void ControlMessagesMatchScrcpy()
    {
        // INJECT_KEYCODE: type, action, keycode, repeat, meta (control_msg.c)
        Assert.Equal("0000000000420000000000000041", Hex(ControlMessage.Keycode(KeyAction.Down, 66, 0, 0x41)));
        // INJECT_TOUCH_EVENT: 32 bytes; the mouse pointer is -1; pressure 1.0 = 0xffff
        var pos = new ControlMessage.Position(10, 20, 720, 1600);
        var t = ControlMessage.Touch(MotionAction.Down, ControlMessage.PointerMouse, pos, 1, 1, 1);
        Assert.Equal(32, t.Length);
        Assert.Equal("0200ffffffffffffffff0000000a00000014" + "02d00640" + "ffff" + "00000001" + "00000001", Hex(t));
        // INJECT_SCROLL_EVENT: 21 bytes, i16 fixed point of value/16
        var sc = ControlMessage.Scroll(pos, 0, 1, 0);
        Assert.Equal(21, sc.Length);
        Assert.Equal("030000000a0000001402d00640" + "0000" + "0800" + "00000000", Hex(sc));
        Assert.Equal((short)0x7FFF, ControlMessage.I16Fixed(1));
        Assert.Equal(unchecked((short)0x8000), ControlMessage.I16Fixed(-1));
        Assert.Equal((ushort)0xFFFF, ControlMessage.U16Fixed(1));
        Assert.Equal("0400", Hex(ControlMessage.BackOrScreenOnMsg(KeyAction.Down)));
        Assert.Equal("11", Hex(ControlMessage.Reset()));
        Assert.Equal("1502d00640", Hex(ControlMessage.Resize(720, 1600)));
        var start = ControlMessage.Start("+com.whatsapp");
        Assert.Equal(16, (int)start[0]);
        Assert.Equal(13, (int)start[1]);
        // touch moves and scrolls may be dropped when the socket is busy; presses never
        Assert.True(ControlMessage.Droppable(ControlMessage.Touch(MotionAction.Move, 5, pos, 1, 0, 0)));
        Assert.True(ControlMessage.Droppable(sc));
        Assert.False(ControlMessage.Droppable(t));
        Assert.False(ControlMessage.Droppable(ControlMessage.Keycode(KeyAction.Up, 66, 0, 0)));
        // text is cut at 300 bytes, never inside a character
        var text = ControlMessage.Text(new string('é', 200));
        Assert.True(text.Length <= 1 + 4 + 300 && (text.Length - 5) % 2 == 0);
    }

    public static void ServerArgumentsFromScrcpys()
    {
        var argv = Streaming.ScrcpyArgs("AQ1", "com.whatsapp", "WhatsApp", "balanced", audio: false, size: "1080x2400/420",
            rate: "8M", codec: "h265", bufferMs: 40, fps: 60, encoderOptions: false);
        var r = ServerArgs.FromScrcpyArgs(argv);
        Assert.Equal("AQ1", r.Serial);
        Assert.Equal("com.whatsapp", r.Package);
        Assert.Equal("h265", r.Codec);
        Assert.Equal(8_000_000L, r.BitRate);
        Assert.Equal("1080x2400/420", r.NewDisplay);
        Assert.Equal(40, r.VideoBufferMs);
        var words = ServerArgs.ShellWords(r, 0xABCDEF01);
        Assert.Seq(["CLASSPATH=/data/local/tmp/kitephone-abcdef01.jar", "app_process", "/", "com.genymobile.scrcpy.Server", "5.0.1",
            "scid=abcdef01", "log_level=info", "audio=false"], words.Take(8));
        Assert.True(words.Contains("tunnel_forward=true") && words.Contains("video_codec=h265") &&
                    words.Contains("new_display=1080x2400/420") && words.Contains("video_bit_rate=8000000"));
        Assert.Equal("scrcpy_abcdef01", ServerArgs.SocketName(0xABCDEF01));
        Assert.Throws<ArgumentException>(() => ServerArgs.ServerOptions(r with { NewDisplay = "1x1;reboot" }, 1));
        // the flex display: the window's quality of its pixels (80 % unless chosen), both sides scaled to 1920 at
        // most, multiples of 8
        Assert.Equal((1536, 960), ServerArgs.DisplayPixels(1920, 1200));       // a full-screen laptop window
        Assert.Equal((1344, 840), ServerArgs.DisplayPixels(1920, 1200, share: 0.7));
        Assert.Equal((1920, 1080), ServerArgs.DisplayPixels(3840, 2160));      // a 4K screen: capped, same shape
        Assert.Equal((960, 1920), ServerArgs.DisplayPixels(1000, 2000, share: 1));
        Assert.Equal((800, 600), ServerArgs.DisplayPixels(801, 601, share: 1));
        Assert.Null(ServerArgs.DisplayPixels(0, 10));
        // never wider or taller than the phone's own screen (1080x2340): a wide window is limited by its width
        Assert.Equal((1080, 616), ServerArgs.DisplayPixels(2400, 1370, phoneScreen: (1080, 2340)));
        Assert.Equal((752, 1680), ServerArgs.DisplayPixels(1080, 2400, share: 0.7, phoneScreen: (1080, 2340)));  // inside it: as before
        Assert.Equal((1080, 616), ServerArgs.DisplayPixels(1920, 1098, phoneScreen: (1080, 2340)));  // a full-screen window
        Assert.Equal("1080x616/108", ServerArgs.Shared(new StreamRequest
            { Flex = true, NewDisplay = "2400x1370/240", PhoneScreen = (1080, 2340) }).NewDisplay);
        // the first display and the video scaled the same way; a phone-size display stays the phone's
        var shared = ServerArgs.Shared(new StreamRequest { Flex = true, NewDisplay = "1080x2400/240", MaxSize = 0 }, 0.7);
        Assert.Equal("752x1680/168", shared.NewDisplay);
        Assert.Equal(0.7, shared.Share);                                        // kept for the window's resizes
        Assert.Equal("864x1920/192", ServerArgs.Shared(new StreamRequest { Flex = true, NewDisplay = "1080x2400/240" }).NewDisplay);
        Assert.Equal("544x1200/120", ServerArgs.Shared(new StreamRequest { Flex = true, NewDisplay = "1080x2400/240" }, 0.5).NewDisplay);
        var phoneSize = ServerArgs.Shared(new StreamRequest { NewDisplay = "1080x2400/420", MaxSize = 1600 }, 0.7);
        Assert.Equal("1080x2400/420", phoneSize.NewDisplay);
        Assert.Equal(1120, phoneSize.MaxSize);
        Assert.Equal(1920, ServerArgs.Shared(new StreamRequest { MaxSize = 4000 }).MaxSize);
    }

    public static void WindowsKeysAsAndroidKeys()
    {
        Assert.Equal(29u, KeyCodes.Android(0x41));                  // A
        Assert.Equal(16u, KeyCodes.Android(0x39));                  // 9
        Assert.Equal(66u, KeyCodes.Android(KeyCodes.VK_RETURN));
        Assert.Equal(160u, KeyCodes.Android(KeyCodes.VK_RETURN, extended: true));
        Assert.Equal(67u, KeyCodes.Android(KeyCodes.VK_BACK));
        Assert.Equal(112u, KeyCodes.Android(KeyCodes.VK_DELETE));
        Assert.Equal(19u, KeyCodes.Android(KeyCodes.VK_UP));
        Assert.Equal(142u, KeyCodes.Android(KeyCodes.VK_F12));
        Assert.Equal(60u, KeyCodes.Android(KeyCodes.VK_SHIFT, scan: 0x36));
        Assert.Equal(114u, KeyCodes.Android(KeyCodes.VK_CONTROL, extended: true));
        Assert.Equal(58u, KeyCodes.Android(KeyCodes.VK_MENU, extended: true));
        Assert.Equal(74u, KeyCodes.Android(KeyCodes.VK_OEM_1));
        Assert.Null(KeyCodes.Android(KeyCodes.VK_LWIN));
        var m = KeyCodes.MetaState(new KeyCodes.Modifiers(true, false, false, true, false, false, true, false));
        Assert.Equal(AndroidMeta.ShiftOn | AndroidMeta.ShiftLeftOn | AndroidMeta.CtrlOn | AndroidMeta.CtrlRightOn |
                     AndroidMeta.CapsLockOn, m);
        Assert.Equal(AndroidMeta.NumLockOn, KeyCodes.MetaState(default, keypad: true));
    }

    public static void MouseWheelPassesWholeNotches()
    {
        var t = new ScrollTuner(new ScrollTuning());
        Assert.Equal((0f, 1f), t.Input(0, 120, 0));
        Assert.Equal((0f, -2f), t.Input(0, -240, 10));
        Assert.Equal((1f, 0f), t.Input(120, 0, 20));
        Assert.False(t.NeedsTicks);
    }

    public static void TouchpadLocksOneAxisAndScales()
    {
        var t = new ScrollTuner(new ScrollTuning(Speed: 2));
        Assert.Equal((0f, 0f), t.Input(2, 5, 0));                   // held back until the direction is clear
        var (h, v) = t.Input(1, 10, 8);                             // 3 + 15 units: vertical, what was held goes too
        Assert.Equal(0f, h);
        Assert.True(Math.Abs(v - 15 * 2 / 120f) < 1e-6);
        (h, v) = t.Input(30, 6, 16);                                // sideways now: still vertical only
        Assert.Equal(0f, h);
        Assert.True(Math.Abs(v - 6 * 2 / 120f) < 1e-6);
        Assert.True(t.NeedsTicks);
        // after a pause a new gesture chooses again
        t.Tick(200);
        t.Input(20, 0, 400);
        (h, v) = t.Input(20, 1, 408);
        Assert.True(h > 0 && v == 0);
    }

    public static void QuickFlickGlidesSlowFingersDoNot()
    {
        var t = new ScrollTuner(new ScrollTuning());
        // 60 units every 8 ms: 62.5 notches a second
        for (int i = 0; i < 8; i++)
            t.Input(0, 60, i * 8);
        Assert.Equal((0f, 0f), t.Tick(56 + 30));                  // not lifted yet
        t.Tick(56 + ScrollTuner.LiftMs);
        Assert.True(t.Gliding);
        double total = 0;
        var at = 56 + ScrollTuner.LiftMs;
        while (t.Gliding && at < 5000)
        {
            at += 16;
            total += t.Tick(at).V;
        }
        Assert.True(total > 1 && total < 20, $"glide moved {total}");
        Assert.True(at - 56 <= ScrollTuner.GlideMostMs + 100);
        // slow fingers: no glide
        t = new ScrollTuner(new ScrollTuning());
        for (int i = 0; i < 8; i++)
            t.Input(0, 6, i * 30);
        t.Tick(7 * 30 + ScrollTuner.LiftMs);
        Assert.False(t.Gliding);
        // a click stops a glide
        t = new ScrollTuner(new ScrollTuning());
        for (int i = 0; i < 8; i++)
            t.Input(0, 60, i * 8);
        t.Tick(56 + ScrollTuner.LiftMs);
        t.StopGlide();
        Assert.Equal((0f, 0f), t.Tick(56 + ScrollTuner.LiftMs + 16));
    }

    public static void ScrollTuningFile()
    {
        var t = ScrollTuning.Parse("# mine\nspeed = 2.5\nglide=0.3\nglide_from=abc\nglide_time=5\nunknown=1\n");
        Assert.Equal(2.5, t.Speed);
        Assert.Equal(0.3, t.Glide);
        Assert.Equal(15.0, t.GlideFrom);
        Assert.Equal(250.0, t.GlideTimeMs);
        Assert.Equal(new ScrollTuning(), ScrollTuning.Parse(null));
    }

    public static void QualityStepsAsKiteOS()
    {
        Assert.Seq([100, 90, 80, 70, 60, 50], ServerArgs.QualitySteps);
        Assert.Equal(100, ServerArgs.QualityFor(1.0));      // a screen at 1x: 80 % would be under one pixel a point
        Assert.Equal(90, ServerArgs.QualityFor(1.12));
        Assert.Equal(80, ServerArgs.QualityFor(1.25));
        Assert.Equal(80, ServerArgs.QualityFor(2.0));
        Assert.Equal(100, ServerArgs.QualityFor(0));
        Assert.True(ServerArgs.IsQualityStep(60));
        Assert.False(ServerArgs.IsQualityStep(65));
    }

    public static void QualityStepReopensTheWindowAtIt()
    {
        var r = new Rig();
        r.Rt.Own = true;
        r.Frames.ScreenSize = (2880, 1720, 1.5);
        r.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        var a = r.Agent;
        a.OnDevices([Rig.Dev("AQ1")]);
        a.Reg.SaveApps("aq1serial", [new("com.whatsapp", "WhatsApp")], "scrcpy");
        a.LaunchAppAsync("aq1serial", "com.whatsapp").Wait();
        Assert.Equal(80, r.Frames.Opened[0].Quality);                  // every window opens at 80 %
        Assert.Equal(0.8, r.Rt.Streams[0].Request.Share);
        var f = r.Frames.Frames[0];
        a.QualityMenu("aq1serial", "com.whatsapp");
        Assert.Equal(1, f.QualityMenus);
        // the same step, or one that is not a step: nothing happens
        f.ChooseQuality(80);
        f.ChooseQuality(65);
        var first = r.Rt.Children.OfType<FakeStream>().Single();
        Assert.False(first.Stopped);
        // 60 %: the window closes and opens again at it
        f.ChooseQuality(60);
        Assert.True(first.Stopped);
        first.End(0);
        Assert.Equal(2, r.Rt.Streams.Count);
        Assert.Equal(0.6, r.Rt.Streams[1].Request.Share);
        Assert.Equal(60, r.Frames.Opened[1].Quality);
        Assert.False(r.Adb.Called("activity recents"));               // reopened, not closed on the phone
        // closed and opened again: 80 % again (that window only, not remembered for the app)
        var second = r.Frames.Frames[1];
        second.UserCloses();
        r.Rt.Children.OfType<FakeStream>().Last().End(0);
        a.LaunchAppAsync("aq1serial", "com.whatsapp").Wait();
        Assert.Equal(80, r.Frames.Opened[2].Quality);
        Assert.Equal(0.8, r.Rt.Streams[2].Request.Share);
        // no menu for an app that is not open
        Assert.Throws<PhoneError>(() => a.QualityMenu("aq1serial", "com.other.app"));
    }

    // Settings' Picture quality (owner, 2026-12-15): every window opens at it; a window's own menu still changes it alone
    public static void WindowsOpenAtTheChosenQuality()
    {
        Assert.Equal(60, ServerArgs.QualityFor(1.5, 60));
        Assert.Equal(100, ServerArgs.QualityFor(1.5, 100));
        Assert.Equal(80, ServerArgs.QualityFor(1.5, 0));         // Automatic
        Assert.Equal(100, ServerArgs.QualityFor(1.0, 0));
        Assert.Equal(80, ServerArgs.QualityFor(2.0, 65));        // not a step: Automatic
        var r = new Rig();
        r.Rt.Own = true;
        r.Frames.ScreenSize = (2880, 1720, 1.5);
        r.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        var a = r.Agent;
        a.OnDevices([Rig.Dev("AQ1")]);
        a.Reg.SaveApps("aq1serial", [new("com.whatsapp", "WhatsApp")], "scrcpy");
        Assert.Equal("BadSetting", Assert.Throws<PhoneError>(() => a.SetQuality(65)).Name);
        a.SetQuality(60);
        Assert.Equal(60, a.State.Settings.Quality);
        Assert.Equal(60, SettingsStore.Load(r.Places.SettingsFile).Quality);
        a.LaunchAppAsync("aq1serial", "com.whatsapp").Wait();
        Assert.Equal(60, r.Frames.Opened[0].Quality);
        Assert.Equal(0.6, r.Rt.Streams[0].Request.Share);
        // the window's own menu: that window only
        r.Frames.Frames[0].ChooseQuality(90);
        r.Rt.Children.OfType<FakeStream>().First().End(0);
        Assert.Equal(90, r.Frames.Opened[1].Quality);
        Assert.Equal(60, a.State.Settings.Quality);
        // back to Automatic: 80 % on this screen
        a.SetQuality(0);
        r.Frames.Frames[1].UserCloses();
        r.Rt.Children.OfType<FakeStream>().Last().End(0);
        a.LaunchAppAsync("aq1serial", "com.whatsapp").Wait();
        Assert.Equal(80, r.Frames.Opened[2].Quality);
    }

    // owner, 2026-12-16: the maximum frame rate, and app windows at the bottom right
    public static void WindowsStreamAtTheChosenFrameRate()
    {
        var r = new Rig();
        r.Rt.Own = true;
        r.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        var a = r.Agent;
        a.OnDevices([Rig.Dev("AQ1")]);
        a.Reg.SaveApps("aq1serial", [new("com.whatsapp", "WhatsApp"), new("com.b.b", "B"), new("com.c.c", "C")], "scrcpy");
        a.LaunchAppAsync("aq1serial", "com.whatsapp").Wait();
        Assert.Equal(60, r.Rt.Streams[0].Request.MaxFps);                // a cable, Automatic
        Assert.Equal("BadSetting", Assert.Throws<PhoneError>(() => a.SetMaxFps(50)).Name);
        a.SetMaxFps(45);
        Assert.Equal(45, SettingsStore.Load(r.Places.SettingsFile).MaxFps);
        Assert.Equal(1, r.Rt.Streams.Count);                             // the open one keeps its own
        a.LaunchAppAsync("aq1serial", "com.b.b").Wait();
        Assert.Equal(45, r.Rt.Streams[1].Request.MaxFps);
        r.Power.Mode = "saving";
        a.LaunchAppAsync("aq1serial", "com.c.c").Wait();
        Assert.Equal(45, r.Rt.Streams[2].Request.MaxFps);                // in Battery saver too
        Assert.True(r.Frames.Opened.All(f => f.AtSide));
        a.MirrorScreenAsync("aq1serial").Wait();
        Assert.False(r.Frames.Opened[^1].AtSide);                        // the phone's own screen stays in the middle
    }

    // KiteOS measure_while_streaming and the laptop's own leg: once a minute while a window streams over Wi-Fi
    public static void StreamingWindowMeasuresTheLinkOnceAMinute()
    {
        var r = new Rig();
        r.Rt.Own = true;
        r.Rt.Quality = LinkQuality.FromReplies([8, 9, 8, 10, 9, 8]);
        r.Rt.Host = new HostLink(144, true);
        const string serial = "192.168.1.5:4000";
        r.Adb.Props[serial] = ["AQ1SERIAL", "SH-M30", "17", ""];
        var a = r.Agent;
        a.OnDevices([Rig.Dev(serial)]);
        a.Reg.SaveApps("aq1serial", [new("com.whatsapp", "WhatsApp")], "scrcpy");
        a.LaunchAppAsync("aq1serial", "com.whatsapp").Wait();
        Assert.Equal(3_000_000L, r.Rt.Streams[0].Request.BitRate);       // this computer is on 2.4 GHz
        Assert.Equal(0, r.Rt.Streams[0].Request.VideoBufferMs);
        var window = r.Rt.Children.OfType<FakeStream>().Single();
        r.Rt.Quality = LinkQuality.FromReplies([10, 80, 150, 200, 30, 90]);
        r.Rt.Host = null;
        window.Line("INFO: 30 fps");
        Assert.Equal(0, a.StreamSettings("aq1serial").BufferMs);         // measured less than a minute ago
        r.Rt.Clock += 61;
        window.Line("INFO: 30 fps");
        var now = a.StreamSettings("aq1serial");
        Assert.True(now.BufferMs is >= 80 and <= 250, $"{now.BufferMs}");
        Assert.Equal("4M", now.Rate);                                    // on a cable now: the phone's unknown speed
    }

    // Back at an app's first screen must not leave its window empty (owner, 2026-12-15). The lines as Android 17
    // (AQUOS sense10) lists them (KiteOS test_phone_client.py SHOWN).
    const string Shown = """
        Display #62 (activities from top to bottom):
          * Task{2a5ca40 #546 type=standard A=10378:jp.naver.line.android U=0 visible=true visibleRequested=true mode=fullscreen translucent=false sz=1}
        Display #0 (activities from top to bottom):
          * Task{b296143 #1 type=home U=0 visible=true visibleRequested=false mode=fullscreen translucent=false sz=1}
            * Task{3344528 #403 type=home I=jp.co.sharp.android.launcher3/.uioverrides.QuickstepLauncher U=0 rootTaskId=1 visible=true visibleRequested=false mode=fullscreen translucent=false sz=1}
          * Task{aa4e14a #530 type=standard A=10361:com.microsoft.teams U=0 visible=false visibleRequested=false mode=fullscreen translucent=true sz=1}

        """;

    public static void AppShownOnItsOwnDisplay()
    {
        Assert.Equal(62, Streaming.NewDisplayId("[server] INFO: New display: 1080x2400/420 (id=62)"));
        Assert.True(Streaming.AppShown(Shown, 62, "jp.naver.line.android"));
        Assert.True(Streaming.AppShown(Shown.Replace("\n", "\r\n"), 62, "jp.naver.line.android"));
        // put behind (Android 12+ at a launcher task's root): listed, not visible
        var behind = Shown.Replace("visible=true visibleRequested=true", "visible=false visibleRequested=false");
        Assert.False(Streaming.AppShown(behind, 62, "jp.naver.line.android"));
        // closed: the display lists no task
        var closed = Shown.Replace(Shown.Split('\n')[1] + "\n", "");
        Assert.False(Streaming.AppShown(closed, 62, "jp.naver.line.android"));
        // another display's tasks, or another app's, do not count
        Assert.False(Streaming.AppShown(Shown, 0, "jp.naver.line.android"));
        Assert.False(Streaming.AppShown(Shown, 62, "jp.naver.line"));
        Assert.False(Streaming.AppShown(Shown, 6, "jp.naver.line.android"));     // "Display #62" is not #6
        // an activity-named task (I=package/activity)
        Assert.True(Streaming.AppShown(Shown, 0, "jp.co.sharp.android.launcher3"));
        Assert.False(Streaming.AppShown("", 62, "jp.naver.line.android"));
        Assert.Equal("dumpsys activity activities | grep -E '^Display #|\\* Task\\{'", Streaming.AppShownCommand);
        Assert.Equal(0.7, Streaming.BackCheck);
    }

    static (Rig, FakeFrame, FakeStream) LineOpen()
    {
        var r = new Rig();
        r.Rt.Own = true;
        r.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        var a = r.Agent;
        a.OnDevices([Rig.Dev("AQ1")]);
        a.Reg.SaveApps("aq1serial", [new("jp.naver.line.android", "LINE")], "scrcpy");
        a.LaunchAppAsync("aq1serial", "jp.naver.line.android").Wait();
        var stream = r.Rt.Children.OfType<FakeStream>().Single();
        stream.Line("[server] INFO: New display: 1080x2400/420 (id=62)");
        return (r, r.Frames.Frames[0], stream);
    }

    static bool Started(FakeStream s, string package) =>
        s.Sent.Any(m => m.SequenceEqual(ControlMessage.Start(package)));

    public static void BackAtTheFirstScreenStartsTheAppAgain()
    {
        var (r, frame, stream) = LineOpen();
        r.Adb.Answers["shell dumpsys activity activities"] =
            new AdbResult(0, Shown.Replace("visible=true visibleRequested=true", "visible=false visibleRequested=false"), "", []);
        // several Backs: one look, after the last
        frame.PressBack();
        frame.PressBack();
        Assert.Equal(1, r.Rt.Timers.Count(t => t.Seconds == Streaming.BackCheck));
        Assert.False(r.Adb.Called("dumpsys activity activities"));
        r.Rt.Fire(Streaming.BackCheck);
        Assert.Equal(1, r.Adb.Calls.Count(c => c.Contains("dumpsys activity activities")));
        Assert.True(Started(stream, "jp.naver.line.android"), "started again");
        // as it is: never "+" (stopped first)
        Assert.False(Started(stream, "+jp.naver.line.android"));
        Assert.Equal(0, r.Rt.Timers.Count(t => t.Seconds == Streaming.BackCheck));
    }

    public static void BackWithTheAppStillShownDoesNothing()
    {
        var (r, frame, stream) = LineOpen();
        r.Adb.Answers["shell dumpsys activity activities"] = new AdbResult(0, Shown, "", []);
        frame.PressBack();
        r.Rt.Fire(Streaming.BackCheck);
        Assert.False(Started(stream, "jp.naver.line.android"));
        // the phone could not be asked: nothing either
        r.Adb.Answers["shell dumpsys activity activities"] = new AdbResult(1, "", "error: closed", []);
        frame.PressBack();
        r.Rt.Fire(Streaming.BackCheck);
        Assert.False(Started(stream, "jp.naver.line.android"));
        // closed meanwhile: the look is dropped
        r.Adb.Answers["shell dumpsys activity activities"] = new AdbResult(0, "Display #62 (activities from top to bottom):\n", "", []);
        frame.PressBack();
        frame.UserCloses();
        var asked = r.Adb.Calls.Count(c => c.Contains("dumpsys activity activities"));
        r.Rt.Fire(Streaming.BackCheck);
        Assert.Equal(asked, r.Adb.Calls.Count(c => c.Contains("dumpsys activity activities")));
        Assert.False(Started(stream, "jp.naver.line.android"));
    }

    public static void BackCheckNeedsTheDisplayAndOurOwnPicture()
    {
        // the server has not said its display yet: nothing is asked
        var r = new Rig();
        r.Rt.Own = true;
        r.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        r.Agent.OnDevices([Rig.Dev("AQ1")]);
        r.Agent.Reg.SaveApps("aq1serial", [new("jp.naver.line.android", "LINE")], "scrcpy");
        r.Agent.LaunchAppAsync("aq1serial", "jp.naver.line.android").Wait();
        r.Frames.Frames[0].PressBack();
        r.Rt.Fire(Streaming.BackCheck);
        Assert.False(r.Adb.Called("dumpsys activity activities"));
        // scrcpy.exe's window (KITE_PHONE_SCRCPY=1): no look at all
        var old = new Rig();
        old.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        old.Agent.OnDevices([Rig.Dev("AQ1")]);
        old.Agent.Reg.SaveApps("aq1serial", [new("jp.naver.line.android", "LINE")], "scrcpy");
        old.Agent.LaunchAppAsync("aq1serial", "jp.naver.line.android").Wait();
        old.Frames.Frames[0].PressBack();
        Assert.Equal(0, old.Rt.Timers.Count(t => t.Seconds == Streaming.BackCheck));
    }

    public static void LaunchSplashTurnsSlowerInBatterySaver()
    {
        var r = new Rig();
        r.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        var a = r.Agent;
        a.OnDevices([Rig.Dev("AQ1")]);
        a.Reg.SaveApps("aq1serial", [new("com.whatsapp", "WhatsApp"), new("jp.naver.line.android", "LINE")], "scrcpy");
        a.LaunchAppAsync("aq1serial", "com.whatsapp").Wait();
        Assert.Equal(30, r.Frames.Opened[0].SplashFps);
        r.Power.Change("saving");
        a.LaunchAppAsync("aq1serial", "jp.naver.line.android").Wait();
        Assert.Equal(15, r.Frames.Opened[1].SplashFps);
    }

    public static void ScrcpyWindowsHaveNoQualityMenu()
    {
        var r = new Rig();
        r.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        var a = r.Agent;
        a.OnDevices([Rig.Dev("AQ1")]);
        a.Reg.SaveApps("aq1serial", [new("com.whatsapp", "WhatsApp")], "scrcpy");
        a.LaunchAppAsync("aq1serial", "com.whatsapp").Wait();
        Assert.Equal(0, r.Frames.Opened[0].Quality);
        a.QualityMenu("aq1serial", "com.whatsapp");
        Assert.Equal(0, r.Frames.Frames[0].QualityMenus);
        Assert.Contains("own picture", r.LastMessage);
    }

    public static void OwnPictureStreamsInsteadOfScrcpy()
    {
        var r = new Rig();
        r.Rt.Own = true;
        r.Rt.Hevc = false;
        r.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        var a = r.Agent;
        a.OnDevices([Rig.Dev("AQ1")]);
        a.Reg.SaveApps("aq1serial", [new("com.whatsapp", "WhatsApp")], "scrcpy");
        a.LaunchAppAsync("aq1serial", "com.whatsapp").Wait();
        Assert.Equal(1, r.Rt.Streams.Count);
        var req = r.Rt.Streams[0].Request;
        Assert.Equal("com.whatsapp", req.Package);
        Assert.Equal("AQ1", req.Serial);
        Assert.Equal("h264", req.Codec);                            // no H.265 decoder here
        Assert.Equal(0, r.Rt.Running("--start-app=+com.whatsapp").Count(c => c is not FakeStream));  // no scrcpy.exe window
        Assert.Equal(1, r.Rt.Running("--no-video").Count());       // the sound stays on scrcpy.exe
        var f = r.Frames.Frames[0];
        Assert.NotNull(f.Attached);
        Assert.Equal(IntPtr.Zero, f.Adopted);
        r.Rt.Fire(0.1);
        Assert.Equal(IntPtr.Zero, f.Adopted);                       // nothing looked for
        // the window closes: the stream ends
        f.UserCloses();
        Assert.True(r.Rt.Children.OfType<FakeStream>().Single().Stopped);
    }
}
