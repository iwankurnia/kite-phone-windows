// The agent: the one part of KiteOS Phone that talks to phones (KiteOS kitephone/agent.py, kite-phoned on
// org.kiteos.Phone1). The Phone window, the tray, the Start shortcuts and the CLI are its clients. It waits on events:
// `adb track-devices` prints a new list only when a phone comes, goes or changes state. The only timed loops are
// KiteOS's: the pairing window (an mDNS look a second for two minutes), the away look (15 s, 60 s in Battery saver),
// the companion's link word (30 s), the keep-awake renewal (120 s), the protected-video check (2 s) and the idle
// check (30 s).
//
// Split by subject: PhoneAgent.cs (state, calls), Connections.cs (adb's device list, phones, pairing, idle),
// Sessions.cs (windows, sound, protected videos), Extras.cs (notifications, clipboard, ringer), Status.cs.
// Threading: everything here runs on the UI thread (the constructor captures SynchronizationContext.Current);
// adb work runs on Rt.Background and comes back with Rt.Post, as KiteOS's threads and GLib.idle_add.
using KitePhone.Core;

namespace KitePhone.Agent;

/// <summary>Where the tools are (Paths by default) and whether they are there (KiteOS adb.installed).</summary>
internal sealed record AgentTools(string Adb, string Scrcpy, string ScrcpyServer, string CompanionApk, Func<bool> Installed)
{
    public static AgentTools FromPaths() => new(Paths.Adb, Paths.Scrcpy, Paths.ScrcpyServer, Paths.CompanionApk,
        () => File.Exists(Paths.Adb) && File.Exists(Paths.Scrcpy));
}

public sealed partial class PhoneAgent : IPhoneAgent
{
    // ---- KiteOS agent.py's constants ----
    internal static readonly double IdleSeconds =
        double.TryParse(Environment.GetEnvironmentVariable("KITE_PHONE_IDLE"), out var idle) ? idle : 300;
    internal const double IdleSaving = 60;
    internal const double IdleCheck = 30;
    /// <summary>A launch for a phone not connected yet waits this long for it.</summary>
    internal const double LaunchWait = 15;
    internal const int AwakeFor = 300;
    internal const double AwakeRenew = 120;
    /// <summary>KiteOS SPLASH_MAX / SPLASH_LOOK_MS: scrcpy's window is looked for this often, this long.</summary>
    internal const double WindowLook = 0.1, WindowLookMax = 10;
    internal const double MeasureAfter = 0.5;
    internal const double OnPhoneCheck = 2, OnPhoneMax = 15 * 60;
    internal const double FpsFresh = 5;
    internal const double SoundRetry = 30;
    internal const double QualityFresh = 60;
    internal const double StatusFresh = 10;
    internal const int LinkFor = 75;
    internal const double LinkRenew = 30;
    internal const int WifiPort = 5555;
    internal const double AwayFirst = 3, AwayCheck = 15, AwayCheckSaving = 60;
    internal const double TrackRestart = 5;
    internal const double StreamRestart = 30;

    readonly IAppFrames _frames;
    readonly IShellLinks _links;
    readonly INotifier _notifier;
    readonly IClipboardHost _clipboard;
    readonly IPowerInfo _power;
    readonly IAutostart _autostart;
    internal readonly IAdb Adb;
    internal readonly AgentRuntime Rt;
    internal readonly Places Places;
    internal readonly Registry Reg;
    internal readonly AgentTools Tools;
    readonly bool _remoteServer;
    /// <summary>KITE_PHONE_KEEP_ADB=1: never `adb kill-server` (a shared adb server, the demo and tests).</summary>
    readonly bool _keepAdb;
    readonly string _hostName = Environment.MachineName;

    // KiteOS Agent.__init__
    Dictionary<string, Live> _live = [];
    List<Device> _devices = [];
    readonly HashSet<string> _identifying = [];
    readonly Dictionary<string, string> _unknown = [];
    internal IReadOnlyDictionary<string, string> Unknown => _unknown;
    internal IReadOnlyDictionary<(string, string), double> Waiting => _waiting;
    readonly Dictionary<(string, string), Session> _sessions = [];
    readonly Dictionary<string, Kept> _sound = [];
    readonly Dictionary<string, long> _soundRetry = [];
    readonly Dictionary<string, Kept> _dropWatch = [];
    PairingRun? _pairing;
    internal PairingRun? PairingNow { get => _pairing; set => _pairing = value; }
    readonly HashSet<string> _refreshing = [];
    internal bool Refreshing => _refreshing.Count > 0;
    IChildProcess? _tracker;
    TrackParser _trackParser = new();
    double _lastCall;
    internal double LastCall { get => _lastCall; set => _lastCall = value; }
    readonly Dictionary<(string, string), double> _waiting = [];
    PhoneSettings _settings;
    readonly Dictionary<string, bool> _shown = [];
    readonly Dictionary<string, long> _keepers = [];
    readonly HashSet<string> _awakeConnected = [];
    long _awayId;
    bool _awayLooked;
    readonly Dictionary<string, long> _linked = [];
    readonly HashSet<string> _justPaired = [];
    readonly HashSet<string> _rechecks = [];
    readonly Dictionary<string, StatusEntry> _status = [];
    internal Dictionary<string, StatusEntry> StatusCache => _status;
    readonly Dictionary<string, LinkQuality> _quality = [];
    readonly Dictionary<string, List<LinkQuality>> _linkHistory = [];   // the last minutes' measurements (KeepLinkMeasure)
    readonly Dictionary<string, HostLink?> _hostLink = [];              // this computer's own Wi-Fi leg to the phone
    readonly HashSet<string> _measuring = [];                           // phones whose link is being measured now
    readonly HashSet<string> _reading = [];
    readonly Dictionary<string, string> _autoChecked = [];
    long _idleTimer;
    bool _started;

    AgentState _state = new();
    bool _dirty = true;
    bool _changedPosted;

    public PhoneAgent(IAppFrames frames, IShellLinks links, INotifier notifier, IClipboardHost clipboard, IPowerInfo power,
        IAutostart autostart)
        : this(frames, links, notifier, clipboard, power, autostart, new Adb(),
            new AgentRuntime(SynchronizationContext.Current), Places.Default, AgentTools.FromPaths())
    {
    }

    internal PhoneAgent(IAppFrames frames, IShellLinks links, INotifier notifier, IClipboardHost clipboard, IPowerInfo power,
        IAutostart autostart, IAdb adb, AgentRuntime runtime, Places places, AgentTools tools)
    {
        _frames = frames;
        _links = links;
        _notifier = notifier;
        _clipboard = clipboard;
        _power = power;
        _autostart = autostart;
        Adb = adb;
        Rt = runtime;
        Places = places;
        Tools = tools;
        AgentLog.File ??= places.LogFile;
        Reg = new Registry(places);
        _settings = SettingsStore.Load(places.SettingsFile);
        _remoteServer = Agent.Adb.RemoteServer;
        _keepAdb = Environment.GetEnvironmentVariable("KITE_PHONE_KEEP_ADB") == "1";
        _lastCall = Rt.Now;
        Library = new PhoneLibrary(this);
    }

    public event Action? Changed;
    public event Action<string, string>? Message;

    public ILibrary Library { get; }

    public AgentState State
    {
        get
        {
            if (_dirty)
            {
                _state = BuildState();
                _dirty = false;
            }
            return _state;
        }
    }

    internal PhoneSettings Settings => _settings;
    internal IReadOnlyDictionary<(string, string), Session> Sessions => _sessions;
    internal IReadOnlyDictionary<string, Live> LiveConnections => _live;
    internal INotifier Notifier => _notifier;
    internal string PowerMode => Streaming.PowerMode(_power.Mode);
    bool Installed => Tools.Installed();

    /// <summary>KiteOS main(): watch for the paired phone, and the idle check. Call once, on the UI thread.</summary>
    public void Start()
    {
        if (_started)
            return;
        _started = true;
        _stopped = false;
        _notifier.Activated += OnNoteActivated;
        _notifier.ButtonPressed += OnNoteButton;
        _notifier.Dismissed += OnNoteDismissed;
        _clipboard.Copied += OnLocalClip;
        _power.Changed += OnPowerChanged;
        try
        {
            _links.EnsureAppShortcut();
        }
        catch (Exception e)
        {
            AgentLog.Write("app shortcut: " + e.Message);
        }
        // the portable folder may have moved since the sign-in entry was written: it follows this exe again
        // (only rewritten when it names another path; left alone when the user switched it off)
        if (Reg.Count > 0 && _settings.StartAtSignIn)
            SetAutostart(true);
        if (Reg.Count > 0 && Installed)
        {
            EnsureTracking();
            // shortcuts left from before (a crash, a power cut) go unless the phone shows up
            UpdateLaunchers();
        }
        ArmIdle();
        Changed_();
    }

    /// <summary>KiteOS agent.stop (the agent's exit): windows close, DISCONNECTED, launchers hidden, the extras stop,
    /// adb's server is killed (not with KITE_PHONE_KEEP_ADB=1 or a remote server).</summary>
    public void Stop()
    {
        ShutDown(exit: true);
        if (_started)
        {
            _notifier.Activated -= OnNoteActivated;
            _notifier.ButtonPressed -= OnNoteButton;
            _notifier.Dismissed -= OnNoteDismissed;
            _clipboard.Copied -= OnLocalClip;
            _power.Changed -= OnPowerChanged;
            _started = false;
        }
    }

    // ------------------------------------------------------------------ helpers
    void Touch() => _lastCall = Rt.Now;

    /// <summary>KiteOS changed(): clients re-read State (coalesced into one Changed per turn of the UI thread).</summary>
    internal void Changed_()
    {
        _dirty = true;
        if (_changedPosted)
            return;
        _changedPosted = true;
        Rt.Post(() =>
        {
            _changedPosted = false;
            Changed?.Invoke();
        });
    }

    /// <summary>KiteOS message(): to the Phone window; with NOTIFY also a toast (an app opened from Start or the
    /// taskbar has nobody else to tell).</summary>
    internal void Say(string kind, string text, bool notify = false)
    {
        Message?.Invoke(kind, text);
        if (notify)
        {
            try
            {
                _notifier.Notify(text);
            }
            catch (Exception e)
            {
                AgentLog.Write("notify: " + e.Message);
            }
        }
    }

    void NeedTools()
    {
        if (!Installed)
            throw new PhoneError("NotInstalled", "The phone tools are not installed yet.");
    }

    void NeedPhone(string phoneId)
    {
        if (!Names.ValidId(phoneId) || !Reg.Contains(phoneId))
            throw new PhoneError("NoPhone", "No paired phone with that name.");
    }

    /// <summary>For the Library: the phone's serial, or NotConnected.</summary>
    internal string LibrarySerial(string phoneId)
    {
        Touch();
        NeedPhone(phoneId);
        return SerialOf(phoneId) ?? throw new PhoneError("NotConnected", "The phone is not connected.");
    }

    internal string? SerialOf(string phoneId) =>
        _live.TryGetValue(phoneId, out var l) && l.State == "device" ? l.Serial : null;

    string NameOf(string phoneId, string fallback = "Phone") => Reg.NameOf(phoneId, fallback);

    void SaveSettings(PhoneSettings s)
    {
        _settings = s;
        try
        {
            SettingsStore.Save(Places.SettingsFile, s);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AgentLog.Write("settings: " + e.Message);
        }
    }

    static Task Sync(Action action)
    {
        try
        {
            action();
            return Task.CompletedTask;
        }
        catch (PhoneError e)
        {
            return Task.FromException(e);
        }
    }

    /// <summary>Work off the UI thread whose end the caller awaits.</summary>
    Task Work(Action work)
    {
        var done = new TaskCompletionSource();
        Rt.Background(() =>
        {
            try
            {
                work();
            }
            finally
            {
                Rt.Post(() => done.TrySetResult());
            }
        });
        return done.Task;
    }

    // ------------------------------------------------------------------ state
    AgentState BuildState()
    {
        var active = ActivePhone();
        var phones = new List<PhoneInfo>();
        // the phone in use first: everything that shows one phone shows that one
        var all = Reg.Phones;
        foreach (var pid in all.Keys.OrderBy(pid => pid != active))
        {
            var rec = all[pid];
            _live.TryGetValue(pid, out var live);
            var wallpaper = Places.WallpaperFile(pid);
            phones.Add(new PhoneInfo
            {
                Id = pid, Name = rec.Name, Android = rec.Android, State = live?.State ?? "away", Wifi = live?.Wifi ?? false,
                Address = live is { Wifi: true } ? live.Serial : "",
                Serial = live is { State: "device" } ? live.Serial : "",
                Refreshing = _refreshing.Contains(pid), Active = pid == active,
                Wallpaper = File.Exists(wallpaper) ? wallpaper : "",
                Notes = NoteCounts(pid),
            });
        }
        return new AgentState
        {
            Installed = Installed,
            Phones = phones,
            Sessions = _sessions.Values.Select(s => new SessionInfo(s.PhoneId, s.Package, s.Label)).ToList(),
            Pairing = _pairing is null ? null : new PairingInfo { Payload = _pairing.Payload, Status = _pairing.Status, Error = _pairing.Error },
            Other = _unknown.Select(kv => new OtherDevice(kv.Key, kv.Value)).ToList(),
            Power = PowerMode,
            Settings = _settings,
        };
    }

    // ------------------------------------------------------------------ calls
    public void Ping() => Touch();

    public IReadOnlyList<AppEntry> ListApps(string phoneId)
    {
        Touch();
        NeedPhone(phoneId);
        return AppEntries(phoneId);
    }

    List<AppEntry> AppEntries(string phoneId) => Reg.Apps(phoneId).Select(a =>
    {
        var icon = Places.IconFile(phoneId, a.Package);
        return new AppEntry { Package = a.Package, Label = a.Label, System = a.System, IconHash = a.IconHash, Icon = File.Exists(icon) ? icon : "" };
    }).ToList();

    public void RefreshApps(string phoneId)
    {
        Touch();
        NeedPhone(phoneId);
        NeedTools();
        var serial = SerialOf(phoneId) ?? throw new PhoneError("Away", $"{NameOf(phoneId, "The phone")} is not connected.");
        if (!_refreshing.Add(phoneId))
            return;
        Changed_();
        Rt.Background(() => AppsWorker(phoneId, serial));
    }

    public void SetSetting(string name, bool value)
    {
        Touch();
        var next = SettingsStore.With(_settings, name, value) ?? throw new PhoneError("BadSetting", $"No setting called {name}.");
        SaveSettings(next);
        switch (name)
        {
            case "sound":
                // at once, for the phones connected now
                foreach (var pid in _live.Keys.ToList())
                {
                    if (value && SerialOf(pid) is { } serial)
                        SoundOn(pid, serial);
                    else
                        SoundOff(pid);
                }
                break;
            case "prefer_cable":
                OnDevices(_devices);    // the other connection may carry it now
                break;
            case "notifications" or "clipboard" or "vibrate":
                ExtrasSetting(name, value);
                break;
            case "link":
                LinkSwitched(value);
                break;
            case "start_at_sign_in":
                SetAutostart(value && Reg.Count > 0);
                break;
        }
        Changed_();
    }

    /// <summary>KiteOS m_SetSetting "quality": the windows opened from now on (open ones keep theirs).</summary>
    public void SetQuality(int quality)
    {
        Touch();
        var next = SettingsStore.WithQuality(_settings, quality) ?? throw new PhoneError("BadSetting",
            "Picture quality is 0 (Automatic) or one of " + string.Join(", ", KitePhone.Stream.ServerArgs.QualitySteps) + ".");
        SaveSettings(next);
        Changed_();
    }

    /// <summary>KiteOS m_SetSetting "max_fps": the windows opened from now on (open ones keep theirs).</summary>
    public void SetMaxFps(int fps)
    {
        Touch();
        var next = SettingsStore.WithMaxFps(_settings, fps) ?? throw new PhoneError("BadSetting",
            "Maximum frame rate is 0 (Automatic) or one of " + string.Join(", ", PhoneSettings.FpsChoices.Where(f => f > 0)) + ".");
        SaveSettings(next);
        Changed_();
    }

    void SetAutostart(bool on)
    {
        try
        {
            if (_autostart.IsOn != on)
                _autostart.Set(on);
        }
        catch (Exception e)
        {
            AgentLog.Write("autostart: " + e.Message);
        }
    }

    public string ToggleFit(string phoneId, string package)
    {
        Touch();
        NeedPhone(phoneId);
        if (!Names.ValidPackage(package))
            throw new PhoneError("BadPackage", "That is not an app name.");
        var keep = !SettingsStore.KeptPhoneSize(Places.FitFile).Contains(package);
        SettingsStore.KeepPhoneSize(Places.FitFile, package, keep);
        if (_sessions.TryGetValue((phoneId, package), out var s))
        {
            s.Frame?.SetFit(keep);
            s.Reopen = true;
            EndSession(s);
        }
        return keep ? "phone" : "window";
    }

    /// <summary>KiteOS QualityMenu: the window's picture quality menu (the title bar's quality button); a step
    /// chosen there reopens the window at it. scrcpy.exe's windows (KITE_PHONE_SCRCPY=1) have none.</summary>
    public void QualityMenu(string phoneId, string package)
    {
        Touch();
        NeedPhone(phoneId);
        if (!_sessions.TryGetValue((phoneId, package), out var s) || s.Frame is not { } frame)
            throw new PhoneError("NotOpen", "That app is not open.");
        if (!Rt.OwnPicture)
        {
            Say("info", "Picture quality needs KiteOS Phone's own picture, not scrcpy's window.");
            return;
        }
        frame.ShowQualityMenu();
    }

    public void MediaKey(string phoneId, string key)
    {
        Touch();
        NeedPhone(phoneId);
        var argv = StatusText.MediaKeyArgs(key) ?? throw new PhoneError("BadKey", $"No media key called {key}.");
        var serial = SerialOf(phoneId) ?? throw new PhoneError("Away", AwayText(phoneId));
        var wifi = _live.GetValueOrDefault(phoneId)?.Wifi ?? false;
        _reading.Add(phoneId);
        Rt.Background(() =>
        {
            Adb.Shell(serial, 10, argv);
            Rt.Sleep(0.6);              // the app takes a moment to change its state
            StatusWorker(phoneId, serial, wifi);
        });
    }

    string AwayText(string phoneId) =>
        $"{NameOf(phoneId, "The phone")} is not connected. Unlock it and check that it is on the same Wi-Fi, or plug it in.";

    /// <summary>KiteOS active_phone: the one chosen, else the first; null without a phone.</summary>
    internal string? ActivePhone()
    {
        var want = _settings.Active;
        if (want.Length > 0 && Reg.Contains(want))
            return want;
        return Reg.Ids.FirstOrDefault();
    }

    public void SetActivePhone(string phoneId)
    {
        Touch();
        NeedPhone(phoneId);
        if (phoneId == ActivePhone())
        {
            if (SerialOf(phoneId) is null)
                Reconnect(phoneId);
            return;
        }
        UsePhone(phoneId);
        WantLink();
        Changed_();
    }

    /// <summary>Windows only: undo everything outside the portable folder (KiteOS: apt purge's postrm + prerm).</summary>
    public async Task RemoveFromThisComputerAsync(bool keepPairings)
    {
        Touch();
        var procs = _sessions.Values.Select(s => s.Proc).ToList();
        ShutDown(exit: true);
        foreach (var s in _sessions.Values.ToList())
            CloseFrame(s);
        try { _links.RemoveAll(); } catch (Exception e) { AgentLog.Write("links: " + e.Message); }
        try { _notifier.RemoveAllPhoneNotifications(); } catch (Exception e) { AgentLog.Write("notes: " + e.Message); }
        SetAutostart(false);
        AgentLog.File = null;
        var home = Places.Home;
        var keep = keepPairings ? new[] { Places.StateDir, Places.SettingsFile } : [];
        await Task.Run(() =>
        {
            Thread.Sleep(procs.Count > 0 ? 2500 : 0);    // scrcpy ends (killed after 2 s at most)
            DeleteHome(home, keep);
        });
    }

    static void DeleteHome(string home, string[] keep)
    {
        if (!Directory.Exists(home))
            return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(home).ToList())
        {
            if (keep.Any(k => string.Equals(Path.GetFullPath(k), Path.GetFullPath(entry), StringComparison.OrdinalIgnoreCase)))
                continue;
            try
            {
                if (Directory.Exists(entry))
                    Directory.Delete(entry, true);
                else
                    File.Delete(entry);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (keep.Length == 0)
        {
            try { Directory.Delete(home, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
