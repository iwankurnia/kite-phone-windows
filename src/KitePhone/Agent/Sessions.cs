// Windows of phone apps (KiteOS agent.py: m_LaunchApp, start_session, spawn, the launch window, on_session_end,
// protected videos, the phone's sound, m_MirrorScreen).
//
// Windows: the frame (IAppFrames) takes the place of KiteOS's launch window (kite-phone-splash) and kite-decor's
// title bar. It opens first, with the app's icon and a spinner; scrcpy starts off-screen at the frame's client size;
// its window (class SDL_app, found by process id) is taken into the frame as soon as it shows. Closing the frame ends
// scrcpy (WM_CLOSE, killed after 2 s); scrcpy ending closes the frame.
using KitePhone.Core;

namespace KitePhone.Agent;

public sealed partial class PhoneAgent
{
    /// <summary>scrcpy shows its window only after the first frame: after WindowLookMax s at 0.1 s it is looked for
    /// once a second, up to this long (a slow phone over Wi-Fi).</summary>
    internal const double WindowLookSlowMax = 60;

    public Task LaunchAppAsync(string phoneId, string package) => Sync(() =>
    {
        Touch();
        NeedPhone(phoneId);
        NeedTools();
        if (!Names.ValidPackage(package))
            throw new PhoneError("BadPackage", "That is not an app name.");
        var key = (phoneId, package);
        if (_sessions.ContainsKey(key))
        {
            Focus(phoneId, package);
            return;
        }
        var serial = SerialOf(phoneId);
        if (serial is null && !LinkOn)
            throw new PhoneError("LinkOff", "The phone link is off. Switch Phone on in Quick settings first.");
        if (serial is null)
        {
            if (!_waiting.ContainsKey(key))
            {
                _waiting[key] = Rt.Now + LaunchWait;
                EnsureTracking();
                Once(LaunchWait, () => GiveUpWaiting(key));
            }
            return;
        }
        StartSession(phoneId, package, serial);
    });

    internal void GiveUpWaiting((string, string) key)
    {
        if (_waiting.Remove(key) && !_sessions.ContainsKey(key))
            Say("error", AwayText(key.Item1), notify: true);
    }

    /// <summary>A phone came: open the apps that were waiting for it.</summary>
    void StartWaiting()
    {
        foreach (var key in _waiting.Keys.ToList())
        {
            var serial = SerialOf(key.Item1);
            if (serial is null || !Reg.Contains(key.Item1))
                continue;
            _waiting.Remove(key);
            if (!_sessions.ContainsKey(key))
                StartSession(key.Item1, key.Item2, serial);
        }
    }

    // KiteOS start_session; QUALITY: the window's picture quality when it reopens (null: the screen's default)
    void StartSession(string phoneId, string package, string serial, int? quality = null)
    {
        var label = Reg.Apps(phoneId).FirstOrDefault(a => a.Package == package)?.Label ?? package;
        // the sound comes from a session of its own (SoundOn), never a window
        var s = new Session(phoneId, package, label, serial) { Audio = false, Quality = quality };
        _sessions[(phoneId, package)] = s;
        SoundOn(phoneId, serial);
        // every launch wakes the phone (it may have been put to sleep since)
        Wake(serial);
        CheckUnlocked(phoneId, serial);
        KeepAwake(phoneId);
        if (_linked.ContainsKey(phoneId))
            RenewLink(phoneId);         // streaming now: low-latency Wi-Fi on the phone (over Wi-Fi only)
        if (!OpenFrame(s))
            return;
        SpawnMeasured(s);
        WatchDrops(phoneId, serial);
        Changed_();
    }

    public void CloseApp(string phoneId, string package)
    {
        Touch();
        if (_sessions.TryGetValue((phoneId, package), out var s))
            EndSession(s);
    }

    /// <summary>Ends a window: its scrcpy (gracefully), or at once when scrcpy has not started yet.</summary>
    void EndSession(Session s)
    {
        s.Closing = true;
        if (s.Proc is not null)
            s.Proc.Stop(s.Window);
        else
            Finish(s, ok: true);
    }

    /// <summary>KiteOS close_on_phone: a window closed here; its app is paused if it is what the phone plays, then
    /// taken off the phone's recent apps. HANDED_OVER: closed there too, and the phone locked again.</summary>
    void CloseOnPhone(string serial, string package, bool handedOver)
    {
        var r = Adb.Shell(serial, 15, StatusText.Command);
        var media = r.Ok ? StatusText.Parse(r.Out).Media : null;
        if (media is { Playing: true } && media.Package == package)
            Adb.Shell(serial, 10, "cmd", "media_session", "dispatch", "pause");
        Adb.Shell(serial, 15, Streaming.CloseTaskCommand(package, handedOver));
        if (handedOver)
            Adb.Shell(serial, 10, Companion.MirrorArgs(false));
    }

    /// <summary>KiteOS m_MirrorScreen: the phone's own screen in a window; the companion closes its lock meanwhile.</summary>
    public Task MirrorScreenAsync(string phoneId) => Sync(() =>
    {
        Touch();
        NeedPhone(phoneId);
        NeedTools();
        var key = (phoneId, Streaming.Screen);
        if (_sessions.ContainsKey(key))
        {
            Focus(phoneId, Streaming.Screen);
            return;
        }
        var serial = SerialOf(phoneId) ?? throw new PhoneError("Away", AwayText(phoneId));
        var s = new Session(phoneId, Streaming.Screen, NameOf(phoneId), serial) { Audio = false };
        _sessions[key] = s;
        Wake(serial);
        Rt.Background(() => Adb.Shell(serial, 10, Companion.MirrorArgs(true)));
        KeepAwake(phoneId);
        SoundOn(phoneId, serial);
        if (_linked.ContainsKey(phoneId))
            RenewLink(phoneId);
        if (!OpenFrame(s))
            return;
        SpawnMeasured(s);
        Changed_();
    });

    /// <summary>KiteOS focus (Wayfire focus-view): the frame comes to the front.</summary>
    void Focus(string phoneId, string package)
    {
        if (_sessions.TryGetValue((phoneId, package), out var s) && s.Frame is { } f)
        {
            try { f.Activate(); } catch (Exception e) { AgentLog.Write("activate: " + e.Message); }
        }
    }

    // ------------------------------------------------------------------ the frame
    /// <summary>Sizes the window as KiteOS does (new_display, window_points) for the screen the frame opens on, and
    /// opens the frame. False when it could not be opened (the session is gone then).</summary>
    bool OpenFrame(Session s)
    {
        var isScreen = s.Package == Streaming.Screen;
        var follow = !isScreen && !SettingsStore.KeptPhoneSize(Places.FitFile).Contains(s.Package);
        (int Width, int Height, double Scale) screen;
        try
        {
            screen = _frames.Screen();
        }
        catch (Exception e)
        {
            AgentLog.Write("screen: " + e.Message);
            screen = (0, 0, 1.0);
        }
        var scale = screen.Scale > 0 ? screen.Scale : 1.0;
        s.Quality ??= KitePhone.Stream.ServerArgs.QualityFor(scale, _settings.Quality);
        double? room = screen.Height > 0 ? screen.Height / scale : null;
        var (size, window) = Streaming.NewDisplay(Reg.Get(s.PhoneId)?.Screen, scale, room, follow,
            Streaming.TitleRoomWindows);
        s.DisplayArg = size;
        s.WindowArg = window;
        var (w, h) = window ?? Streaming.Pixels(size);
        s.ClientWidth = w;
        s.ClientHeight = h;
        var icon = isScreen ? "" : Places.IconFile(s.PhoneId, s.Package);
        if (icon.Length > 0 && File.Exists(icon))
        {
            try { _links.IcoFor(s.PhoneId, s.Package, icon); } catch (Exception e) { AgentLog.Write("ico: " + e.Message); }
        }
        else
            icon = "";
        var exe = Environment.ProcessPath ?? "KitePhone.exe";
        var relaunch = $"\"{exe}\" " + (isScreen ? $"screen {s.PhoneId}" : $"launch {s.PhoneId} {s.Package}");
        var appId = isScreen ? Paths.ScreenAppId(s.PhoneId) : Paths.AppIdFor(s.PhoneId, s.Package);
        IAppFrame frame;
        try
        {
            frame = _frames.Open(new AppFrameRequest(appId, s.Label, icon, w, h, !isScreen, !follow, relaunch,
                Rt.OwnPicture ? s.Quality.Value : 0, SplashLook.FrameRate(PowerMode), AtSide: !isScreen));
        }
        catch (Exception e)
        {
            _sessions.Remove((s.PhoneId, s.Package));
            ReleaseAwake(s.PhoneId);
            Say("error", $"The app could not be opened: {e.Message}", true);
            Changed_();
            return false;
        }
        s.Frame = frame;
        frame.ClosedByUser += () =>
        {
            // the person closed it (×, Alt+F4, the taskbar): scrcpy ends, the session with it
            s.FrameGone = true;
            s.Frame = null;
            EndSession(s);
        };
        frame.QualityChosen += q => ChooseQuality(s, q);
        frame.BackPressed += () => BackCheckSoon(s);
        frame.FitPressed += () =>
        {
            try
            {
                ToggleFit(s.PhoneId, s.Package);
            }
            catch (PhoneError e)
            {
                Say("error", e.Message);
            }
        };
        return true;
    }

    /// <summary>KiteOS session_line QUALITY: a step chosen in the window's quality menu; it reopens at it, as the
    /// fit switch does.</summary>
    void ChooseQuality(Session s, int quality)
    {
        if (!KitePhone.Stream.ServerArgs.IsQualityStep(quality) || quality == s.Quality || s.Closing ||
            _sessions.GetValueOrDefault((s.PhoneId, s.Package)) != s)
            return;
        AgentLog.Write($"{s.Package}: picture quality {quality} %");
        s.Quality = quality;
        s.Reopen = true;
        EndSession(s);
    }

    /// <summary>KiteOS back_check_soon: Back at the app's first screen must not leave the window empty (owner,
    /// 2026-12-15). Looked at once, BackCheck s after the last Back (Android's closing animation first); nothing runs
    /// otherwise. Our own picture only: scrcpy.exe's window (KITE_PHONE_SCRCPY=1) has no control channel to start the
    /// app again on its display.</summary>
    void BackCheckSoon(Session s)
    {
        if (s.Package == Streaming.Screen || s.Closing || !Rt.OwnPicture)
            return;
        if (s.BackTimer != 0)
            Rt.Cancel(s.BackTimer);
        s.BackTimer = Later(Streaming.BackCheck, () =>
        {
            s.BackTimer = 0;
            CheckAfterBack(s);
            return false;
        });
    }

    /// <summary>KiteOS check_after_back: one adb call; the app gone from its display, it is started again there
    /// (START_APP without "+": never stopped first), so the window never stays empty. When it cannot be told (no
    /// display known yet, adb failed), nothing is done.</summary>
    void CheckAfterBack(Session s)
    {
        if (s.BackChecking || s.Closing || s.Proc is not KitePhone.Stream.IPhoneStream stream || s.DisplayId is not { } display ||
            _sessions.GetValueOrDefault((s.PhoneId, s.Package)) != s || SerialOf(s.PhoneId) is not { } serial)
            return;
        s.BackChecking = true;
        var package = s.Package;
        Rt.Background(() =>
        {
            var r = Adb.Shell(serial, 10, Streaming.AppShownCommand);
            var gone = r.Ok && r.Out.Contains("Display #", StringComparison.Ordinal) &&
                       !Streaming.AppShown(r.Out, display, package);
            Rt.Post(() =>
            {
                s.BackChecking = false;
                if (!gone || s.Closing || !ReferenceEquals(s.Proc, stream) || _sessions.GetValueOrDefault((s.PhoneId, s.Package)) != s)
                    return;
                AgentLog.Write($"{package}: it left its display after Back: started again");
                stream.Send(KitePhone.Stream.ControlMessage.Start(package));
            });
        });
    }

    void CloseFrame(Session s)
    {
        var f = s.Frame;
        s.Frame = null;
        Rt.Cancel(s.LookTimer);
        if (s.BackTimer != 0)
        {
            Rt.Cancel(s.BackTimer);
            s.BackTimer = 0;
        }
        if (f is null || s.FrameGone)
            return;
        try
        {
            f.Close();
        }
        catch (Exception e)
        {
            AgentLog.Write("frame: " + e.Message);
        }
    }

    /// <summary>KiteOS look_for_window: has scrcpy's window opened? It is taken into the frame then.</summary>
    void LookForWindow(Session s, IChildProcess proc)
    {
        var since = Rt.Now;
        var slow = false;
        bool Tick()
        {
            if (s.Proc != proc || s.Frame is null || _sessions.GetValueOrDefault((s.PhoneId, s.Package)) != s)
                return false;
            var hwnd = Rt.FindWindow(proc.Id);
            if (hwnd != IntPtr.Zero)
            {
                s.Window = hwnd;
                try { s.Frame.Adopt(hwnd); } catch (Exception e) { AgentLog.Write("adopt: " + e.Message); }
                return false;
            }
            var waited = Rt.Now - since;
            if (waited > WindowLookSlowMax)
                return false;
            if (!slow && waited > WindowLookMax)
            {
                // slower now: scrcpy is still waiting for its first frame
                slow = true;
                s.LookTimer = Later(1.0, Tick);
                return false;
            }
            return true;
        }
        s.LookTimer = Later(WindowLook, Tick);
    }

    // ------------------------------------------------------------------ scrcpy
    /// <summary>KiteOS spawn_measured: over Wi-Fi the link is measured just before the stream starts; a cable at once.</summary>
    void SpawnMeasured(Session s)
    {
        if (_live.GetValueOrDefault(s.PhoneId) is not { Wifi: true })
        {
            Spawn(s);
            return;
        }
        Rt.Background(() =>
        {
            Rt.Sleep(MeasureAfter);       // the companion's low-latency Wi-Fi takes a moment
            MeasureLink(s.PhoneId);
            Rt.Post(() =>
            {
                if (_sessions.GetValueOrDefault((s.PhoneId, s.Package)) == s)
                    Spawn(s);
            });
        });
    }

    // KiteOS spawn
    void Spawn(Session s)
    {
        if (s.Closing)
        {
            Finish(s, ok: true);       // closed before it started
            return;
        }
        s.Codec ??= Reg.Get(s.PhoneId)?.Codec is { Length: > 0 } c ? c : "h264";
        var st = StreamSettings(s.PhoneId);
        var mode = PowerMode;
        // managed sleep runs the phone's panel; a window's own "screen off" would put it back on when it closes
        var screenOff = _settings.ScreenOff && !Managed(s.PhoneId);
        List<string> argv = s.Package == Streaming.Screen
            ? Streaming.MirrorArgs(s.Serial, s.Label, mode, s.WindowArg, screenOff, st.Rate, s.Codec, st.BufferMs,
                st.Fps, s.EncoderOptions)
            : Streaming.ScrcpyArgs(s.Serial, s.Package, s.Label, mode, s.Audio, s.Restarted, s.DisplayArg, s.WindowArg,
                screenOff, st.Rate, s.Codec, st.BufferMs, st.Fps, st.AudioRate, st.AudioBufferMs, s.EncoderOptions);
        argv.AddRange(Streaming.HiddenWindowArgs(s.ClientWidth, s.ClientHeight, argv.Contains("--flex-display")));
        IChildProcess? me = null;
        var own = Rt.OwnPicture;
        try
        {
            if (own)
            {
                // our own client: the same choices, read back from scrcpy's arguments; H.265 only where Windows
                // has a decoder for it
                // the phone draws the window's quality of its pixels (1920 at most, and never beyond the phone's
                // own screen resolution); Windows scales the picture up
                var phone = Reg.Get(s.PhoneId)?.Screen is { Length: >= 2 } sc && sc[0] > 0 && sc[1] > 0 ? (sc[0], sc[1]) : ((int, int)?)null;
                var share = (s.Quality ?? KitePhone.Stream.ServerArgs.DefaultQuality) / 100.0;
                var request = KitePhone.Stream.ServerArgs.Shared(KitePhone.Stream.ServerArgs.FromScrcpyArgs(argv) with { PhoneScreen = phone }, share);
                if (request.Codec == "h265" && !Rt.HevcDecoder)
                    request = request with { Codec = "h264", CodecOptions = "" };
                me = Rt.SpawnStream(new KitePhone.Stream.StreamSpec(Adb.Path, Adb.Env, Tools.ScrcpyServer, request),
                    line => OnSessionLine(s, me, line),
                    code => OnSessionEnd(s, me, code));
            }
            else
            {
                me = Rt.Spawn(new ChildSpec(Tools.Scrcpy, argv, ScrcpyEnv()),
                    line => OnSessionLine(s, me, line),
                    code => OnSessionEnd(s, me, code));
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            _sessions.Remove((s.PhoneId, s.Package));
            CloseFrame(s);
            ReleaseAwake(s.PhoneId);
            Say("error", $"The app could not be opened: {e.Message}", true);
            Changed_();
            return;
        }
        s.Proc = me;
        s.Started = Rt.Now;
        s.Log = "";
        s.DisplayId = null;             // the new server says its display again
        s.Window = IntPtr.Zero;
        Rt.Cancel(s.LookTimer);
        if (own && me is KitePhone.Stream.IPhoneStream stream)
        {
            try { s.Frame?.Attach(stream); } catch (Exception e) { AgentLog.Write("attach: " + e.Message); }
            return;
        }
        LookForWindow(s, me);
    }

    internal (int W, int H)? PhoneDp(string phoneId) =>
        Reg.Get(phoneId)?.Screen is { } sc ? Streaming.PhoneScreenDp(sc) : null;

    /// <summary>KiteOS stream_settings: frame rate, bit rate and buffers for the connection as last measured.</summary>
    internal Streaming.StreamSettings StreamSettings(string phoneId)
    {
        var how = _live.GetValueOrDefault(phoneId) is { Wifi: true } ? "wifi" : "cable";
        var linkMbps = _status.GetValueOrDefault(phoneId)?.Phone?.WifiLink;
        var q = _quality.GetValueOrDefault(phoneId);
        if (how == "wifi" && (q is null || Rt.Now - q.Time > QualityFresh))
            Rt.Background(() => MeasureLink(phoneId));
        var mode = PowerMode;
        // the slower Wi-Fi leg: the phone's or this computer's own (owner, 2026-12-12)
        var host = how == "wifi" ? _hostLink.GetValueOrDefault(phoneId) : null;
        var (fps, rate, bufferMs) = Streaming.StreamProfile(mode, how, linkMbps, q, host, _settings.MaxFps);
        var (audioRate, audioBufferMs) = Streaming.AudioSettings(how, Streaming.SlowerLink(linkMbps, host), q, bufferMs, mode);
        return new Streaming.StreamSettings(fps, rate, bufferMs, audioRate, audioBufferMs);
    }

    /// <summary>KiteOS measure_link: six pings to the phone over Wi-Fi (about a second), kept with the last few
    /// minutes' for the video buffer, and this computer's own Wi-Fi link, which the pings cross.</summary>
    void MeasureLink(string phoneId)
    {
        var host = Host(Reg.Get(phoneId)?.Address ?? "");
        if (host.Length == 0)
            return;
        var own = Rt.ReadHostWifi(host);
        Rt.Post(() => _hostLink[phoneId] = own);
        if (Rt.MeasureLink(host) is { } q)
        {
            var now = Rt.Now;
            Rt.Post(() => KeepLinkMeasure(phoneId, q with { Time = now }));
        }
    }

    /// <summary>KiteOS keep_link_measure.</summary>
    void KeepLinkMeasure(string phoneId, LinkQuality q)
    {
        var history = _linkHistory.GetValueOrDefault(phoneId, []);
        history.RemoveAll(x => q.Time - x.Time > LinkQuality.Memory);
        history.Add(q);
        _linkHistory[phoneId] = history;
        _quality[phoneId] = LinkQuality.Pooled(history, q.Time) ?? q;
    }

    /// <summary>KiteOS measure_while_streaming: while a window streams over Wi-Fi the link is measured again once it is
    /// QualityFresh s old (six pings a minute: the radio is busy with the stream anyway), so the next window's buffer
    /// follows what the link did lately. An open window keeps its own. Driven by the frame-rate lines, no timer.</summary>
    void MeasureWhileStreaming(string phoneId)
    {
        if (_measuring.Contains(phoneId) || _live.GetValueOrDefault(phoneId) is not { Wifi: true } ||
            (_quality.GetValueOrDefault(phoneId) is { } q && Rt.Now - q.Time <= QualityFresh))
            return;
        _measuring.Add(phoneId);
        Rt.Background(() =>
        {
            try
            {
                MeasureLink(phoneId);
            }
            finally
            {
                Rt.Post(() => _measuring.Remove(phoneId));
            }
        });
    }

    void OnSessionLine(Session s, IChildProcess? proc, string line)
    {
        if (s.Proc != proc)
            return;
        if (Streaming.FpsOf(line) is { } fps)
        {
            s.Fps = fps;                  // not kept in the log: it would push errors out
            s.FpsAt = Rt.Now;
            MeasureWhileStreaming(s.PhoneId);
            return;
        }
        if (Streaming.NewDisplayId(line) is { } id)
            s.DisplayId = id;
        s.Log += line + "\n";
        if (s.Log.Length > 8192)
            s.Log = s.Log[^8192..];
    }

    // KiteOS on_session_end
    void OnSessionEnd(Session s, IChildProcess? proc, int code)
    {
        if (s.Proc != proc)
            return;
        var ok = code == 0;
        Rt.Cancel(s.LookTimer);
        var quick = Rt.Now - s.Started < Streaming.QuickFail;
        var serial = SerialOf(s.PhoneId);
        if (!ok && !s.Closing && quick && s.EncoderOptions && serial is not null)
        {
            // the phone's encoder may refuse ENCODER_OPTIONS: once without them, before anything else is given up
            s.EncoderOptions = false;
            s.Serial = serial;
            Spawn(s);
            return;
        }
        if (!ok && !s.Closing && quick && !s.Restarted && serial is not null)
        {
            s.Restarted = true;
            s.Serial = serial;
            if (s.Codec == "h265")
            {
                // the phone's H.265 did not work: H.264 now, and from now on
                s.Codec = "h264";
                Reg.SetCodec(s.PhoneId, "h264");
            }
            Spawn(s);
            return;
        }
        s.Proc = null;
        Finish(s, ok);
    }

    /// <summary>The session is over (scrcpy ended, or it was closed before scrcpy started).</summary>
    void Finish(Session s, bool ok)
    {
        var key = (s.PhoneId, s.Package);
        CloseFrame(s);
        if (_sessions.GetValueOrDefault(key) == s)
        {
            _sessions.Remove(key);
            ReleaseAwake(s.PhoneId);
            // closed here: closed on the phone too, not left in its recent apps
            var serial = SerialOf(s.PhoneId);
            if (serial is not null && s.Package == Streaming.Screen)
            {
                Rt.Background(() => Adb.Shell(serial, 15, Companion.MirrorArgs(false)));
                ScreenSay(s.PhoneId, Companion.ScreenDark);       // locked and dark again
            }
            else if (serial is not null && !s.Reopen && s.Started > 0)
            {
                var handedOver = s.OnPhone is not null;
                Rt.Background(() => CloseOnPhone(serial, s.Package, handedOver));
                if (handedOver)
                    ScreenSay(s.PhoneId, Companion.ScreenDark);   // it was lit for the protected video
            }
            if (!_sessions.Keys.Any(k => k.Item1 == s.PhoneId && k.Item2 != Streaming.Screen))
                UnwatchDrops(s.PhoneId);
            if (s.OnPhone is not null)
                Say("info", $"{s.Label} is closed.");
            if (!_sessions.Keys.Any(k => k.Item1 == s.PhoneId) && _linked.ContainsKey(s.PhoneId))
                RenewLink(s.PhoneId);       // the last window went: the phone's Wi-Fi may save power
        }
        if (!ok && !s.Closing)
            Say("error", $"{s.Label}: {Streaming.FailureReason(s.Log)}", notify: true);
        if (s.Reopen && !_sessions.ContainsKey(key) && SerialOf(s.PhoneId) is { } again)
            StartSession(s.PhoneId, s.Package, again, s.Quality);
        Touch();
        Changed_();
    }

    /// <summary>KiteOS stream_fps: the frame rate shown by the phone's busiest window now, or null.</summary>
    int? StreamFps(string phoneId)
    {
        var now = Rt.Now;
        var rates = _sessions.Values.Where(s => s.PhoneId == phoneId && s.Fps is not null && now - s.FpsAt < FpsFresh)
            .Select(s => s.Fps!.Value).ToList();
        return rates.Count > 0 ? rates.Max() : null;
    }

    // ------------------------------------------------------------------ protected videos (DRM)
    /// <summary>KiteOS watch_drops: while any app window of the phone is open, the phone's log (InputDispatcher's
    /// warnings only) says when Android drops our input to a protected window. An idle logcat; no polling.</summary>
    void WatchDrops(string phoneId, string serial)
    {
        if (_dropWatch.ContainsKey(phoneId))
            return;
        Kept? entry = null;
        try
        {
            var proc = Rt.Spawn(new ChildSpec(Adb.Path,
                    ["-s", serial, "logcat", "-T", "1", "-v", "brief", "InputDispatcher:W", "*:S"], Adb.Env) { MergeErrors = false },
                line =>
                {
                    if (entry is null || _dropWatch.GetValueOrDefault(phoneId) != entry)
                        return;
                    entry.Lines++;
                    // (-T 1 starts with the newest line already in the log: an old one)
                    if (entry.Lines > 1 && Streaming.DroppedPackage(line) is { } pkg)
                        ToPhone(phoneId, pkg);
                },
                _ =>
                {
                    if (entry is not null && _dropWatch.GetValueOrDefault(phoneId) == entry)
                        _dropWatch.Remove(phoneId);
                });
            entry = new Kept(proc, serial, Rt.Now);
            _dropWatch[phoneId] = entry;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            AgentLog.Write("logcat: " + e.Message);
        }
    }

    void UnwatchDrops(string phoneId)
    {
        if (_dropWatch.Remove(phoneId, out var entry))
            entry.Stop();
    }

    /// <summary>KiteOS to_phone: the app shows a protected video and Android drops our input; it goes to the phone's
    /// own screen (lit, to be unlocked there), and back here when it is no longer protected.</summary>
    void ToPhone(string phoneId, string package)
    {
        var serial = SerialOf(phoneId);
        if (!_sessions.TryGetValue((phoneId, package), out var s) || s.OnPhone is not null || s.Handing || serial is null)
            return;
        s.Handing = true;
        Rt.Background(() =>
        {
            var r = Adb.Shell(serial, 15, "dumpsys input");
            var wins = Streaming.AppWindows(r.Ok ? r.Out : "", package).Where(w => w.Display != 0).ToList();
            if (wins.Count == 0)
            {
                Rt.Post(() => s.Handing = false);
                return;
            }
            var (task, display) = (wins[0].Task, wins[0].Display);
            Adb.Shell(serial, 10, Companion.MirrorArgs(true));
            Adb.Shell(serial, 15, $"input keyevent KEYCODE_WAKEUP; am display move-stack {task} 0");
            Rt.Post(() =>
            {
                ScreenSay(s.PhoneId, Companion.ScreenLight);      // the owner must see it there
                OnPhoneNow(s, task, display);
            });
        });
    }

    void OnPhoneNow(Session s, int task, int display)
    {
        s.Handing = false;
        s.OnPhone = new OnPhone(task, display, Rt.Now);
        Say("info", $"{s.Label} is showing a protected video, which cannot be shown here: unlock your " +
                    "phone and carry on there. It comes back here when the next video can be.", notify: true);
        Later(OnPhoneCheck, () => CheckOnPhone(s));
    }

    /// <summary>KiteOS check_on_phone: back to its window here once it is no longer protected; after ON_PHONE_MAX s
    /// it is left on the phone.</summary>
    bool CheckOnPhone(Session s)
    {
        if (s.OnPhone is not { } on || _sessions.GetValueOrDefault((s.PhoneId, s.Package)) != s)
            return false;
        var serial = SerialOf(s.PhoneId);
        if (serial is null)
            return false;
        if (Rt.Now - on.Since > OnPhoneMax)
        {
            s.OnPhone = null;
            return false;
        }
        if (s.Handing)
            return true;
        s.Handing = true;
        Rt.Background(() =>
        {
            var r = Adb.Shell(serial, 15, "dumpsys input");
            var wins = Streaming.AppWindows(r.Ok ? r.Out : "", s.Package);
            if (!r.Ok || wins.Any(w => w.Sensitive) || s.OnPhone is null)
            {
                Rt.Post(() => s.Handing = false);
                return;
            }
            Adb.Shell(serial, 15, $"am display move-stack {on.Task} {on.Display}");
            Adb.Shell(serial, 10, Companion.MirrorArgs(false));
            Rt.Post(() =>
            {
                ScreenSay(s.PhoneId, Companion.ScreenDark);       // locked and dark again
                BackHere(s);
            });
        });
        return true;
    }

    void BackHere(Session s)
    {
        s.Handing = false;
        s.OnPhone = null;
        Say("info", $"{s.Label} is back here.");
        Focus(s.PhoneId, s.Package);
    }

    // ------------------------------------------------------------------ the phone's sound
    /// <summary>KiteOS sound_on: the phone's sound here for as long as the phone is connected (one sound-only
    /// scrcpy); nothing with the setting off or when it runs already.</summary>
    void SoundOn(string phoneId, string serial)
    {
        CancelIn(_soundRetry, phoneId);
        if (!_settings.Sound || _sound.ContainsKey(phoneId) || _stopped)
            return;
        var st = StreamSettings(phoneId);
        Kept? entry = null;
        try
        {
            var proc = Rt.Spawn(new ChildSpec(Tools.Scrcpy, Streaming.SoundArgs(serial, st.AudioRate, st.AudioBufferMs), ScrcpyEnv())
                { ReadOutput = false }, null, _ => OnSoundEnd(phoneId, entry));
            entry = new Kept(proc, serial, Rt.Now);
            _sound[phoneId] = entry;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            Say("error", $"The phone's sound could not be played here: {e.Message}");
        }
    }

    void SoundOff(string phoneId)
    {
        CancelIn(_soundRetry, phoneId);
        if (_sound.Remove(phoneId, out var entry))
            entry.Stop();
    }

    void OnSoundEnd(string phoneId, Kept? entry)
    {
        if (entry is null || _sound.GetValueOrDefault(phoneId) != entry || entry.Stopping)
            return;
        _sound.Remove(phoneId);
        // ended by itself while the phone is still connected: again at once; when it ended at once (Android lets
        // sound be captured only from an unlocked phone), again in SOUND_RETRY s
        var serial = SerialOf(phoneId);
        if (serial is null)
            return;
        if (Rt.Now - entry.Started >= Streaming.QuickFail)
            SoundOn(phoneId, serial);
        else if (!_soundRetry.ContainsKey(phoneId))
            _soundRetry[phoneId] = Later(SoundRetry, () =>
            {
                _soundRetry.Remove(phoneId);
                if (SerialOf(phoneId) is { } now)
                    SoundOn(phoneId, now);
                return false;
            });
    }
}
