// Ports of KiteOS test_phone_status.py and the pure parts of test_phone_extras.py: the phone's own state, the
// companion's lines and reads, and the Library's names and paths.
using System.Text.Json.Nodes;
using KitePhone.Agent;
using KitePhone.Core;

namespace KitePhone.Tests;

public static class PhoneTests
{
    const string Infinix = """
          AC powered: true
          USB powered: false
          Wireless powered: false
          status: 2
          level: 76
          Capacity level: 3
        @@WIFI
        mWifiInfo SSID: "Residence4", BSSID: 04:95:e6:30:d1:81, MAC: 46:bb:d7:37:e1:c3, IP: /192.168.0.181, RSSI: -51, Link speed: 19Mbps, Tx Link speed: 19Mbps, Max Supported Tx Link speed: 150Mbps, Rx Link speed: 65Mbps
        @@TEL
            mServiceState={mVoiceRegState=3(POWER_OFF), mDataRegState=3(POWER_OFF), mOperatorAlphaLong=null, mOperatorAlphaShort=null}
            mSignalStrength=SignalStrength:{mAverageLevel=0mCdma=CellSignalStrengthCdma: level=0,mGsm=CellSignalStrengthGsm: rssi=2147483647 mLevel=0}

        """;

    const string OnMobile = """
          AC powered: false
          USB powered: false
          status: 3
          level: 41
        @@WIFI
        mWifiInfo SSID: <unknown ssid>, BSSID: <none>, RSSI: -127
        @@TEL
            mServiceState={mVoiceRegState=0(IN_SERVICE), mDataRegState=0(IN_SERVICE), mOperatorAlphaLong=Telkomsel, mOperatorAlphaShort=TSEL}
            mSignalStrength=SignalStrength:{mLte=CellSignalStrengthLte: rssi=-61 level=3,mNr=CellSignalStrengthNr: level=0}

        """;

    static readonly string[] Sessions =
    [
        "      package=com.iwankurnia.music",
        "      active=true",
        "      state=PlaybackState {state=PLAYING(3), position=57461, buffered position=124917, speed=1.0}",
        "      metadata: size=38, description=Rose Petals, S. Carey, Hundred Acres",
        "      package=com.android.bluetooth",
        "      active=false",
        "      state=PlaybackState {state=ERROR(7), position=0}",
        "      metadata: size=0, description=null",
    ];

    public static void InfinixOnWifiWithoutMobile()
    {
        var st = StatusText.Parse(Infinix);
        Assert.Equal(new PhoneRead { Battery = 76, Charging = true, Wifi = "Residence4", WifiBars = 4, Mobile = null, MobileBars = 0, WifiLink = 65 }, st);
        Assert.Equal("Battery 76 %, charging · Wi-Fi Residence4 · No mobile network", StatusText.PhoneWords(st));
    }

    public static void OnMobileWithoutWifi()
    {
        var st = StatusText.Parse(OnMobile);
        Assert.True(st.Battery == 41 && !st.Charging);
        Assert.True(st.Wifi is null && st.WifiBars == 0);
        Assert.True(st.Mobile == "Telkomsel" && st.MobileBars == 3);
    }

    public static void NothingAnswered()
    {
        Assert.Null(StatusText.Parse("").Battery);
        Assert.Equal("", StatusText.PhoneWords(null));
    }

    public static void WifiBarsAndLinkWords()
    {
        Assert.Seq([4, 3, 2, 1, 0, 0], new int?[] { -40, -60, -70, -80, -95, null }.Select(StatusText.WifiBars));
        Assert.Equal("Connected by Wi-Fi · 204 ms", StatusText.LinkWords(new LinkInfo { Connected = true, How = "wifi", Ms = 204 }));
        Assert.Equal("Connected by cable", StatusText.LinkWords(new LinkInfo { Connected = true, How = "cable" }));
        Assert.Equal("Not connected", StatusText.LinkWords(new LinkInfo()));
        Assert.Equal("Connected by Wi-Fi · 5 ms · 30 fps", StatusText.LinkWords(new LinkInfo { Connected = true, How = "wifi", Ms = 5, Fps = 30 }));
    }

    public static void NowPlayingFromTheSessionsStack()
    {
        var m = StatusText.ParseMedia(Sessions);
        Assert.Equal(new MediaInfo { Package = "com.iwankurnia.music", Title = "Rose Petals", Artist = "S. Carey", Album = "Hundred Acres", Playing = true }, m);
        Assert.False(StatusText.ParseMedia(Sessions.Select(x => x.Replace("PLAYING(3)", "PAUSED(2)")))!.Playing);
        Assert.Null(StatusText.ParseMedia(Sessions[4..]));
        Assert.Null(StatusText.ParseMedia([]));
        Assert.Equal("Rose Petals", StatusText.Parse("@@MEDIA\n" + string.Join("\n", Sessions)).Media?.Title);
        Assert.Seq(["cmd", "media_session", "dispatch", "next"], StatusText.MediaKeyArgs("next")!);
        Assert.Null(StatusText.MediaKeyArgs("rm -rf"));
    }

    public static void StatusReadSucceedsWithNothingPlaying() => Assert.True(StatusText.Command.TrimEnd().EndsWith("true", StringComparison.Ordinal));

    public static void RingerReadWithTheStatus()
    {
        Assert.Equal("vibrate", StatusText.Parse("level: 50\n@@WIFI\n@@TEL\n@@RINGER\n1\n@@MEDIA\n").Ringer);
        Assert.Null(StatusText.Parse("level: 50\n").Ringer);
    }

    public static void EventLines()
    {
        var line = new JsonObject
        {
            ["type"] = "posted", ["key"] = "0|com.whatsapp|1|x|10", ["package"] = "com.whatsapp", ["app"] = "WhatsApp",
            ["title"] = "Ann", ["text"] = "Hi", ["when"] = 5,
            ["actions"] = new JsonArray(new JsonObject { ["index"] = 1, ["title"] = "Mark as read" }, new JsonObject { ["index"] = "x", ["title"] = "bad" }),
        }.ToJsonString();
        var e = Companion.ParseEvent(line)!;
        Assert.True(e.Type == "posted" && e.App == "WhatsApp");
        Assert.Seq([new NoteAction(1, "Mark as read")], e.Actions);
        Assert.False(e.Earlier);
        // companion 1.0.44: those already in the tray when the stream opens; only a JSON true counts
        Assert.True(Companion.ParseEvent("""{"type":"posted","key":"k","earlier":true,"when":1765800000000}""") is { Earlier: true, When: 1765800000000 });
        foreach (var other in new[] { "\"true\"", "1", "false", "null" })
            Assert.False(Companion.ParseEvent($$"""{"type":"posted","key":"k","earlier":{{other}}}""")!.Earlier, other);
        Assert.True(Companion.ParseEvent("""{"type":"removed","key":"k"}""") is { Type: "removed", Key: "k" });
        Assert.True(Companion.ParseEvent("""{"type":"hello","ringer":"vibrate"}""") is { Type: "hello", Ringer: "vibrate" });
        Assert.True(Companion.ParseEvent("""{"type":"ringer","mode":"loud"}""") is { Type: "ringer", Ringer: null });
        foreach (var junk in new[] { "", "nonsense", """{"type":"posted"}""", """{"type":"other","key":"k"}""", "[1]" })
            Assert.Null(Companion.ParseEvent(junk), junk);
    }

    public static void ClipboardLines()
    {
        var line = Companion.ClipLine("héllo\nthere")!;
        Assert.True(line.StartsWith("S ", StringComparison.Ordinal) && line.EndsWith('\n') && !line[..^1].Contains('\n'));
        Assert.Equal(("clip", (string?)"héllo\nthere"), Companion.ParseClipLine("C " + line[2..].Trim()));
        Assert.Equal(("ready", (string?)null), Companion.ParseClipLine("READY"));
        Assert.Equal(("error", (string?)"listen"), Companion.ParseClipLine("ERROR listen"));
        Assert.Null(Companion.ClipLine(""));
        Assert.Null(Companion.ClipLine(new string('x', Companion.MaxClip + 1)));
        foreach (var junk in new[] { "C !!!", "C ", "N", "", "hello" })
            Assert.Null(Companion.ParseClipLine(junk), junk);
    }

    public static void CommandsAreQuotedForThePhone()
    {
        var args = Companion.DismissArgs("0|com.x|1|null|10123");
        Assert.Seq(["am", "broadcast", "-n", "org.kiteos.phone.companion/.CommandReceiver", "-a", "org.kiteos.phone.companion.DISMISS"], args[..6]);
        Assert.Equal("'0|com.x|1|null|10123'", args[^1]);
        Assert.Seq(["--ei", "index", "2"], Companion.PressArgs("k", 2)[^3..]);
        Assert.Seq(["cmd", "audio", "set-ringer-mode", "SILENT"], Companion.RingerArgs("silent"));
        Assert.Throws<ArgumentException>(() => Companion.RingerArgs("loud"));
        Assert.Equal("allow_listener", Companion.ListenerArgs(true)[2]);
        Assert.Equal("org.kiteos.phone.companion/org.kiteos.phone.companion.PhoneNotifications", Companion.ListenerArgs(false)[3]);
    }

    public static void KeepAwakeCommands()
    {
        var a = Companion.ConnectedArgs(150, "eyvan's laptop");
        Assert.Equal("'eyvan'\"'\"'s laptop'", a[11]);
        // low-latency Wi-Fi on the phone only over Wi-Fi (companion 1.0.40)
        var s = Companion.ConnectedArgs(75, "k", streaming: true);
        Assert.Equal("streaming", s[13]);
        Assert.Equal("true", s[14]);
        Assert.Equal("wifi_link", s[16]);
        Assert.Equal("false", s[17]);
        Assert.Equal("true", Companion.ConnectedArgs(75, "k", true, wifiLink: true)[17]);
        // managed sleep instead of the KiteOS lock (companion 1.0.41): the screen held only while dark
        Assert.Equal("managed_sleep", s[22]);
        Assert.Equal("true", s[23]);
        Assert.Equal("dark", s[25]);
        Assert.Equal("false", s[26]);
        Assert.Equal("true", Companion.ConnectedArgs(75, "k", dark: true)[26]);
        Assert.Equal(44, Companion.MinVersion);
        Assert.Contains("app_process / org.kiteos.phone.companion.ScreenBridge", Companion.ScreenCommand);
        Assert.Equal(("ready", (string?)null), Companion.ParseScreenLine("READY"));
        Assert.Equal(("dark", (string?)null), Companion.ParseScreenLine("DARK\r"));
        Assert.Equal(("light", (string?)null), Companion.ParseScreenLine(" LIGHT"));
        Assert.Equal(("error", (string?)"lock nope"), Companion.ParseScreenLine("ERROR lock nope"));
        foreach (var junk in new[] { "", "DEBUG display on=true", "dark", "LIGHTS" })
            Assert.Null(Companion.ParseScreenLine(junk), junk);
        Assert.Null(Companion.AwakeArgs("reboot"));
    }

    public static void MediaAndPackagesReads()
    {
        var doc = """
            {"total": 3, "offset": 0, "items": [
              {"id": 5, "kind": "video", "name": "a.mp4", "path": "/sdcard/DCIM/a.mp4", "size": 10, "duration": 3000},
              {"id": 6, "kind": "photo", "name": "b.jpg", "path": "relative/b.jpg"},
              {"id": 7, "kind": "photo", "name": "c.jpg", "path": "/sdcard/../etc/c.jpg"},
              {"id": "8", "path": "/sdcard/d.jpg"}]}
            """;
        var m = Companion.ParseMedia(Encoding.UTF8.GetBytes(doc))!;
        Assert.Equal(3, m.Total);
        Assert.Seq([5L], m.Items.Select(i => i.Id));
        Assert.Equal("video", m.Items[0].Kind);
        Assert.Null(Companion.ParseMedia("oops"u8.ToArray()));
        Assert.Equal("v5", Companion.ThumbName("video", 5));
        Assert.Equal("i6", Companion.ThumbName("photo", 6));
        byte[] jpeg = [0xff, 0xd8, 0xff, .. Enumerable.Repeat((byte)'1', 10)];
        byte[] blob = [0, 0, 0, 2, (byte)'v', (byte)'5', 0, 0, 0, (byte)jpeg.Length, .. jpeg, .. "junk"u8.ToArray()];
        var thumbs = Companion.ParseThumbs(blob);
        Assert.True(thumbs.Count == 1 && thumbs["v5"].SequenceEqual(jpeg));
        var apps = Companion.ParsePackages(Encoding.UTF8.GetBytes("""
            {"apps": [{"package": "com.x", "label": "X", "version": "1.2", "apk": 100, "data_bytes": 5},
                      {"package": "bad name"}, {"label": "no package"}]}
            """))!;
        Assert.Seq(["com.x"], apps.Select(a => a.Package));
        Assert.Equal(5L, apps[0].DataBytes);
        Assert.Null(apps[0].CacheBytes);
    }

    public static void IconBundles()
    {
        byte[] png = [.. Companion.PngMagic, .. new byte[20]];
        byte[] Frame(string name, byte[] data) => [.. BitConverter.GetBytes(name.Length).Reverse(), .. Encoding.ASCII.GetBytes(name),
            .. BitConverter.GetBytes(data.Length).Reverse(), .. data];
        // KiteOS test_parse_icon_bundle; the names are checked by the reader against the packages it asked for
        byte[] both = [.. Frame("com.a", png), .. Frame("com.b", png)];
        Assert.Seq(["com.a", "com.b"], Companion.ParseIconBundle(both).Keys);
        Assert.Equal(0, Companion.ParseIconBundle("Error: java.io.FileNotFoundException"u8.ToArray()).Count);
        Assert.Seq(["com.a"], Companion.ParseIconBundle(both[..^3]).Keys);          // a cut-off read keeps what came whole
        Assert.Equal(0, Companion.ParseIconBundle(Frame("com.a", "GIF89a"u8.ToArray())).Count);
    }

    public static void CompanionVersion()
    {
        Assert.Equal(28, Companion.ParseVersion("package:org.kiteos.phone.companion versionCode:28\n"));
        Assert.Equal(0, Companion.ParseVersion(""));
    }

    public static void PullNamesAreSafe()
    {
        Assert.Equal("passwd", LibraryText.SafeName("../../etc/passwd"));
        Assert.Equal("file", LibraryText.SafeName(".."));
        Assert.Equal("we_ird_name_.jpg", LibraryText.SafeName("we:ird*name?.jpg"));
        Assert.Equal("b", LibraryText.SafeName("../b"));
        Assert.Equal("_CON.txt", LibraryText.SafeName("CON.txt"));      // a Windows device name
        Assert.Equal("name", LibraryText.SafeName("name. . "));
        var dir = Temp.Dir();
        Assert.Equal(Path.Combine(dir, "a.jpg"), LibraryText.FreePath(dir, "a.jpg"));
        File.WriteAllText(Path.Combine(dir, "a.jpg"), "x");
        Assert.Equal(Path.Combine(dir, "a (2).jpg"), LibraryText.FreePath(dir, "a.jpg"));
    }

    public static void FilesStayInThePhonesStorage()
    {
        foreach (var ok in new[] { "/sdcard", "/sdcard/DCIM/a b.jpg", "/storage/ABCD-1234/x" })
            Assert.True(LibraryText.PhonePathOk(ok), ok);
        foreach (var bad in new[] { "/sdcard/../data", "/data/x", "sdcard/x", "/sdcard/x\ny", "/sdcardx", "/sdcard/./x", null })
            Assert.False(LibraryText.PhonePathOk(bad), bad ?? "null");
        Assert.True(LibraryText.Protected("/sdcard") && LibraryText.Protected("/sdcard/Android") && !LibraryText.Protected("/sdcard/DCIM"));
    }

    public static void MemoryCardsFromThePhonesVolumes()
    {
        // KiteOS test_memory_cards_from_the_phones_volumes (owner, 2026-12-15: the Files tab shows the microSD card
        // too): Android's mounted public volumes, an SD/MMC card by block major 179
        const string Out = "private mounted null\npublic:179,2 mounted 6AB8-DE0D\nemulated;0 mounted null\n" +
                           "public:8,1 mounted 1234-ABCD\r\npublic:179,9 unmounted 9999-0000\npublic:8,3 mounted ../x\n" +
                           "public:8,4 mounted null\npublic:8,5 mounted 5555-EEEE\n";
        Assert.Seq([new PhoneVolume("/storage/6AB8-DE0D", "SD card", true), new PhoneVolume("/storage/1234-ABCD", "USB drive", false),
                new PhoneVolume("/storage/5555-EEEE", "USB drive 2", false)], LibraryText.ParseVolumes(Out));
        Assert.Equal(0, LibraryText.ParseVolumes("").Count);
        Assert.Equal(0, LibraryText.ParseVolumes(null).Count);
        Assert.Seq(["SD card", "SD card 2"],
            LibraryText.ParseVolumes("public:179,1 mounted AAAA-1111\npublic:179,3 mounted BBBB-2222\n").Select(v => v.Name));
        // a card's root and its Android folder are never deleted; what is in it may be
        foreach (var kept in new[] { "/storage/6AB8-DE0D", "/storage/6AB8-DE0D/Android", "/storage/6AB8-DE0D/", "/storage/emulated/0",
                     "/storage/emulated/0/Android", "/storage/emulated", "/storage", "/sdcard", "/sdcard/Android" })
            Assert.True(LibraryText.Protected(kept), kept);
        foreach (var free in new[] { "/storage/6AB8-DE0D/DCIM", "/storage/6AB8-DE0D/Android/data", "/sdcard/DCIM", "/storage/emulated/0/DCIM" })
            Assert.False(LibraryText.Protected(free), free);
        // the cards' folders are where Files may go
        Assert.True(LibraryText.PhonePathOk("/storage/6AB8-DE0D") && LibraryText.PhonePathOk("/storage/6AB8-DE0D/DCIM/a.jpg"));
    }

    public static void ListingFoldersFirst()
    {
        var got = LibraryText.ParseListing("regular file/12/2/b.txt\ndirectory/4096/1/DCIM\nsymbolic link/9/1/x\nnonsense\ndirectory/0/0/.\n", "/sdcard/");
        Assert.Seq([("DCIM", true), ("b.txt", false), ("x", false)], got.Select(e => (e.Name, e.IsFolder)));
        Assert.Equal("/sdcard/DCIM", got[0].Path);
        Assert.Equal(12L, got[1].Size);
    }

    public static void ApkOneFileOrParts()
    {
        Assert.Seq(["/data/app/x/base.apk"], LibraryText.ApkPaths("package:/data/app/x/base.apk\n"));
        Assert.Seq(["/d/base.apk", "/d/split_en.apk"], LibraryText.ApkPaths("package:/d/base.apk\npackage:/d/split_en.apk\nnonsense\n"));
    }

    public static void RunnableFilesAreNotOpened()
    {
        Assert.True(LibraryText.MayOpen("a.jpg") && LibraryText.MayOpen("notes.txt") && LibraryText.MayOpen("a.pdf"));
        foreach (var bad in new[] { "setup.exe", "x.BAT", "a.ps1", "run.cmd", "evil.lnk", "a.js", "a.msi", "a.scr", "x.hta" })
            Assert.False(LibraryText.MayOpen(bad), bad);
    }
}
