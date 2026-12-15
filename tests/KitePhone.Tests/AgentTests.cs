// Ports of KiteOS test_phone_agent.py (and the agent parts of test_phone_extras.py) with a fake adb and a runtime
// that runs everything at once: which phone is which, USB before Wi-Fi, one phone at a time, what LaunchApp refuses,
// pairing, forgetting and going dormant when idle, the window flow, the pipe and the command line.
using System.Text.Json.Nodes;
using KitePhone.Agent;
using KitePhone.Core;

namespace KitePhone.Tests;

public static class AgentTests
{
    static Rig Connected(string serial = "AQ1")
    {
        var r = new Rig();
        r.Adb.Props[serial] = ["AQ1SERIAL", "SH-M30", "17", ""];
        r.Agent.OnDevices([Rig.Dev(serial)]);
        return r;
    }

    static void Fails(string name, Func<Task> call)
    {
        var e = Assert.Throws<PhoneError>(() => call().GetAwaiter().GetResult(), $"expected {name}");
        Assert.Equal(name, e.Name);
    }

    public static void ManagedSleepBridge()
    {
        // owner, 2026-12-14: connected, the phone never really sleeps; ScreenBridge darkens it on connect, the
        // companion holds the screen only while it is dark, and a dark phone sleeps for real when let go
        var r = new Rig();
        r.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        r.Adb.Answers["shell pm list packages --show-versioncode"] =
            new AdbResult(0, $"package:{Companion.Package} versionCode:{Companion.MinVersion}\n", "", []);
        r.Agent.OnDevices([Rig.Dev("AQ1")]);
        Assert.False(r.Rt.Running("ScreenBridge").Any(), "not before the companion's service is on");
        r.Adb.Reads[Companion.StateUri] = System.Text.Encoding.UTF8.GetBytes("{\"lock\":true,\"auto_connect\":true}");
        r.Rt.Fire(PhoneAgent.LinkRenew);                                     // asked again: linked now
        var bridge = r.Rt.Running("ScreenBridge").Single();
        Assert.Contains("app_process", bridge.Args);
        Assert.True(bridge.Spec.Stdin);
        bridge.Line("READY");
        Assert.Seq([Companion.ScreenDark], bridge.Written);                  // dark at once on connect
        Assert.True(r.Agent.Managed("aq1serial"));
        r.Adb.Calls.Clear();
        bridge.Line("DARK");
        Assert.True(r.Adb.Called("--ez dark true"), "the companion holds the screen while dark");
        r.Adb.Calls.Clear();
        bridge.Line("LIGHT");                                                // the power button on the dark phone
        Assert.True(r.Adb.Called("--ez dark false"), "lit: the phone is Android's again");
        bridge.Line("ERROR panel nope");                                     // logged, nothing else
        r.Agent.OnDevices([]);                                               // the phone went
        Assert.Equal(Companion.ScreenEnd, bridge.Written[^1]);
        Assert.False(r.Agent.Managed("aq1serial"));
    }

    public static void SecondPhoneIsPairedButNotTakenIntoUse()
    {
        // owner, 2026-12-08: several phones, one connected at a time
        var r = new Rig();
        r.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", "Iwan's AQUOS"];
        r.Adb.Props["INF"] = ["INFSERIAL9", "X6731", "16", "null"];
        var a = r.Agent;
        a.OnDevices([Rig.Dev("AQ1")]);
        Assert.Seq(["aq1serial"], a.Reg.Ids);
        Assert.Equal("aq1serial", a.ActivePhone());
        Assert.Equal("Iwan's AQUOS", a.Reg.NameOf("aq1serial"));
        Assert.Equal(new Live("AQ1", "device", false), a.LiveConnections["aq1serial"]);
        a.OnDevices([Rig.Dev("AQ1"), Rig.Dev("INF")]);
        Assert.Seq(["aq1serial", "infserial9"], a.Reg.Ids.Order());              // remembered
        Assert.Seq(["aq1serial"], a.LiveConnections.Keys);                         // not in use
        Assert.Contains("paired too", r.LastMessage);
        var st = a.State.Phones;
        Assert.Seq(["aq1serial", "infserial9"], st.Select(p => p.Id));
        Assert.True(st[0].Active && !st[1].Active);
    }

    public static void UsbBeatsWifiAndOffline()
    {
        var r = new Rig();
        r.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        r.Adb.Props["192.168.1.5:4000"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        var a = r.Agent;
        a.OnDevices([Rig.Dev("192.168.1.5:4000")]);
        Assert.True(a.LiveConnections["aq1serial"].Wifi);
        a.OnDevices([Rig.Dev("192.168.1.5:4000"), Rig.Dev("AQ1")]);
        Assert.Equal("AQ1", a.LiveConnections["aq1serial"].Serial);
        a.OnDevices([Rig.Dev("192.168.1.5:4000"), Rig.Dev("AQ1", "offline")]);
        Assert.Equal("192.168.1.5:4000", a.LiveConnections["aq1serial"].Serial);
        Assert.Equal("SH-M30", a.Reg.NameOf("aq1serial"));       // no device name: the model
        a.OnDevices([]);
        Assert.Null(a.SerialOf("aq1serial"));
        Assert.Equal("away", a.State.Phones[0].State);
    }

    public static void UnauthorizedAndPermissionsNotes()
    {
        var r = new Rig();
        var a = r.Agent;
        a.OnDevices([Rig.Dev("NEW", "unauthorized"), Rig.Dev("USB2", "no-permissions")]);
        Assert.True(a.Unknown.Count == 2 && a.Unknown["NEW"] == "unauthorized" && a.Unknown["USB2"] == "no-permissions");
        Assert.Equal(0, a.Reg.Count);
        r.Adb.Props["NEW"] = ["NEWSERIAL1", "X6731", "16", ""];       // allowed on the phone: now it is asked who it is
        a.OnDevices([Rig.Dev("NEW")]);
        Assert.Seq(["newserial1"], a.Reg.Ids);
        Assert.Equal(0, a.Unknown.Count);
    }

    public static void PhoneThatWentAwayWhileAsked()
    {
        var r = new Rig();
        r.Agent.OnDevices([Rig.Dev("GONE")]);     // getprop fails: not registered, asked again next time
        Assert.Equal(0, r.Agent.Reg.Count);
        r.Adb.Props["GONE"] = ["GONESERIAL", "M", "16", ""];
        r.Agent.OnDevices([Rig.Dev("GONE")]);
        Assert.Seq(["goneserial"], r.Agent.Reg.Ids);
    }

    public static void LaunchRules()
    {
        var r = new Rig();
        var a = r.Agent;
        Fails("NoPhone", () => a.LaunchAppAsync("nobody", "com.x"));
        Fails("NoPhone", () => a.LaunchAppAsync("../x", "com.x"));
        r.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        a.OnDevices([Rig.Dev("AQ1")]);
        Fails("BadPackage", () => a.LaunchAppAsync("aq1serial", "../../bin/sh"));
        a.Reg.SaveApps("aq1serial", [new("com.whatsapp", "WhatsApp")], "scrcpy");
        a.LaunchAppAsync("aq1serial", "com.whatsapp").Wait();
        var windows = r.Rt.Running("--start-app=").ToList();
        Assert.Equal(1, windows.Count);
        Assert.True(windows[0].Spec.Args.Contains("--window-title=WhatsApp") && windows[0].Spec.Args.Contains("--no-audio"));   // sound on its own
        Assert.True(windows[0].Spec.Args.Contains("--window-x=-32000") && windows[0].Spec.Args.Contains("--window-borderless"));
        Assert.False(windows[0].Spec.Args.Contains("--flex-display") && windows[0].Spec.Args.Any(x => x.StartsWith("--window-width", StringComparison.Ordinal)));
        Assert.Equal(1, r.Rt.Running("--no-video").Count());
        // the frame opens first, then scrcpy's window is found by its process and adopted
        Assert.Equal(1, r.Frames.Opened.Count);
        Assert.Equal("WhatsApp", r.Frames.Opened[0].Title);
        Assert.Contains(".aq1serial.com.whatsapp", r.Frames.Opened[0].AppId);
        r.Rt.Fire(0.1);
        Assert.Equal(r.Rt.Window, r.Frames.Frames[0].Adopted);
        a.LaunchAppAsync("aq1serial", "com.whatsapp").Wait();
        Assert.Equal(1, r.Rt.Running("--start-app=").Count());            // no second window
        Assert.Equal(1, r.Frames.Frames[0].Activated);
        a.LaunchAppAsync("aq1serial", "com.android.settings").Wait();
        Assert.Equal(2, r.Rt.Running("--start-app=").Count());
        Assert.Equal(1, r.Rt.Running("--no-video").Count());              // sound once
        // not connected: the launch waits for the phone instead of failing
        a.OnDevices([]);
        a.LaunchAppAsync("aq1serial", "com.other").Wait();
        Assert.True(a.Waiting.ContainsKey(("aq1serial", "com.other")) && a.Busy());
        a.OnDevices([Rig.Dev("AQ1")]);
        Assert.Equal(0, a.Waiting.Count);
        Assert.True(r.Rt.Running("--start-app=com.other").Any());
        // ... and gives up with a message (a notification too) when it does not come
        a.OnDevices([]);
        a.LaunchAppAsync("aq1serial", "com.late").Wait();
        a.GiveUpWaiting(("aq1serial", "com.late"));
        Assert.Equal(0, a.Waiting.Count);
        Assert.Contains("not connected", r.LastMessage);
    }

    public static void QuickFailureIsRetriedOnce()
    {
        var r = Connected();
        var a = r.Agent;
        a.LaunchAppAsync("aq1serial", "com.x").Wait();
        FakeChild Window() => r.Rt.Children.Last(c => c.Args.Contains("--start-app=") && !c.Stopped);
        var first = Window();
        first.End(1);
        // first again without the encoder settings (a phone may refuse them), then restarted
        var second = Window();
        Assert.True(second != first && second.Args.Contains("--start-app=com.x") && !second.Args.Contains("--video-codec-options"));
        Assert.True(a.Sessions.ContainsKey(("aq1serial", "com.x")));
        second.End(1);
        var third = Window();
        Assert.True(third != second && third.Args.Contains("--start-app=+com.x"));
        third.Line("ERROR: Could not find any ADB device");
        third.End(1);                                   // the second quick failure is shown
        Assert.False(a.Sessions.ContainsKey(("aq1serial", "com.x")));
        Assert.True(r.Messages[^1].Kind == "error" && r.LastMessage.Contains("not connected"));
        Assert.True(r.Frames.Frames.All(f => f.Closed), "the frame closes with scrcpy");
        // closed by the person: scrcpy is ended through its window, no message
        a.LaunchAppAsync("aq1serial", "com.y").Wait();
        var y = Window();
        r.Rt.Fire(0.1);
        var n = r.Messages.Count;
        r.Frames.Frames[^1].UserCloses();
        Assert.True(y.Stopped && y.StoppedWith == r.Rt.Window);
        y.End(0);
        Assert.Equal(n, r.Messages.Count);
        Assert.False(a.Sessions.ContainsKey(("aq1serial", "com.y")));
    }

    public static void Pairing()
    {
        var r = new Rig();
        var a = r.Agent;
        var run = new PairingRun("kiteos-abc", "x", "waiting");
        a.PairingNow = run;
        r.Adb.MdnsList.AddRange([new("kiteos-abc", "_adb-tls-pairing._tcp", "192.168.1.5:37000"),
            new("adb-AQ1-xyz", "_adb-tls-connect._tcp", "192.168.1.5:41000")]);
        r.Adb.PairAnswer = "adb-AQ1-xyz";
        a.PairWorker("kiteos-abc", "secret12", run);
        Assert.True(r.Adb.Called("pair 192.168.1.5:37000 secret12"));
        Assert.Seq(["192.168.1.5:41000"], r.Adb.Connected);
        Assert.True(run.Status == "connecting" && run.Guid == "adb-AQ1-xyz");
        r.Adb.Props["adb-AQ1-xyz._adb-tls-connect._tcp"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        a.OnDevices([Rig.Dev("adb-AQ1-xyz._adb-tls-connect._tcp")]);
        Assert.Equal("done", run.Status);
        Assert.True(r.Messages.Contains(("paired", "SH-M30")));
        Assert.Equal("adb-AQ1-xyz", a.Reg.Get("aq1serial")!.Guid);
        // another phone may be paired now (several phones, one in use)
        var payload = a.StartPairingAsync().GetAwaiter().GetResult();
        Assert.True(payload.StartsWith("WIFI:T:ADB;S:kiteos-", StringComparison.Ordinal));
        a.CancelPairing();
        Assert.Null(a.PairingNow);
    }

    public static void PairingRefusedAndTypedCodes()
    {
        var r = new Rig();
        var a = r.Agent;
        var run = new PairingRun("kiteos-q", "x", "waiting");
        a.PairingNow = run;
        r.Adb.MdnsList.Add(new("kiteos-q", "_adb-tls-pairing._tcp", "10.0.0.2:1"));
        a.PairWorker("kiteos-q", "pw", run);
        Assert.True(run.Status == "failed" && run.Error.Contains("refused"));
        Fails("BadAddress", () => a.PairWithCodeAsync("10.0.0.2", "123456"));
        Fails("BadCode", () => a.PairWithCodeAsync("10.0.0.2:5", "12345"));
        Fails("BadCode", () => a.PairWithCodeAsync("10.0.0.2:5", "12a456"));
    }

    public static void PairingCancelledStopsLooking()
    {
        var r = new Rig();
        var run = new PairingRun("kiteos-z", "x", "waiting");
        run.Cancel.Cancel();
        r.Agent.PairWorker("kiteos-z", "pw", run);
        Assert.False(r.Adb.Called("pair "));
    }

    public static void ForgetAndDormantWhenIdle()
    {
        var r = new Rig();
        r.Adb.Props["192.168.1.5:4000"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        var a = r.Agent;
        a.OnDevices([Rig.Dev("192.168.1.5:4000")]);
        a.Forget("aq1serial");
        Assert.Equal(0, a.Reg.Count);
        Assert.True(r.Adb.Called("disconnect 192.168.1.5:4000"));
        Assert.Contains("Revoke", r.LastMessage);
        // idle: nothing open and no call for longer than the limit -> dormant (the tray instance stays)
        a.LastCall = r.Rt.Now - PhoneAgent.IdleSeconds - 1;
        Assert.True(a.CheckIdle());
        Assert.True(a.Dormant);
    }

    public static void IdleWaitsForWindowsAndSavingIsQuicker()
    {
        var r = Connected();
        var a = r.Agent;
        a.LaunchAppAsync("aq1serial", "com.x").Wait();
        a.Forget("aq1serial");          // nothing paired: only the window keeps it busy until scrcpy has ended
        Assert.True(a.Busy());
        foreach (var c in r.Rt.Children.Where(c => c.Stopped).ToList())
            c.End(0);
        Assert.Equal(0, a.Sessions.Count, "sessions");
        Assert.Equal(0, a.Waiting.Count, "waiting");
        Assert.Null(a.PairingNow, "pairing");
        Assert.False(a.Busy());
        var r2 = new Rig();
        r2.Power.Change("saving");
        r2.Agent.LastCall = r2.Rt.Now - PhoneAgent.IdleSaving - 1;
        r2.Agent.CheckIdle();
        Assert.True(r2.Agent.Dormant);
        var r3 = new Rig();
        r3.Agent.LastCall = r3.Rt.Now - PhoneAgent.IdleSaving - 1;
        r3.Agent.CheckIdle();
        Assert.False(r3.Agent.Dormant);                  // not saving: five minutes
    }

    public static void AgentStaysWhileAPhoneIsPaired()
    {
        var r = Connected();
        r.Agent.LastCall = r.Rt.Now - 10 * PhoneAgent.IdleSeconds;
        r.Agent.CheckIdle();
        Assert.False(r.Agent.Dormant);
    }

    public static void StartListsPhoneAppsOnlyWhileConnected()
    {
        var r = Connected();
        r.Agent.Reg.SaveApps("aq1serial", [new("com.whatsapp", "WhatsApp")], "scrcpy");
        r.Agent.OnDevices([Rig.Dev("AQ1")]);
        r.Agent.OnDevices([]);
        Assert.False(r.Links.Shown.ContainsKey("aq1serial"));
        r.Agent.OnDevices([Rig.Dev("AQ1")]);
        Assert.Seq(["com.whatsapp"], r.Links.Shown["aq1serial"]);
    }

    public static void ListAppsFromTheRegistry()
    {
        var r = Connected();
        r.Agent.Reg.SaveApps("aq1serial", [new("com.b", "Beta"), new("com.a", "alpha")], "scrcpy");
        var apps = r.Agent.ListApps("aq1serial");
        Assert.Seq(["com.a", "com.b"], apps.Select(x => x.Package));
        Assert.Equal("", apps[0].Icon);
        Assert.Throws<PhoneError>(() => r.Agent.ListApps("nobody"));
    }

    public static void SettingsAreKept()
    {
        var r = Connected();
        r.Agent.SetSetting("screen_off", true);
        Assert.True(SettingsStore.Load(r.Places.SettingsFile).ScreenOff);
        Assert.True(r.Agent.State.Settings.ScreenOff);
        r.Agent.SetSetting("start_at_sign_in", true);
        Assert.True(r.Autostart.IsOn);
        Assert.Equal("BadSetting", Assert.Throws<PhoneError>(() => r.Agent.SetSetting("evil", true)).Name);
    }

    public static void SignInEntryFollowsAMovedFolder()
    {
        // a paired phone, and the sign-in entry names another folder (the fake reads that as off): written again
        var moved = new Rig();
        moved.Agent.Reg.Add("p1", "Phone", "S1", "16");
        moved.Agent.Start();
        Assert.True(moved.Autostart.IsOn);
        moved.Agent.Stop();

        // switched off by the user: left off
        var off = new Rig();
        off.Agent.Reg.Add("p1", "Phone", "S1", "16");
        off.Agent.SetSetting("start_at_sign_in", false);
        off.Agent.Start();
        Assert.False(off.Autostart.IsOn);
        off.Agent.Stop();

        // no phone paired: nothing to start for
        var none = new Rig();
        none.Agent.Start();
        Assert.False(none.Autostart.IsOn);
        none.Agent.Stop();
    }

    public static void FitSwitchReopensTheAppTheOtherWay()
    {
        var r = Connected();
        var a = r.Agent;
        a.LaunchAppAsync("aq1serial", "com.zhiliaoapp.musically").Wait();
        Assert.Equal("phone", a.ToggleFit("aq1serial", "com.zhiliaoapp.musically"));
        Assert.True(SettingsStore.KeptPhoneSize(r.Places.FitFile).Contains("com.zhiliaoapp.musically"));
        Assert.Equal("window", a.ToggleFit("aq1serial", "com.zhiliaoapp.musically"));
        Assert.Equal(0, SettingsStore.KeptPhoneSize(r.Places.FitFile).Count);
    }

    public static void PhoneStatusReadAndCached()
    {
        var r = new Rig();
        r.Adb.Answers["shell " + StatusText.Command[..10]] = new AdbResult(0, "  AC powered: false\n  level: 50\n@@RINGER\n2\n", "", []);
        r.Adb.Props["AQ1"] = ["AQ1SERIAL", "SH-M30", "17", ""];
        r.Agent.OnDevices([Rig.Dev("AQ1")]);
        r.Rt.Clock += 60;               // older than STATUS_FRESH: read again
        var first = r.Agent.GetPhoneStatus("aq1serial");
        var st = r.Agent.GetPhoneStatus("aq1serial");
        Assert.NotNull(st);
        Assert.Equal(50, st!.Battery);
        Assert.Equal("normal", st.Ringer);
        Assert.True(st.Link.Connected);
        Assert.Equal("SH-M30", st.Name);
        Assert.True(first is null || first.Battery == 50);
        var away = new Rig();
        away.Agent.Reg.Add("p1", "Phone", "S1", "16");
        Assert.True(away.Agent.GetPhoneStatus("p1") is { Link.Connected: false });
    }

    public static void RingerFollowsThePhoneAtOnce()
    {
        // owner, 2026-12-08: what the phone has was not always what the toggle showed
        var r = Connected();
        var a = r.Agent;
        a.StatusCache["aq1serial"] = new StatusEntry { Phone = new PhoneRead { Battery = 50, Ringer = "normal" }, Ms = 5, Time = 0 };
        var changed = 0;
        a.Changed += () => changed++;
        a.OnEvent("aq1serial", """{"type":"ringer","mode":"silent"}""");
        r.Rt.Fire(0);
        Assert.Equal("silent", a.StatusCache["aq1serial"].Phone!.Ringer);
    }

    public static void PhoneNotificationShownAndClosed()
    {
        var r = Connected();
        var a = r.Agent;
        a.OnEvent("aq1serial", """{"type":"posted","key":"k1","package":"com.x","app":"X","title":"Ann","text":"Hi","actions":[{"index":0,"title":"Reply"}]}""");
        var key = PhoneAgent.NoteKey("aq1serial", "k1");
        Assert.True(r.Notifier.Notes.TryGetValue(key, out var note) && note.Title == "Ann" && note.Buttons == 1);
        a.OnEvent("aq1serial", """{"type":"removed","key":"k1"}""");
        Assert.False(r.Notifier.Notes.ContainsKey(key));
    }

    // companion 1.0.44: what is already in the phone's tray when it connects comes first, marked "earlier" (owner,
    // 2026-12-15): quietly into the notification centre, at the phone's own time
    public static void EarlierNotificationsGoInQuietly()
    {
        var r = Connected();
        var a = r.Agent;
        a.OnEvent("aq1serial", """{"type":"posted","key":"k1","package":"com.whatsapp","app":"WhatsApp","title":"Ann","text":"Hi","when":1765800000000,"earlier":true}""");
        var key = PhoneAgent.NoteKey("aq1serial", "k1");
        Assert.Equal((true, 1765800000000L), r.Notifier.How[key]);
        // a live one pops up as before
        a.OnEvent("aq1serial", """{"type":"posted","key":"k2","package":"com.whatsapp","app":"WhatsApp","title":"Bob","text":"Yo","when":1765800001000}""");
        Assert.False(r.Notifier.How[PhoneAgent.NoteKey("aq1serial", "k2")].Quiet);
        // the stream opened again (a reconnect): the same one again replaces it, it is not a second one
        a.OnEvent("aq1serial", """{"type":"posted","key":"k1","package":"com.whatsapp","app":"WhatsApp","title":"Ann","text":"Hi","when":1765800000000,"earlier":true}""");
        Assert.Equal(2, r.Notifier.Notes.Count);
        Assert.Equal(2, a.State.Phones[0].Notes["com.whatsapp"]);
    }

    // a red badge on the Apps tab's tiles (owner, 2026-12-15): the notifications shown here now, per app
    public static void BadgesCountTheNotificationsShown()
    {
        var r = Connected();
        var a = r.Agent;
        a.Start();              // the toasts' events (dismissed here) are followed from Start
        var changed = 0;
        a.Changed += () => changed++;
        Assert.Equal(0, a.State.Phones[0].Notes.Count);
        a.OnEvent("aq1serial", """{"type":"posted","key":"k1","package":"com.whatsapp","app":"WhatsApp","title":"Ann"}""");
        a.OnEvent("aq1serial", """{"type":"posted","key":"k2","package":"com.whatsapp","app":"WhatsApp","title":"Bob"}""");
        a.OnEvent("aq1serial", """{"type":"posted","key":"k3","package":"com.google.android.gm","app":"Gmail","title":"Mail"}""");
        Assert.True(changed >= 3, "Changed when one comes");
        var notes = a.State.Phones[0].Notes;
        Assert.Equal(2, notes["com.whatsapp"]);
        Assert.Equal(1, notes["com.google.android.gm"]);
        // an update of one already shown: the same count, nothing to redraw
        changed = 0;
        a.OnEvent("aq1serial", """{"type":"posted","key":"k1","package":"com.whatsapp","app":"WhatsApp","title":"Ann","text":"again"}""");
        Assert.Equal(0, changed);
        // gone on the phone, or dismissed here: counted no more
        a.OnEvent("aq1serial", """{"type":"removed","key":"k2"}""");
        Assert.Equal(1, a.State.Phones[0].Notes["com.whatsapp"]);
        r.Notifier.Dismiss(PhoneAgent.NoteKey("aq1serial", "k3"));
        Assert.False(a.State.Phones[0].Notes.ContainsKey("com.google.android.gm"));
        Assert.True(changed >= 2);
        // notifications switched off: none left
        a.SetSetting("notifications", false);
        Assert.Equal(0, a.State.Phones[0].Notes.Count);
    }

    public static void RemoteAdbServerIsLeftAlone()
    {
        // KiteOS: with ADB_SERVER_SOCKET set the agent never kills the server (it is someone else's)
        Assert.Equal(Agent.Adb.RemoteServer, Environment.GetEnvironmentVariable("ADB_SERVER_SOCKET") is { Length: > 0 });
    }

    public static void PipeAnswersInJsonLines()
    {
        var r = Connected();
        using var pipe = new PipeServer(r.Agent, r.Notifier, "kitephone-test-" + Environment.ProcessId);
        var state = JsonNode.Parse(pipe.Handle("""{"method":"GetState"}""").Result)!;
        Assert.True(state["ok"]!.GetValue<bool>());
        Assert.Equal("aq1serial", state["result"]!["phones"]![0]!["id"]!.GetValue<string>());
        var bad = JsonNode.Parse(pipe.Handle("""{"method":"LaunchApp","args":["aq1serial","../x"]}""").Result)!;
        Assert.False(bad["ok"]!.GetValue<bool>());
        Assert.Equal("BadPackage", bad["error"]!["name"]!.GetValue<string>());
        Assert.Equal("BadRequest", JsonNode.Parse(pipe.Handle("nonsense").Result)!["error"]!["name"]!.GetValue<string>());
        var notified = JsonNode.Parse(pipe.Handle("""{"method":"Notify","args":["Hello"]}""").Result)!;
        Assert.True(notified["ok"]!.GetValue<bool>() && r.Notifier.Toasts.Contains("Hello"));
        var set = JsonNode.Parse(pipe.Handle("""{"method":"SetSetting","args":["screen_off","true"]}""").Result)!;
        Assert.True(set["ok"]!.GetValue<bool>() && r.Agent.State.Settings.ScreenOff);
    }

    public static void PipeQuitAnswersThenQuits()
    {
        // KitePhone quit: the instance is asked to quit (the app then stops the agent and adb, as the tray's Quit)
        var r = Connected();
        using var pipe = new PipeServer(r.Agent, r.Notifier, "kitephone-test-quit-" + Environment.ProcessId);
        int asked = 0;
        pipe.QuitRequested += () => asked++;
        var answer = JsonNode.Parse(pipe.Handle("""{"method":"Quit"}""").Result)!;
        Assert.True(answer["ok"]!.GetValue<bool>());
        Assert.Equal(1, asked);
    }

    public static void CommandLineNames()
    {
        Assert.Equal(("p1", (string?)"com.x"), Cli.ParseAppId(Paths.AppId + ".p1.com.x"));
        Assert.Equal(("p1", (string?)"com.x.y"), Cli.ParseAppId("phone.p1.com.x.y"));
        Assert.Equal(((string?)null, (string?)null), Cli.ParseAppId("phone.../x.com.x"));
        Assert.Equal(((string?)null, (string?)null), Cli.ParseAppId("other.p1.com.x"));
        List<JsonObject> phones = [new() { ["id"] = "p1" }, new() { ["id"] = "p2" }];
        Assert.Equal(("p1", (string?)"com.x"), Cli.Pick(phones, ["com.x"], needPackage: true));
        Assert.Equal(("p2", (string?)"com.x"), Cli.Pick(phones, ["p2", "com.x"], needPackage: true));
        Assert.Equal(("p1", (string?)null), Cli.Pick(phones, []));
        Assert.Throws<Exception>(() => Cli.Pick([], []));
    }
}
