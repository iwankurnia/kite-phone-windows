// Ports of KiteOS tests/shell/test_phone_core.py: what adb prints, QR pairing words, the records, settings.
using KitePhone.Agent;
using KitePhone.Core;

namespace KitePhone.Tests;

public static class CoreTests
{
    public static void DevicesLongList()
    {
        var text = "List of devices attached\n" +
                   "emulator-5554          device product:sdk_gphone64_x86_64 model:sdk_gphone64_x86_64 device:emu64xa transport_id:1\n" +
                   "192.168.1.20:41234     offline transport_id:3\n" +
                   "adb-R5CX1-AbCd._adb-tls-connect._tcp device product:x model:SH_M30 transport_id:4\n" +
                   "0123ABC                no permissions (missing udev rules? user is in the plugdev group); see [http://developer.android.com/tools/device.html]\n" +
                   "XYZ unauthorized usb:1-2 transport_id:5\n";
        var d = AdbText.ParseDevices(text);
        Assert.Seq(["emulator-5554", "192.168.1.20:41234", "adb-R5CX1-AbCd._adb-tls-connect._tcp", "0123ABC", "XYZ"], d.Select(x => x.Serial));
        Assert.True(d[0].State == "device" && d[0].Model == "sdk_gphone64_x86_64" && !d[0].Wifi);
        Assert.True(d[1].State == "offline" && d[1].Wifi);
        Assert.True(d[2].Wifi && d[2].Model == "SH_M30");
        Assert.Equal("no-permissions", d[3].State);
        Assert.True(d[4].State == "unauthorized" && d[4].Usb == "1-2");
    }

    public static void DaemonNoiseIsSkipped() =>
        Assert.Equal(0, AdbText.ParseDevices("* daemon not running; starting now at tcp:5037\n* daemon started successfully\nList of devices attached\n").Count);

    public static void TrackBlocksSplitAcrossReads()
    {
        var p = new TrackParser();
        var block = "emulator-5554\tdevice\n";
        var data = $"{block.Length:x4}{block}";
        Assert.Null(p.Feed(data[..3]));
        Assert.Null(p.Feed(data[3..10]));
        var output = p.Feed(data[10..]);
        Assert.True(output is [{ Serial: "emulator-5554", State: "device", Wifi: false }]);
        Assert.Equal(0, p.Feed("0000")!.Count);               // the phone went: a block of length 0
        string b2 = "a\toffline\n", b3 = "a\tdevice\n";
        Assert.Equal("device", p.Feed($"{b2.Length:x4}{b2}{b3.Length:x4}{b3}")![0].State);   // the newer wins
    }

    /// <summary>adb's real stream on Windows, as read from the owner's laptop (2026-12-10): "\r\n" line ends, lengths
    /// that count only "\n", and the phone arriving in the second and third blocks of a fresh server.</summary>
    public static void TrackWindowsLineEnds()
    {
        const string serial = "adb-357787510082895-tzVvEL._adb-tls-connect._tcp";
        var p = new TrackParser();
        Assert.Equal(0, p.Feed("0000")!.Count);
        var offline = p.Feed($"0048{serial} offline transport_id:1\r\n");
        Assert.True(offline is [{ Serial: serial, State: "offline" }]);
        var device = p.Feed($"006f{serial} device product:SH-M33 model:SH_M33 device:Lyle transport_id:1\r\n");
        Assert.True(device is [{ Serial: serial, State: "device", Wifi: true }]);
        // the same, split between "\r" and "\n" across reads
        var q = new TrackParser();
        Assert.Null(q.Feed($"0048{serial} offline transport_id:1\r"));
        Assert.True(q.Feed($"\n006f{serial} device product:SH-M33 model:SH_M33 device:Lyle transport_id:1\r\n")
            is [{ Serial: serial, State: "device" }]);
    }

    public static void TrackPlainTextFallback() =>
        Assert.Equal("emulator-5554", new TrackParser().Feed("emulator-5554\tdevice\n")![0].Serial);

    public static void MdnsServices()
    {
        var s = AdbText.ParseMdns("List of discovered mdns services\n" +
                                  "kiteos-ab12cd34\t_adb-tls-pairing._tcp\t192.168.1.20:37000\n" +
                                  "adb-R5CX1-AbCd\t_adb-tls-connect._tcp.\t192.168.1.20:41234\n" +
                                  "garbage line\n");
        Assert.Seq([new MdnsService("kiteos-ab12cd34", "_adb-tls-pairing._tcp", "192.168.1.20:37000"),
            new MdnsService("adb-R5CX1-AbCd", "_adb-tls-connect._tcp", "192.168.1.20:41234")], s);
        Assert.Equal("192.168.1.20:37000", Pairing.FindService(s, "kiteos-ab12cd34"));
        Assert.Null(Pairing.FindService(s, "kiteos-other"));
        var c = Pairing.ConnectServices(s);
        Assert.True(c.Count == 1 && c["adb-R5CX1-AbCd"] == "192.168.1.20:41234");
    }

    public static void PairAndConnectWords()
    {
        Assert.Equal("adb-R5CX1-AbCd", AdbText.PairOk("Successfully paired to 192.168.1.20:37000 [guid=adb-R5CX1-AbCd]"));
        Assert.Equal("paired", AdbText.PairOk("Successfully paired to 192.168.1.20:37000"));
        Assert.Null(AdbText.PairOk("Failed: Wrong password or connection was dropped."));
        Assert.True(AdbText.ConnectOk("connected to 192.168.1.20:41234"));
        Assert.True(AdbText.ConnectOk("already connected to 192.168.1.20:41234"));
        Assert.False(AdbText.ConnectOk("failed to connect to '192.168.1.20:41234': Connection refused"));
        Assert.False(AdbText.ConnectOk("cannot connect to 192.168.1.20:41234: No route to host"));
    }

    public static void TypedAddresses()
    {
        Assert.True(AdbText.ValidAddress("192.168.1.20:41234"));
        foreach (var bad in new[] { "192.168.1.20", "999.1.1.1:5555", "1.2.3.4:0", "1.2.3.4:70000", "host:5555",
                     "1.2.3.4:5555; rm -rf ~", "1.2.3.4:5555\n", "", null })
            Assert.False(AdbText.ValidAddress(bad), bad ?? "null");
    }

    public static void QrPayload()
    {
        Assert.Equal("kiteos-aaaaaaaa", Pairing.MakeName(s => s[0]));
        Assert.Equal(new string('a', 12), Pairing.MakePassword(s => s[0]));
        Assert.Equal("WIFI:T:ADB;S:kiteos-x;P:pw;;", Pairing.QrPayload("kiteos-x", "pw"));
        Assert.Equal("WIFI:T:ADB;S:a\\;b;P:c\\:\\\"d;;", Pairing.QrPayload("a;b", "c:\"d"));
    }

    public static void NamesAreRandom()
    {
        var names = Enumerable.Range(0, 50).Select(_ => Pairing.MakeName()).ToHashSet();
        var pws = Enumerable.Range(0, 50).Select(_ => Pairing.MakePassword()).ToHashSet();
        Assert.True(names.Count == 50 && pws.Count == 50);
        Assert.True(pws.All(p => p.All(char.IsAsciiLetterOrDigit)));
    }

    public static void IdsAndPackages()
    {
        Assert.Equal("r5cx1abcd123", Names.PhoneIdFor("R5CX1ABCD123"));
        Assert.Equal("abcdefghijklmnop", Names.PhoneIdFor("a-b-c-d-e-f-g-h-i-j-k-l-m-n-o-p-q"));
        var hashed = Names.PhoneIdFor("unknown", "emulator-5554");
        Assert.True(Names.ValidId(hashed) && hashed != Names.PhoneIdFor("unknown", "emulator-5556"));
        Assert.True(Names.ValidId(Names.PhoneIdFor("", "192.168.1.2:5555")));
        Assert.True(Names.PhoneIdFor("0123456789ABCDEF", "x") != "0123456789abcdef");   // a well-known fake serial
        Assert.True(Names.ValidPackage("com.whatsapp") && Names.ValidPackage("org.mozilla.firefox_beta"));
        foreach (var bad in new[] { "whatsapp", "com..x", "../../etc", "com.x;rm", "com.x y", "com.x\n", ".com.x", "", null })
            Assert.False(Names.ValidPackage(bad), bad ?? "null");
        Assert.False(Names.ValidId("../x") || Names.ValidId("ABC") || Names.ValidId(""));
    }

    public static void CleanText()
    {
        Assert.Equal("Whats App", Text.CleanText("  Whats\nApp\x00 "));
        Assert.Equal(new string('x', 80), Text.CleanText(new string('x', 200)));
        Assert.Equal("", Text.CleanText(null));
    }

    public static void ShellQuoting()
    {
        // Python's shlex.quote, as KiteOS uses it for every value in an adb shell command
        Assert.Equal("''", Text.ShellQuote(""));
        Assert.Equal("abc", Text.ShellQuote("abc"));
        Assert.Equal("/sdcard/DCIM/a.jpg", Text.ShellQuote("/sdcard/DCIM/a.jpg"));
        Assert.Equal("'a b'", Text.ShellQuote("a b"));
        Assert.Equal("'eyvan'\"'\"'s laptop'", Text.ShellQuote("eyvan's laptop"));
        Assert.Equal("'0|com.x|1|null|10123'", Text.ShellQuote("0|com.x|1|null|10123"));
        Assert.Equal("'$(reboot)'", Text.ShellQuote("$(reboot)"));
        Assert.Equal("'caf\u00e9'", Text.ShellQuote("caf\u00e9"));    // \w is ASCII in shlex
        Assert.Equal("file:///sdcard/a.jpg", Text.ShellQuote("file:///sdcard/a.jpg"));
    }

    public static void RegistryRoundTripAndForget()
    {
        var places = new Places(Temp.Dir());
        var r = new Registry(places);
        r.Add("abc123def", "AQUOS sense10", "adb-X._adb-tls-connect._tcp", "17", "adb-X");
        r.Add("abc123def", "AQUOS sense10", "ABC123DEF", "17");
        Assert.Seq(["adb-X._adb-tls-connect._tcp", "ABC123DEF"], new Registry(places).Get("abc123def")!.Serials);
        Assert.Equal("abc123def", r.FindBySerial("ABC123DEF"));
        Assert.Equal("abc123def", r.FindBySerial("adb-X-other._adb-tls-connect._tcp"));    // by the pairing guid
        Assert.Null(r.FindBySerial("nobody"));
        var apps = r.SaveApps("abc123def", [new("com.b", "beta"), new("com.a", "Alpha"), new("com.a", "dup"),
            new("../evil", "x"), new("com.c", "")], "scrcpy");
        Assert.Seq(["com.a", "com.b", "com.c"], apps.Select(a => a.Package));
        Assert.Equal("com.c", apps[2].Label);
        Assert.Seq(["com.a", "com.b", "com.c"], r.Apps("abc123def").Select(a => a.Package));
        Directory.CreateDirectory(places.IconsDir("abc123def"));
        File.WriteAllBytes(places.IconFile("abc123def", "com.a"), []);
        var removed = r.Forget("abc123def");
        Assert.Equal(2, removed.Count);           // apps.json and the icon (KiteOS: and its launcher, here IShellLinks)
        Assert.False(Directory.Exists(places.IconsDir("abc123def")));
        Assert.False(new Registry(places).Contains("abc123def"));
    }

    public static void RegistryKeepsUnknownKeysAndTheScreen()
    {
        var places = new Places(Temp.Dir());
        Directory.CreateDirectory(places.StateDir);
        File.WriteAllText(places.PhonesFile, """{"version":1,"phones":{"p1":{"name":"A","serials":["S"],"later":{"x":1},"screen":[1080,2400,420],"codec":"h265"}}}""");
        var r = new Registry(places);
        var rec = r.Get("p1")!;
        Assert.Seq([1080, 2400, 420], rec.Screen!);
        Assert.Equal("h265", rec.Codec);
        r.SetAddress("p1", "192.168.0.5:5555");
        var text = File.ReadAllText(places.PhonesFile);
        Assert.Contains("\"later\"", text);
        Assert.Contains("\"address\": \"192.168.0.5:5555\"", text);
        Assert.True(text.IndexOf("\"address\"", StringComparison.Ordinal) < text.IndexOf("\"name\"", StringComparison.Ordinal), "keys sorted");
    }

    public static void CorruptRegistryIsEmpty()
    {
        var places = new Places(Temp.Dir());
        Directory.CreateDirectory(places.StateDir);
        File.WriteAllText(places.PhonesFile, "{not json");
        Assert.Equal(0, new Registry(places).Count);
        File.WriteAllText(places.PhonesFile, """{"phones": {"../x": {}, "good1": {"name": "A"}, "bad2": "str"}}""");
        Assert.Seq(["good1"], new Registry(places).Ids);
    }

    public static void SettingsFile()
    {
        var dir = Temp.Dir();
        var path = Path.Combine(dir, "settings.json");
        Assert.Equal(new PhoneSettings(), SettingsStore.Load(path));
        SettingsStore.Save(path, new PhoneSettings { ScreenOff = true });
        Assert.Equal(new PhoneSettings { ScreenOff = true }, SettingsStore.Load(path));
        File.WriteAllText(path, "not json");
        Assert.Equal(new PhoneSettings(), SettingsStore.Load(path));
        File.WriteAllText(path, """{"screen_off": "yes", "sound": false, "active": 5}""");
        Assert.Equal(new PhoneSettings { Sound = false }, SettingsStore.Load(path));
        Assert.Null(SettingsStore.With(new PhoneSettings(), "evil", true));
        Assert.True(SettingsStore.With(new PhoneSettings(), "start_at_sign_in", false) is { StartAtSignIn: false });
    }

    // Settings' Picture quality (owner, 2026-12-15): Automatic (0) or a step; anything else falls back to Automatic
    public static void PictureQualitySetting()
    {
        var path = Path.Combine(Temp.Dir(), "settings.json");
        Assert.Equal(0, SettingsStore.Load(path).Quality);
        SettingsStore.Save(path, new PhoneSettings { Quality = 60 });
        Assert.Equal(60, SettingsStore.Load(path).Quality);
        Assert.Equal(60, System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!["quality"]!.GetValue<int>());
        foreach (var bad in new[] { "65", "\"80\"", "80.5", "true", "-1", "1000" })
        {
            File.WriteAllText(path, $$"""{"sound": false, "quality": {{bad}}}""");
            var s = SettingsStore.Load(path);
            Assert.Equal(0, s.Quality, bad);
            Assert.False(s.Sound, bad);         // the rest is still read
        }
        Assert.Seq([0, 100, 90, 80, 70, 60, 50], PhoneSettings.QualityChoices);
        Assert.True(SettingsStore.WithQuality(new PhoneSettings(), 70) is { Quality: 70 });
        Assert.True(SettingsStore.WithQuality(new PhoneSettings { Quality = 70 }, 0) is { Quality: 0 });
        Assert.Null(SettingsStore.WithQuality(new PhoneSettings(), 75));
        Assert.Equal(0, Cli.ParseQuality("auto"));
        Assert.Equal(90, Cli.ParseQuality("90"));
        Assert.Equal(50, Cli.ParseQuality("50%"));
        foreach (var bad in new[] { "0", "85", "", "high", "-80" })
            Assert.Null(Cli.ParseQuality(bad), bad);
    }

    // Maximum frame rate (owner, 2026-12-16): Automatic (0) or a step
    public static void MaximumFrameRateSetting()
    {
        var path = Path.Combine(Temp.Dir(), "settings.json");
        SettingsStore.Save(path, new PhoneSettings { MaxFps = 45, Quality = 70 });
        Assert.True(SettingsStore.Load(path) is { MaxFps: 45, Quality: 70 });
        Assert.Equal(45, System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!["max_fps"]!.GetValue<int>());
        File.WriteAllText(path, """{"max_fps": 1000, "quality": 70}""");
        Assert.True(SettingsStore.Load(path) is { MaxFps: 0, Quality: 70 });
        Assert.Seq([0, 60, 45, 30, 20, 15], PhoneSettings.FpsChoices);
        Assert.Null(SettingsStore.WithMaxFps(new PhoneSettings(), 50));
        Assert.Equal(0, Cli.ParseMaxFps("auto"));
        Assert.Equal(45, Cli.ParseMaxFps("45"));
        Assert.Equal(60, Cli.ParseMaxFps("60 fps"));
        foreach (var bad in new[] { "0", "50", "", "fast", "-15", "60%" })
            Assert.Null(Cli.ParseMaxFps(bad), bad);
    }

    // at the bottom right, above the taskbar (KiteOS test_side_card_places; owner, 2026-12-16)
    public static void SideCardPlaces()
    {
        Assert.Equal((1366 - 8 - 394, 720 - 8 - 600), SideCard.Spot(394, 600, 0, 40, 1366, 680, 1.0));
        Assert.Equal((1366 - 8 - 802, 720 - 8 - 433), SideCard.Spot(802, 433, 0, 40, 1366, 680, 1.0));    // landscape
        Assert.Equal((2880 - 12 - 600, 1728 - 12 - 1400), SideCard.Spot(600, 1400, 0, 0, 2880, 1728, 1.5)); // 8 points at 150 %
        Assert.Equal((-8 - 400, 1040 - 8 - 800), SideCard.Spot(400, 800, -1920, 0, 1920, 1040, 1.0));     // a screen at the left
        Assert.Equal((0, 40), SideCard.Spot(1500, 900, 0, 40, 1366, 680, 1.0));                            // too large: its title bar shows
    }

    // the Apps tab's badges and the quiet notifications' time (KiteOS sessions.note_counts / badge_text)
    public static void NoteBadgesAndTimes()
    {
        Assert.Seq(["", "1", "9", "9+", "9+"], new[] { 0, 1, 9, 10, 52 }.Select(PhoneNotes.BadgeText));
        Assert.Equal("", PhoneNotes.BadgeText(-1));
        var counts = PhoneNotes.Counts([("aq1", "com.whatsapp"), ("aq1", "com.whatsapp"), ("aq1", "com.google.android.gm"),
            ("other", "org.telegram"), ("aq1", "")], "aq1");
        Assert.Equal(2, counts.Count);
        Assert.Equal(2, counts["com.whatsapp"]);
        Assert.Equal(1, counts["com.google.android.gm"]);
        Assert.Equal(0, PhoneNotes.Counts([], "aq1").Count);
        var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("2026-12-15T11:00:00Z", PhoneNotes.DisplayTimestamp(now.AddHours(-1).ToUnixTimeMilliseconds(), now));
        Assert.Null(PhoneNotes.DisplayTimestamp(0, now));                                        // not said
        Assert.Null(PhoneNotes.DisplayTimestamp(now.AddDays(1).ToUnixTimeMilliseconds(), now));  // a clock that is off
        Assert.Null(PhoneNotes.DisplayTimestamp(1000, now));                                     // 1970
        Assert.Null(PhoneNotes.DisplayTimestamp(long.MaxValue, now));
    }

    // the launch splash: only the app's icon on a round backdrop with a turning ring (KiteOS kite-phone-splash,
    // owner 2026-12-15: "show loading only with app icon")
    public static void LaunchSplashMeasures()
    {
        Assert.Equal(96.0, SplashLook.Icon);
        Assert.Equal(62.0, SplashLook.Ring);
        Assert.Equal(3.5, SplashLook.Line);
        Assert.Equal(71.0, SplashLook.Disc);
        Assert.Equal(162.0, SplashLook.Side);                       // 2 * (DISC + SHADOW + 2)
        Assert.Equal(1.1, SplashLook.TurnSeconds);
        Assert.True(Math.Abs(SplashLook.Arc - 0.6 * Math.PI) < 1e-12);
        Assert.Equal(30, SplashLook.FrameRate("balanced"));
        Assert.Equal(30, SplashLook.FrameRate(null));
        Assert.Equal(15, SplashLook.FrameRate("saving"));            // Battery saver
        // the shadow darkens towards the disc, and stays inside the splash
        Assert.True(SplashLook.ShadowRing(8) is { Radius: 79.0, Opacity: var faint } && Math.Abs(faint - 0.0055) < 1e-12);
        Assert.True(SplashLook.ShadowRing(1) is { Radius: 72.0, Opacity: var dark } && Math.Abs(dark - 0.044) < 1e-12);
        Assert.True(SplashLook.ShadowRing(8).Radius + 1.5 <= SplashLook.Side / 2);
        // the arc starts at the top of the ring and goes clockwise (rightwards) by 0.6 pi
        var (start, end) = SplashLook.ArcEnds(81, 81);
        Assert.True(Math.Abs(start.X - 81) < 1e-9 && Math.Abs(start.Y - 19) < 1e-9, $"{start}");
        Assert.True(end.X > 81 && end.Y > 81, $"{end}");            // past three o'clock: 0.1 pi below it
        Assert.True(Math.Abs(Math.Sqrt((end.X - 81) * (end.X - 81) + (end.Y - 81) * (end.Y - 81)) - 62) < 1e-9);
        // centred on the picture area, under the window's title bar: the window opens centred on the icon
        Assert.Equal((939, 453), SplashLook.Origin(100, 50, 1920, 1000, 48, 243));   // centre (1060, 574)
        Assert.Equal((-1, -33), SplashLook.Origin(0, 0, 160, 10, 48, 162));         // no room under the bar: centred on its foot
    }

    public static void FitIsRememberedPerApp()
    {
        var path = Path.Combine(Temp.Dir(), "phone-fit.txt");
        Assert.Equal(0, SettingsStore.KeptPhoneSize(path).Count);
        SettingsStore.KeepPhoneSize(path, "com.zhiliaoapp.musically", true);
        SettingsStore.KeepPhoneSize(path, "com.instagram.android", true);
        Assert.True(SettingsStore.KeptPhoneSize(path).SetEquals(["com.zhiliaoapp.musically", "com.instagram.android"]));
        SettingsStore.KeepPhoneSize(path, "com.instagram.android", false);
        Assert.Equal("com.zhiliaoapp.musically\n", File.ReadAllText(path));
        File.AppendAllText(path, "not a package!\n");
        Assert.True(SettingsStore.KeptPhoneSize(path).SetEquals(["com.zhiliaoapp.musically"]));
    }

    public static void AwayPhoneFoundByItsAnnouncedName()
    {
        var services = new List<MdnsService>
        {
            new("adb-15516705CT003604-CurjuY", "_adb-tls-connect._tcp.", "192.168.0.181:46025"),
            new("adb-OTHER123-Ab", "_adb-tls-connect._tcp", "192.168.0.9:41000"),
            new("adb-15516705CT003604-CurjuY", "_adb-tls-pairing._tcp", "192.168.0.181:37000"),
        };
        var byName = new Dictionary<string, PhoneRecord> { ["15516705ct003604"] = new() { Serials = ["adb-15516705CT003604-CurjuY._adb-tls-connect._tcp"] } };
        Assert.Seq([("15516705ct003604", "adb-15516705CT003604-CurjuY._adb-tls-connect._tcp")], Pairing.AwayTargets(services, byName, new HashSet<string>()));
        var bySerial = new Dictionary<string, PhoneRecord> { ["15516705ct003604"] = new() { Serials = ["192.168.0.181:37727"] } };
        Assert.Equal("15516705ct003604", Pairing.AwayTargets(services, bySerial, new HashSet<string>())[0].Id);
        Assert.Equal(0, Pairing.AwayTargets(services, byName, new HashSet<string> { "15516705ct003604" }).Count);
        Assert.Equal(0, Pairing.AwayTargets([], byName, new HashSet<string>()).Count);
        var stranger = new Dictionary<string, PhoneRecord> { ["aq1serial"] = new() { Serials = ["adb-AQ1SERIAL-x._adb-tls-connect._tcp"] } };
        Assert.Equal(0, Pairing.AwayTargets(services, stranger, new HashSet<string>()).Count);
    }

    public static void PhoneAddressFromItsAnnouncement()
    {
        var services = new List<MdnsService> { new("adb-15516705CT003604-CurjuY", "_adb-tls-connect._tcp", "192.168.0.181:43727") };
        var rec = new PhoneRecord { Serials = ["adb-15516705CT003604-CurjuY._adb-tls-connect._tcp"] };
        Assert.Equal("192.168.0.181:43727", Pairing.AddressOf(services, "15516705ct003604", rec));
        Assert.Null(Pairing.AddressOf([], "15516705ct003604", rec));
    }

    public static void OwnAdbPort()
    {
        Assert.Equal("5039", Agent.Adb.Port);
        Assert.Equal("5039", Agent.Adb.OwnServer()["ANDROID_ADB_SERVER_PORT"]);
    }
}
