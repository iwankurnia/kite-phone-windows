// Phones coming and going (KiteOS agent.py: ensure_tracking, on_devices, identified, check_auto_connect,
// auto_connect_worker, the away look, the companion's link word, keep-awake, pairing, app lists, several phones,
// the phone link switch and the idle rule).
using KitePhone.Core;

namespace KitePhone.Agent;

public sealed partial class PhoneAgent
{
    /// <summary>KITE_PHONE_NO_COMPANION_INSTALL=1: an older companion on the phone is left as it is (a shared test
    /// phone); the features that need 1.0.28 then stay off, as on a phone that refused the install.</summary>
    readonly bool _noCompanionInstall = Environment.GetEnvironmentVariable("KITE_PHONE_NO_COMPANION_INSTALL") == "1";
    bool _stopped;
    bool _dormant;
    internal bool Dormant => _dormant;
    /// <summary>adb's server may be running because of us (killed when idle or at exit).</summary>
    bool _serverUsed;

    /// <summary>A timer that does nothing once the agent has stopped.</summary>
    long Later(double seconds, Func<bool> tick) => Rt.After(seconds, () => !_stopped && tick());

    void Once(double seconds, Action action) => Later(seconds, () =>
    {
        action();
        return false;
    });

    void Cancel(ref long id)
    {
        if (id != 0)
            Rt.Cancel(id);
        id = 0;
    }

    void CancelIn<TKey>(Dictionary<TKey, long> timers, TKey key) where TKey : notnull
    {
        if (timers.Remove(key, out var id))
            Rt.Cancel(id);
    }

    static string Host(string address) => address.Contains(':') ? address[..address.LastIndexOf(':')] : address;

    // ------------------------------------------------------------------ pairing (KiteOS m_StartPairing ...)
    public Task<string> StartPairingAsync()
    {
        try
        {
            Touch();
            NeedTools();
            WantLink();        // pairing or connecting by hand: the link is wanted
            if (_pairing is { Status: "waiting" or "pairing" or "connecting" })
                return Task.FromResult(_pairing.Payload);
            string name = Pairing.MakeName(), pw = Pairing.MakePassword();
            var run = new PairingRun(name, Pairing.QrPayload(name, pw), "waiting");
            _pairing = run;
            EnsureTracking();
            Rt.Background(() => PairWorker(name, pw, run));
            Changed_();
            return Task.FromResult(run.Payload);
        }
        catch (PhoneError e)
        {
            return Task.FromException<string>(e);
        }
    }

    public void CancelPairing()
    {
        Touch();
        if (_pairing is null)
            return;
        _pairing.Cancel.Cancel();
        _pairing = null;
        Changed_();
    }

    public Task PairWithCodeAsync(string address, string code) => Sync(() =>
    {
        Touch();
        NeedTools();
        WantLink();
        address = (address ?? "").Trim();
        code = (code ?? "").Trim();
        if (!AdbText.ValidAddress(address))
            throw new PhoneError("BadAddress", "Type the address as the phone shows it, like 192.168.1.20:37123.");
        if (!(Text.IsDigits(code) && code.Length == 6))
            throw new PhoneError("BadCode", "The pairing code is the six digits the phone shows.");
        var run = new PairingRun("", "", "pairing");
        _pairing = run;
        EnsureTracking();
        Rt.Background(() => CodeWorker(address, code, run));
        Changed_();
    });

    public Task ConnectAddressAsync(string address)
    {
        try
        {
            Touch();
            NeedTools();
            WantLink();
            address = (address ?? "").Trim();
            if (!AdbText.ValidAddress(address))
                throw new PhoneError("BadAddress", "Type the address as the phone shows it, like 192.168.1.20:37123.");
            EnsureTracking();
        }
        catch (PhoneError e)
        {
            return Task.FromException(e);
        }
        return Work(() =>
        {
            var ok = Adb.Connect(address);
            Rt.Post(() => Say(ok ? "info" : "error",
                ok ? "Connected." : $"Could not reach the phone at {address}. Is Wireless debugging on?"));
        });
    }

    void PairFail(PairingRun run, string text)
    {
        if (_pairing != run)
            return;
        run.Status = "failed";
        run.Error = text;
        Changed_();
        Once(30, ClearPairing);
    }

    void PairStatus(PairingRun run, string status, string? guid = null)
    {
        if (_pairing != run)
            return;
        run.Status = status;
        if (guid is not null)
            run.Guid = guid;
        Changed_();
    }

    void ClearPairing()
    {
        if (_pairing is { Status: "done" or "failed" })
        {
            _pairing = null;
            Changed_();
        }
    }

    // KiteOS pair_worker
    internal void PairWorker(string name, string pw, PairingRun run)
    {
        var ct = run.Cancel.Token;
        var deadline = Rt.Now + Pairing.Timeout;
        string? addr = null;
        while (!ct.IsCancellationRequested && Rt.Now < deadline)
        {
            addr = Pairing.FindService(Adb.Mdns(), name);
            if (addr is not null)
                break;
            Rt.Wait(ct, 1);
        }
        if (ct.IsCancellationRequested)
            return;
        if (addr is null)
        {
            Rt.Post(() => PairFail(run, "The phone was not found. Both need to be on the same Wi-Fi network, " +
                                        "and the network must let devices see each other."));
            return;
        }
        Rt.Post(() => PairStatus(run, "pairing"));
        var guid = Adb.Pair(addr, pw);
        if (guid is null)
        {
            Rt.Post(() => PairFail(run, "The phone refused to pair. Try again with a new code."));
            return;
        }
        Rt.Post(() => PairStatus(run, "connecting", guid != "paired" ? guid : ""));
        ConnectAfterPair(guid, Host(addr), run);
    }

    // KiteOS code_worker
    void CodeWorker(string address, string code, PairingRun run)
    {
        var guid = Adb.Pair(address, code);
        if (run.Cancel.IsCancellationRequested)
            return;
        if (guid is null)
        {
            Rt.Post(() => PairFail(run, "The phone refused the code. Codes change each time: use the one showing now."));
            return;
        }
        Rt.Post(() => PairStatus(run, "connecting", guid != "paired" ? guid : ""));
        ConnectAfterPair(guid, Host(address), run);
    }

    /// <summary>KiteOS connect_after_pair: after pairing the phone offers a connection under the same name (adb
    /// usually connects by itself; this makes sure).</summary>
    void ConnectAfterPair(string guid, string host, PairingRun run)
    {
        var ct = run.Cancel.Token;
        var deadline = Rt.Now + 30;
        while (!ct.IsCancellationRequested && Rt.Now < deadline)
        {
            var devices = _devices;
            foreach (var (inst, addr) in Pairing.ConnectServices(Adb.Mdns()))
            {
                if ((guid != "paired" && inst.StartsWith(guid, StringComparison.Ordinal)) || Host(addr) == host)
                {
                    if (devices.Any(d => d.State == "device" &&
                                         (d.Serial == addr || d.Serial == inst || d.Serial.StartsWith(inst, StringComparison.Ordinal))))
                        return;
                    if (Adb.Connect(addr))
                        return;
                }
            }
            Rt.Wait(ct, 1);
        }
        if (!ct.IsCancellationRequested)
            Rt.Post(() => PairFail(run, "Paired, but the phone did not connect. On the phone: Wireless debugging " +
                                        "> IP address & Port, then Connect by address here."));
    }

    // ------------------------------------------------------------------ Forget, Disconnect, Wi-Fi
    public void Forget(string phoneId)
    {
        Touch();
        NeedPhone(phoneId);
        foreach (var s in _sessions.Values.Where(s => s.PhoneId == phoneId).ToList())
            EndSession(s);
        var serial = SerialOf(phoneId);
        Unlink(phoneId, serial);
        if (serial is not null && AdbText.IsWifi(serial))
            Rt.Background(() => Adb.Disconnect(serial));
        var wasActive = phoneId == ActivePhone();
        var gone = new HashSet<string>(Reg.Get(phoneId)?.Serials ?? []);
        if (serial is not null)
            gone.Add(serial);
        LetGoQuietly(phoneId);
        Reg.Forget(phoneId);
        try { _links.RemoveLaunchers(phoneId); } catch (Exception e) { AgentLog.Write("links: " + e.Message); }
        _shown.Remove(phoneId);
        _live.Remove(phoneId);
        _unknown.Clear();
        if (wasActive)
        {
            SaveSettings(_settings with { Active = "" });   // the next one, if any
            // (not the forgotten phone again, still in adb's list a moment)
            OnDevices(_devices.Where(d => !gone.Contains(d.Serial)).ToList());
            _awayLooked = false;
            WatchAway();
        }
        if (Reg.Count == 0)
            SetAutostart(false);
        Changed_();
        Say("info", "Forgotten. To take this computer's access away on the phone too: Developer " +
                    "options > Wireless debugging > Paired devices, and Revoke USB debugging authorisations.");
    }

    /// <summary>Close the phone's windows and drop a Wi-Fi connection (a cable stays connected while it is plugged in).</summary>
    public void Disconnect(string phoneId)
    {
        Touch();
        NeedPhone(phoneId);
        foreach (var s in _sessions.Values.Where(s => s.PhoneId == phoneId).ToList())
            EndSession(s);
        Unlink(phoneId, SerialOf(phoneId));
        if (_live.GetValueOrDefault(phoneId) is { Wifi: true } live)
            Rt.Background(() => Adb.Disconnect(live.Serial));
    }

    /// <summary>KiteOS m_SwitchToWifi: connected by cable, carry on over Wi-Fi without pairing again.</summary>
    public Task SwitchToWifiAsync(string phoneId)
    {
        string serial;
        try
        {
            Touch();
            NeedPhone(phoneId);
            var live = _live.GetValueOrDefault(phoneId);
            if (live is null || live.Wifi || live.State != "device")
                throw new PhoneError("NotCable", "Switching to Wi-Fi works while the phone is connected by cable.");
            serial = live.Serial;
        }
        catch (PhoneError e)
        {
            return Task.FromException(e);
        }
        return Work(() =>
        {
            var r = Adb.Shell(serial, 10, "ip -f inet addr show wlan0");
            var ip = r.Ok ? Streaming.ParseWlanIp(r.Out) : null;
            if (ip is null)
            {
                Rt.Post(() => Say("error", "The phone is not on Wi-Fi. Connect it to the same Wi-Fi as this computer first."));
                return;
            }
            Adb.Run(["tcpip", WifiPort.ToString(System.Globalization.CultureInfo.InvariantCulture)], serial, 15);
            var address = $"{ip}:{WifiPort}";
            for (var i = 0; i < 5; i++)
            {
                Rt.Sleep(1.5);             // adb on the phone restarts to listen on Wi-Fi
                if (Adb.Connect(address))
                {
                    Rt.Post(() => SwitchedToWifi(phoneId, address));
                    return;
                }
            }
            Rt.Post(() => Say("error", $"The phone did not answer on Wi-Fi at {address}. Check that it is on " +
                                       "the same Wi-Fi as this computer."));
        });
    }

    void SwitchedToWifi(string phoneId, string address)
    {
        Reg.SetAddress(phoneId, address);
        SaveSettings(_settings with { PreferCable = false });
        Say("info", "Now connected by Wi-Fi: you can unplug the cable.");
        Changed_();
    }

    // ------------------------------------------------------------------ Start's phone apps
    /// <summary>KiteOS update_launchers: Start lists a phone's apps only while the phone is connected.</summary>
    void UpdateLaunchers()
    {
        foreach (var pid in Reg.Ids)
        {
            if (SerialOf(pid) is not null)
            {
                if (!_shown.GetValueOrDefault(pid))
                    ShowLaunchers(pid);
            }
            else if (_shown.GetValueOrDefault(pid, true))
                HideLaunchers(pid);
        }
    }

    void ShowLaunchers(string pid)
    {
        var apps = AppEntries(pid);
        if (apps.Count > 0)
        {
            try
            {
                _links.SetLaunchers(pid, NameOf(pid), apps);
            }
            catch (Exception e)
            {
                AgentLog.Write("launchers: " + e.Message);
                return;
            }
        }
        _shown[pid] = true;
    }

    void HideLaunchers(string pid)
    {
        try
        {
            _links.RemoveLaunchers(pid);
        }
        catch (Exception e)
        {
            AgentLog.Write("launchers: " + e.Message);
        }
        _shown[pid] = false;
    }

    // ------------------------------------------------------------------ keeping it awake
    /// <summary>KiteOS wake: the phone may be asleep (Android switches every display off then).</summary>
    void Wake(string serial) => Rt.Background(() => Adb.Shell(serial, 10, "input", "keyevent", "KEYCODE_WAKEUP"));

    /// <summary>KiteOS check_unlocked: after a restart Android runs no ordinary app until unlocked once.</summary>
    void CheckUnlocked(string phoneId, string serial)
    {
        var name = NameOf(phoneId, "the phone");
        Rt.Background(() =>
        {
            var r = Adb.Shell(serial, 10, Streaming.UserStateCommand);
            if (r.Ok && r.Out.Trim() == "RUNNING_LOCKED")
                Rt.Post(() => Say("error", $"Unlock {name} once: after a restart its apps cannot open until " +
                                           "it has been unlocked.", true));
        });
    }

    /// <summary>KiteOS away_phones: the phone in use, when it was connected over Wi-Fi and is not now.</summary>
    List<string> AwayPhones()
    {
        var active = ActivePhone();
        return Reg.Phones.Where(kv => kv.Key == active && SerialOf(kv.Key) is null &&
                                      kv.Value.Serials.Any(s => s.Contains("." + Pairing.ConnectType, StringComparison.Ordinal) || s.Contains(':')))
            .Select(kv => kv.Key).ToList();
    }

    void WatchAway()
    {
        if (AwayPhones().Count > 0 && Installed && LinkOn)
        {
            if (_awayId == 0)
            {
                var secs = PowerMode == "saving" ? AwayCheckSaving : AwayCheck;
                if (!_awayLooked)
                    secs = AwayFirst;          // just gone (or the agent just started): look soon
                _awayLooked = true;
                _awayId = Later(secs, () =>
                {
                    _awayId = 0;
                    Rt.Background(() => AwayWorker());
                    return false;
                });
            }
        }
        else
        {
            _awayLooked = false;
            Cancel(ref _awayId);
        }
    }

    /// <summary>KiteOS away_worker: reach a paired phone that is away, by its announced name, else its last address.</summary>
    void AwayWorker(string? only = null)
    {
        var live = _live;
        var phones = Reg.Phones;
        var connected = phones.Keys.Where(pid => live.TryGetValue(pid, out var l) && l.State == "device").ToHashSet();
        var found = new HashSet<string>();
        foreach (var (pid, name) in Pairing.AwayTargets(Adb.Mdns(), phones, connected))
        {
            if (only is null || only == pid)
            {
                found.Add(pid);
                _serverUsed = true;
                Adb.Connect(name);
            }
        }
        var active = ActivePhone();
        foreach (var (pid, rec) in phones)
        {
            if (pid != active || connected.Contains(pid) ||
                !rec.Serials.Any(s => s.Contains("." + Pairing.ConnectType, StringComparison.Ordinal) || s.Contains(':')))
                continue;
            if ((only is null || only == pid) && !found.Contains(pid) && rec.Address.Length > 0)
                Adb.Connect(rec.Address);
        }
        Rt.Post(WatchAway);
    }

    /// <summary>The Phone app's Reconnect: try now; say so if the phone cannot be reached.</summary>
    public void RestartConnection()
    {
        Touch();
        StopTracking();
        if (_remoteServer)
        {
            EnsureTracking();          // not ours to stop: look again only
            return;
        }
        Say("info", "Restarting the connection to the phone…");
        Rt.Background(() =>
        {
            Adb.KillServer();
            Rt.Post(() =>
            {
                _live = [];
                Changed_();
                EnsureTracking();      // starts adb's server again
            });
        });
    }

    public void Reconnect(string phoneId)
    {
        Touch();
        NeedPhone(phoneId);
        if (SerialOf(phoneId) is not null)
            return;
        EnsureTracking();
        Rt.Background(() =>
        {
            AwayWorker(phoneId);
            Rt.Sleep(2);               // adb lists a new connection a moment later
            Rt.Post(() =>
            {
                if (SerialOf(phoneId) is null)
                    Say("error", $"{NameOf(phoneId, "The phone")} could not be reached. Check that Wireless debugging is " +
                                 "on and that it is on the same Wi-Fi, or plug it in.");
            });
        });
    }

    /// <summary>KiteOS check_auto_connect: once per connection; a phone that went away is let go.</summary>
    void CheckAutoConnect()
    {
        foreach (var pid in _autoChecked.Keys.ToList())
        {
            if (SerialOf(pid) is not null)
                continue;
            _autoChecked.Remove(pid);
            _awakeConnected.Remove(pid);
            CancelIn(_linked, pid);
            if (!_sessions.Keys.Any(k => k.Item1 == pid))
                CancelIn(_keepers, pid);
            SoundOff(pid);              // the phone went: its sound with it
            UnwatchDrops(pid);
            ExtrasOff(pid);             // its notifications' stream, its clipboard
        }
        foreach (var pid in _live.Keys.ToList())
        {
            var serial = SerialOf(pid);
            if (serial is null || _autoChecked.GetValueOrDefault(pid) == serial)
                continue;
            _autoChecked[pid] = serial;
            // the connection moved (Wi-Fi to the cable or back): sound, notifications and clipboard move with it
            if (_sound.TryGetValue(pid, out var snd) && snd.Serial != serial)
                SoundOff(pid);
            ExtrasMoved(pid, serial);
            if (Reg.Apps(pid).Count == 0 && _refreshing.Add(pid))
                Rt.Background(() => AppsWorker(pid, serial));   // a phone taken into use for the first time: its apps
            Rt.Background(() => AutoConnectWorker(pid, serial));
            SoundOn(pid, serial);       // the phone's sound here for the whole connection
        }
    }

    // KiteOS auto_connect_worker
    void AutoConnectWorker(string phoneId, string serial)
    {
        var rec = Reg.Get(phoneId);
        if (rec is null)
            return;
        // its address for later (see AwayWorker): from the serial when it is one, else as announced now
        var address = AdbText.ValidAddress(serial) ? serial : Pairing.AddressOf(Adb.Mdns(), phoneId, rec);
        if (address is not null)
            Rt.Post(() => Reg.SetAddress(phoneId, address));
        // the companion as new as this KiteOS Phone needs: one read of its version; installed only when older
        if (EnsureCompanion(serial))
        {
            Adb.Shell(serial, 15, Companion.ListenerArgs(_settings.Notifications));
            Rt.Post(() => ExtrasOn(phoneId, serial));
        }
        // the companion's state: auto-connect, its lock, who switches USB debugging
        var state = Companion.ReadState(Adb.Read(serial, Companion.StateUri, 15));
        // USB debugging on, so plugging in moves the connection to the cable
        if (AdbText.IsWifi(serial) && !state.UsbOnDemand)
        {
            var r = Adb.Shell(serial, 10, "settings get global adb_enabled");
            if (r.Ok && r.Out.Trim() == "0")
                Adb.Shell(serial, 10, "settings put global adb_enabled 1");
        }
        // the wallpaper, once per connection, for the phone's picture in the Phone app (companion 1.0.26+)
        var jpeg = Adb.Read(serial, Companion.WallpaperUri, 20);
        if (Companion.GoodJpeg(jpeg))
        {
            try
            {
                var path = Places.WallpaperFile(phoneId);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path + ".tmp", jpeg!);
                File.Move(path + ".tmp", path, true);
                Rt.Post(Changed_);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                AgentLog.Write("wallpaper: " + e.Message);
            }
        }
        // the phone's own screen, once per phone (its windows take its shape)
        if (rec.Screen is null)
        {
            var r = Adb.Shell(serial, 10, "wm size; wm density");
            if (r.Ok && Streaming.ParsePhoneScreen(r.Out) is { } screen)
                Rt.Post(() => Reg.SetScreen(phoneId, screen));
        }
        // the best codec, once per phone (its hardware encoders)
        if (rec.Codec.Length == 0)
        {
            var codec = Streaming.BestCodec(Streaming.ParseEncoders(RunScrcpyEncoders(serial)));
            Rt.Post(() => Reg.SetCodec(phoneId, codec));
        }
        // the link's delay, jitter and loss for the first window (six pings)
        if (AdbText.IsWifi(serial))
            MeasureLink(phoneId);
        // the phone's Wi-Fi sending speed for the first app's bit rate (one read)
        Rt.Post(() =>
        {
            if (_reading.Add(phoneId))
                Rt.Background(() => StatusWorker(phoneId, serial, false));
            if (state.Lock)
            {
                Link(phoneId);          // the companion keeps it awake itself
                return;
            }
            if (state.AutoConnect)
                KeepConnectedAwake(phoneId);
            // not linked yet (setup on the phone not finished): ask again in a while
            RecheckLater(phoneId);
        });
    }

    void RecheckLater(string phoneId)
    {
        if (!_rechecks.Add(phoneId))
            return;
        Once(LinkRenew, () =>
        {
            _rechecks.Remove(phoneId);
            if (SerialOf(phoneId) is not null && !_linked.ContainsKey(phoneId))
            {
                _autoChecked.Remove(phoneId);
                CheckAutoConnect();
            }
        });
    }

    /// <summary>Tell the companion this computer is connected, and keep saying so.</summary>
    void Link(string phoneId)
    {
        if (_linked.ContainsKey(phoneId) || SerialOf(phoneId) is null)
            return;
        _linked[phoneId] = Later(LinkRenew, () => RenewLink(phoneId));
        RenewLink(phoneId);
        // managed sleep needs the companion's service (it holds the screen while the phone is dark)
        if (_companionOk.Contains(phoneId) && SerialOf(phoneId) is { } serial)
            ScreenOn(phoneId, serial);
    }

    /// <summary>Tell the companion this computer is going (its lock closes).</summary>
    void Unlink(string phoneId, string? serial)
    {
        if (!_linked.Remove(phoneId, out var id))
            return;
        Rt.Cancel(id);
        ScreenOff(phoneId);
        if (serial is not null)
            Adb.Shell(serial, 5, Companion.DisconnectedArgs());
    }

    bool RenewLink(string phoneId)
    {
        if (!_linked.ContainsKey(phoneId))
            return false;
        if (SerialOf(phoneId) is { } serial)
        {
            var streaming = _sessions.Keys.Any(k => k.Item1 == phoneId);
            var args = Companion.ConnectedArgs(LinkFor, _hostName, streaming, _settings.Vibrate, AdbText.IsWifi(serial),
                _dark.Contains(phoneId));
            Rt.Background(() => Adb.Shell(serial, 15, args));
        }
        return true;
    }

    void KeepConnectedAwake(string phoneId)
    {
        if (SerialOf(phoneId) is null)
            return;
        _awakeConnected.Add(phoneId);
        KeepAwake(phoneId);
    }

    /// <summary>KiteOS keep_awake: while a window of the phone is open, the companion's keep-awake screen keeps the
    /// phone from sleeping; renewed every AWAKE_RENEW s, it closes itself AWAKE_FOR s after the last renewal.</summary>
    void KeepAwake(string phoneId)
    {
        var serial = SerialOf(phoneId);
        if (serial is null || _keepers.ContainsKey(phoneId) || _linked.ContainsKey(phoneId))
            return;                  // linked: the companion's lock keeps it awake
        if (!_sessions.Keys.Any(k => k.Item1 == phoneId) && !_awakeConnected.Contains(phoneId))
            return;
        _keepers[phoneId] = Later(AwakeRenew, () =>
        {
            if (!_keepers.ContainsKey(phoneId))
                return false;
            if (SerialOf(phoneId) is { } now)       // away for now: it may come back in time
                AwakeCommand(now, "renew");
            return true;
        });
        AwakeCommand(serial, "start");
    }

    /// <summary>No window of the phone is open: the keep-awake screen closes, unless kept awake while connected.</summary>
    void ReleaseAwake(string phoneId)
    {
        if (_sessions.Keys.Any(k => k.Item1 == phoneId) || _awakeConnected.Contains(phoneId))
            return;
        if (!_keepers.Remove(phoneId, out var id))
            return;
        Rt.Cancel(id);
        if (SerialOf(phoneId) is { } serial)
            AwakeCommand(serial, "stop");
    }

    void AwakeCommand(string serial, string what) => Rt.Background(() => RunAwake(serial, what));

    void RunAwake(string serial, string what, double timeout = 15)
    {
        if (what == "start")
            EnsureCompanion(serial);   // without it the phone may sleep; nothing else breaks
        Adb.Shell(serial, timeout, Companion.AwakeArgs(what, AwakeFor)!);
    }

    // ------------------------------------------------------------------ tracking (KiteOS ensure_tracking ...)
    internal void EnsureTracking()
    {
        ArmIdle();
        if (_stopped || _tracker is not null || !Installed || !LinkOn)
            return;
        _dormant = false;
        _serverUsed = true;
        var parser = _trackParser = new TrackParser();
        IChildProcess? me = null;
        try
        {
            // `adb track-devices` starts adb's server itself when it is not running
            me = Rt.Spawn(new ChildSpec(Adb.Path, ["track-devices", "-l"], Adb.Env) { Raw = true },
                chunk =>
                {
                    if (_tracker != me || me is null)
                        return;
                    if (parser.Feed(chunk) is { } devices)
                        OnDevices(devices);
                },
                _ => OnTrackerEnd(me));
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            Say("error", $"adb would not start: {e.Message}");
            return;
        }
        _tracker = me;
    }

    void OnTrackerEnd(IChildProcess? proc)
    {
        if (proc is null || _tracker != proc)
            return;
        _tracker = null;
        _trackParser = new TrackParser();
        // adb's server went away (killed, crashed): start again in a while if anything still needs it
        if (Busy())
            Once(TrackRestart, EnsureTracking);
    }

    void StopTracking()
    {
        var t = _tracker;
        _tracker = null;
        t?.Stop();
    }

    /// <summary>KiteOS on_devices: adb's newest list, ranked (USB beats Wi-Fi unless Wi-Fi is preferred; a working
    /// connection beats an offline one). Only the phone in use counts (one at a time).</summary>
    internal void OnDevices(List<Device> devices)
    {
        _devices = devices;
        var live = new Dictionary<string, Live>();
        var present = new HashSet<string>();
        var ask = new List<Device>();
        var active = ActivePhone();
        var cableFirst = _settings.PreferCable;
        (bool, bool) RankOf(bool device, bool wifi) => (device, cableFirst ? !wifi : wifi);
        foreach (var d in devices)
        {
            present.Add(d.Serial);
            var pid = Reg.FindBySerial(d.Serial);
            if (pid is not null && pid != active)
                continue;            // another paired phone: not in use now (one at a time)
            if (pid is null)
            {
                switch (d.State)
                {
                    case "device":
                        // allowed on the phone since: ask who it is (a known second phone is not asked again)
                        if (_unknown.GetValueOrDefault(d.Serial) != "second-phone")
                        {
                            _unknown.Remove(d.Serial);
                            if (_identifying.Add(d.Serial))
                                ask.Add(d);
                        }
                        break;
                    case "unauthorized":
                    case "no-permissions":
                        _unknown[d.Serial] = d.State;
                        break;
                }
                continue;
            }
            var rank = RankOf(d.State == "device", d.Wifi);
            if (!live.TryGetValue(pid, out var best) || rank.CompareTo(RankOf(best.State == "device", best.Wifi)) > 0)
                live[pid] = new Live(d.Serial, d.State, d.Wifi);
        }
        foreach (var s in _unknown.Keys.ToList())
            if (!present.Contains(s))
                _unknown.Remove(s);
        _live = live;
        CheckAutoConnect();
        WatchAway();
        UpdateLaunchers();
        Changed_();
        if (_waiting.Count > 0)
            StartWaiting();
        foreach (var d in ask)
            Rt.Background(() => IdentifyWorker(d));
    }

    void IdentifyWorker(Device dev)
    {
        var r = Adb.Shell(dev.Serial, 15, "getprop ro.serialno; getprop ro.product.model; " +
                                          "getprop ro.build.version.release; settings get global device_name");
        var lines = r.Ok ? r.Out.Replace("\r", "").Split('\n').ToList() : [];
        while (lines.Count < 4)
            lines.Add("");
        var props = lines.Take(4).Select(x => x.Trim()).ToArray();
        Rt.Post(() => Identified(dev, props));
    }

    // KiteOS identified
    void Identified(Device dev, string[] props)
    {
        var serial = dev.Serial;
        _identifying.Remove(serial);
        var (serialno, model, android, devname) = (props[0], props[1], props[2], props[3]);
        if (serialno.Length == 0 && model.Length == 0)
            return;              // it went away while we asked; the next list tries again
        var pid = Names.PhoneIdFor(serialno, serial);
        var name = devname.Length > 0 && devname != "null" ? devname : model;
        var guid = _pairing?.Guid ?? "";
        var isNew = !Reg.Contains(pid);
        var pairingNow = _pairing is { Status: "waiting" or "connecting" or "pairing" };
        Reg.Add(pid, name, serial, android, guid);
        if (isNew && _settings.StartAtSignIn)
            SetAutostart(true);
        if (isNew && (pairingNow || Reg.Count == 1))
        {
            // paired just now (or the first phone): the one in use
            lock (_justPaired)
                _justPaired.Add(pid);           // open the companion's setup there
            if (pid != ActivePhone())
                UsePhone(pid);
        }
        else if (isNew)
        {
            // a phone that allowed this computer over its cable while another is in use: paired, not taken into use
            Say("info", $"{(name.Length > 0 ? name : "A phone")} is paired too. Choose it in Quick settings or the " +
                        "Phone app to use it.", true);
            Changed_();
            return;
        }
        if (_pairing is { Status: "connecting" or "pairing" })
        {
            _pairing.Status = "done";
            Say("paired", name.Length > 0 ? name : "Phone");
            Once(3, ClearPairing);
        }
        OnDevices(_devices);
        // a new phone's app list straight away (installs the companion)
        if (Reg.Apps(pid).Count == 0 && _refreshing.Add(pid))
            Rt.Background(() => AppsWorker(pid, serial));
    }

    // ------------------------------------------------------------------ app lists
    void AppsWorker(string phoneId, string serial)
    {
        List<AppRecord>? apps = null;
        var source = "";
        Dictionary<string, byte[]> icons = [];
        if (CatalogFromCompanion(phoneId, serial) is { } got)
        {
            (apps, icons) = got;
            source = "companion";
        }
        if (apps is null)
        {
            var r = RunScrcpyList(serial);
            apps = r.Code == 0 ? Streaming.ParseListApps(Text.Utf8(r.Out) + "\n" + r.Err) : [];
            source = "scrcpy";
        }
        Rt.Post(() => AppsDone(phoneId, apps, source, icons));
    }

    /// <summary>KiteOS ensure_companion: the companion is on the phone and new enough, installing it if not.</summary>
    internal bool EnsureCompanion(string serial)
    {
        var r = Adb.Shell(serial, 15, "pm", "list", "packages", "--show-versioncode", Companion.Package);
        var version = r.Ok ? Companion.ParseVersion(r.Out) : 0;
        var ok = version >= Companion.MinVersion ||
                 (!_noCompanionInstall && File.Exists(Tools.CompanionApk) && Adb.Install(serial, Tools.CompanionApk));
        if (!ok)
            // e.g. INSTALL_FAILED_UPDATE_INCOMPATIBLE: a companion signed by another build is on the phone
            AgentLog.Write($"companion {version} on {serial} is older than {Companion.MinVersion} and could not be updated");
        if (ok)
        {
            // auto-connect (the KiteOS tile); harmless when already granted
            Adb.Shell(serial, 15, Companion.GrantArgs());
            // the wallpaper, for the phone's picture in the Phone app
            Adb.Shell(serial, 15, Companion.WallpaperGrantArgs());
        }
        return ok;
    }

    (List<AppRecord>, Dictionary<string, byte[]>)? CatalogFromCompanion(string phoneId, string serial)
    {
        if (!EnsureCompanion(serial))
            return null;
        bool setup;
        lock (_justPaired)
            setup = _justPaired.Remove(phoneId);
        if (setup)
            // first pairing: the companion is installed and allowed; its setup opens now, not after the icons
            Adb.Shell(serial, 15, Companion.SetupArgs());
        var catalog = Companion.ParseCatalog(Adb.Read(serial, Companion.CatalogUri, 30));
        if (catalog is null)
            return null;
        var old = Reg.Apps(phoneId).ToDictionary(a => a.Package, a => a.IconHash);
        var need = catalog.Where(a => Names.ValidPackage(a.Package) && !(
            old.GetValueOrDefault(a.Package) == a.IconHash && a.IconHash.Length > 0 &&
            File.Exists(Places.IconFile(phoneId, a.Package)))).Select(a => a.Package).ToList();
        var icons = new Dictionary<string, byte[]>();
        var bundles = true;
        for (var i = 0; i < need.Count; i += Companion.IconsAtOnce)
        {
            var part = need.Skip(i).Take(Companion.IconsAtOnce).ToList();
            if (bundles)
            {
                // many icons in one read (one round trip, one start of the reader on the phone)
                var got = Companion.ParseIconBundle(Adb.Read(serial, Companion.IconsUri(part), 60));
                foreach (var (p, png) in got)
                    if (part.Contains(p))
                        icons[p] = png;
                if (got.Count > 0)
                    continue;
                bundles = false;         // an older companion: one icon a read
            }
            foreach (var pkg in part)
            {
                var png = Adb.Read(serial, Companion.IconUri(pkg), 10);
                if (Companion.GoodPng(png))
                    icons[pkg] = png!;
            }
        }
        return (catalog.Select(a => new AppRecord(a.Package, a.Label, a.System, a.IconHash)).ToList(), icons);
    }

    Dictionary<string, string?> ScrcpyEnv() => new(Adb.Env)
    {
        ["ADB"] = Adb.Path,
        ["SCRCPY_SERVER_PATH"] = Tools.ScrcpyServer,
    };

    string RunScrcpyEncoders(string serial)
    {
        var r = Rt.RunTool(Tools.Scrcpy, ["--serial=" + serial, "--list-encoders"], ScrcpyEnv(), 60);
        return r.Code is 124 or 127 ? "" : Text.Utf8(r.Out) + r.Err;
    }

    RunResult RunScrcpyList(string serial) =>
        Rt.RunTool(Tools.Scrcpy, ["--serial=" + serial, "--list-apps"], ScrcpyEnv(), 60);

    void AppsDone(string phoneId, List<AppRecord> apps, string source, Dictionary<string, byte[]> icons)
    {
        _refreshing.Remove(phoneId);
        if (!Reg.Contains(phoneId))
            return;                  // forgotten meanwhile
        if (apps.Count > 0)
        {
            try
            {
                var folder = Places.IconsDir(phoneId);
                Directory.CreateDirectory(folder);
                foreach (var (pkg, png) in icons)
                {
                    var tmp = Path.Combine(folder, $".{pkg}.tmp");
                    File.WriteAllBytes(tmp, png);
                    File.Move(tmp, Places.IconFile(phoneId, pkg), true);
                }
                Reg.SaveApps(phoneId, apps, source);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                AgentLog.Write("apps: " + e.Message);
            }
            // every app gets a launcher: Start's "Apps on <phone>" folder
            if (SerialOf(phoneId) is not null)
                ShowLaunchers(phoneId);
        }
        else
            Say("error", "The phone's apps could not be read. Unlock the phone and try again.");
        Changed_();
    }

    // ------------------------------------------------------------------ several phones
    void UsePhone(string phoneId)
    {
        var old = ActivePhone();
        if (old is not null && old != phoneId)
            LetGo(old);
        SaveSettings(_settings with { Active = phoneId });
        OnDevices(_devices);           // already connected (a cable): in use at once
        if (SerialOf(phoneId) is null)
        {
            _awayLooked = false;
            WatchAway();
            Rt.Background(() => AwayWorker(phoneId));
        }
    }

    /// <summary>KiteOS let_go: a phone no longer in use: all it had here ends.</summary>
    void LetGo(string phoneId)
    {
        foreach (var s in _sessions.Values.Where(s => s.PhoneId == phoneId).ToList())
            EndSession(s);
        foreach (var key in _waiting.Keys.Where(k => k.Item1 == phoneId).ToList())
            _waiting.Remove(key);
        Unlink(phoneId, SerialOf(phoneId));
        LetGoQuietly(phoneId);
        if (_live.Remove(phoneId, out var live) && live.Wifi)
            Rt.Background(() => Adb.Disconnect(live.Serial));
        HideLaunchers(phoneId);
    }

    void LetGoQuietly(string phoneId)
    {
        SoundOff(phoneId);
        UnwatchDrops(phoneId);
        ExtrasOff(phoneId);
        _autoChecked.Remove(phoneId);
        _awakeConnected.Remove(phoneId);
        CancelIn(_keepers, phoneId);
    }

    // ------------------------------------------------------------------ the phone link
    bool LinkOn => _settings.Link;

    void WantLink()
    {
        if (LinkOn)
            return;
        SaveSettings(_settings with { Link = true });
        Changed_();
    }

    /// <summary>KiteOS link_switched: off, the phone's windows close, a Wi-Fi connection is dropped, adb stops and
    /// nothing looks for the phone; on, it looks for the phone at once.</summary>
    void LinkSwitched(bool on)
    {
        if (on)
        {
            EnsureTracking();
            _awayLooked = false;
            WatchAway();
            Rt.Background(() => AwayWorker());
            return;
        }
        foreach (var s in _sessions.Values.ToList())
            EndSession(s);
        _waiting.Clear();
        foreach (var pid in _live.Keys.ToList())
        {
            Unlink(pid, SerialOf(pid));
            LetGoQuietly(pid);
        }
        Cancel(ref _awayId);
        StopTracking();
        _live = [];
        UpdateLaunchers();
        // Wi-Fi connections end with the server; the phone keeps its Wireless debugging
        KillServerLater();
        Touch();
    }

    void KillServerLater()
    {
        if (Installed && !_remoteServer && !_keepAdb && _serverUsed)
        {
            _serverUsed = false;
            Rt.Background(Adb.KillServer);
        }
    }

    // ------------------------------------------------------------------ idle
    /// <summary>KiteOS busy.</summary>
    internal bool Busy()
    {
        if (Reg.Count > 0 && Installed && LinkOn)
            return true;             // watching for the paired phone
        return _sessions.Count > 0 || _waiting.Count > 0 || _pairing is { Status: not "failed" } ||
               _refreshing.Count > 0 || _identifying.Count > 0;
    }

    void ArmIdle()
    {
        if (_idleTimer == 0 && !_stopped)
            _idleTimer = Later(IdleCheck, CheckIdle);
    }

    /// <summary>KiteOS check_idle. The Windows instance stays in the tray, so instead of ending it goes dormant:
    /// adb's server and the watchers stop until something needs them again.</summary>
    internal bool CheckIdle()
    {
        var limit = PowerMode == "saving" ? IdleSaving : IdleSeconds;
        if (!_dormant && !Busy() && Rt.Now - _lastCall > limit)
        {
            _dormant = true;
            StopTracking();
            Cancel(ref _awayId);
            KillServerLater();
        }
        return true;
    }

    void OnPowerChanged()
    {
        Changed_();
    }

    /// <summary>KiteOS stop: windows close, the keep-awake screens close, launchers go, the extras stop,
    /// DISCONNECTED, the tracker ends, adb's server is killed (unless KITE_PHONE_KEEP_ADB=1 or a remote server).</summary>
    void ShutDown(bool exit)
    {
        foreach (var s in _sessions.Values.ToList())
        {
            s.Closing = true;
            s.Proc?.Stop();
            CloseFrame(s);
        }
        foreach (var (pid, id) in _keepers.ToList())
        {
            Rt.Cancel(id);
            if (SerialOf(pid) is { } serial)
                RunAwake(serial, "stop", 5);
        }
        _keepers.Clear();
        foreach (var pid in Reg.Ids)
        {
            HideLaunchers(pid);
            ExtrasOff(pid);
            SoundOff(pid);
            UnwatchDrops(pid);
        }
        Cancel(ref _awayId);
        foreach (var (pid, id) in _linked.ToList())
        {
            Rt.Cancel(id);
            if (SerialOf(pid) is { } serial)
                Adb.Shell(serial, 5, Companion.DisconnectedArgs());
        }
        _linked.Clear();
        foreach (var id in _soundRetry.Values)
            Rt.Cancel(id);
        _soundRetry.Clear();
        _pairing?.Cancel.Cancel();
        _pairing = null;
        StopTracking();
        if (Installed && !_remoteServer && !_keepAdb && _serverUsed)
        {
            _serverUsed = false;
            Adb.KillServer();
        }
        if (exit)
        {
            Cancel(ref _idleTimer);
            _stopped = true;
        }
    }
}
