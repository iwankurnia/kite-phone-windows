// What the phone shares beyond its apps' windows (KiteOS kitephone/extras.py, PhoneExtras): its notifications as
// Windows toasts (INotifier), the clipboard both ways (IClipboardHost), and ring/vibrate/silent.
// Notifications already in the phone's tray when it connects (companion 1.0.44+, "earlier"; owner, 2026-12-15) go
// quietly into Windows' notification centre with the phone's own time: no pop-ups, no sound. Those shown here now
// are counted per app for the Phone app's badges (PhoneInfo.Notes): Changed when one comes or goes, no timer.
// Battery: all of it waits for events. While the phone is connected there is one idle `adb exec-out` for the
// companion's events, one idle `adb shell` with the clipboard bridge (with "clipboard" on) and one with ScreenBridge
// (managed sleep, while the companion's service is on); Windows' clipboard listener replaces wl-paste --watch.
// Nothing runs while no phone is connected.
using System.Security.Cryptography;
using KitePhone.Core;

namespace KitePhone.Agent;

public sealed partial class PhoneAgent
{
    internal const int NotesKept = 200;
    internal const double ClipSettle = 0.15;

    readonly HashSet<string> _companionOk = [];
    readonly Dictionary<string, Kept> _events = [];
    /// <summary>(phone, key) -> the toast's key here.</summary>
    readonly Dictionary<(string, string), string> _notes = [];
    readonly OrderedDictionary<string, NoteInfo> _noteInfo = new();
    readonly Dictionary<string, Kept> _clips = [];
    bool _clipWatching;
    string? _clipLast;
    string? _clipPendingText;
    long _clipPending;
    /// <summary>Managed sleep: the ScreenBridge per connected phone, and the phones it has dark now.</summary>
    readonly Dictionary<string, Kept> _screens = [];
    readonly HashSet<string> _dark = [];
    internal const double ScreenEndGrace = 1.5;
    readonly Dictionary<string, string> _ringerKnown = [];
    readonly Dictionary<string, (int Level, int Max)> _volumeKnown = [];

    /// <summary>The toast's key for a phone notification (a toast tag has 64 characters at most).</summary>
    internal static string NoteKey(string phoneId, string key) => Text.Sha1Hex($"{phoneId}\0{key}");

    // ------------------------------------------------------------------ the connection
    /// <summary>KiteOS extras_on: the companion is new enough and the phone is connected: what the settings ask for.</summary>
    void ExtrasOn(string phoneId, string serial)
    {
        if (SerialOf(phoneId) != serial)
            return;
        _companionOk.Add(phoneId);
        // the events stream runs while the phone is connected: the ringer comes on it; notifications only with the
        // listener allowed
        EventsOn(phoneId, serial);
        if (_settings.Clipboard)
            ClipOn(phoneId, serial);
        if (_linked.ContainsKey(phoneId))
            ScreenOn(phoneId, serial);      // linked already (the connection moved); else Link starts it
    }

    void ExtrasMoved(string phoneId, string serial)
    {
        if (_events.TryGetValue(phoneId, out var e) && e.Serial != serial)
            EventsOff(phoneId);
        if (_clips.TryGetValue(phoneId, out var c) && c.Serial != serial)
            ClipOff(phoneId);
        if (_screens.TryGetValue(phoneId, out var s) && s.Serial != serial)
            ScreenOff(phoneId, letGo: false);      // the new connection's bridge takes over (ExtrasOn)
    }

    void ExtrasOff(string phoneId)
    {
        _companionOk.Remove(phoneId);
        _ringerKnown.Remove(phoneId);
        _volumeKnown.Remove(phoneId);
        EventsOff(phoneId);
        ClipOff(phoneId);
        ScreenOff(phoneId);
    }

    /// <summary>KiteOS extras_setting: a setting changed: at once, for the phones connected now.</summary>
    void ExtrasSetting(string name, bool on)
    {
        foreach (var pid in _live.Keys.ToList())
        {
            if (SerialOf(pid) is not { } serial)
                continue;
            switch (name)
            {
                case "notifications":
                    Rt.Background(() => Adb.Shell(serial, 15, Companion.ListenerArgs(on)));
                    if (!on)
                        RemovePhoneNotes(pid);
                    break;
                case "clipboard" when _companionOk.Contains(pid):
                    if (on) ClipOn(pid, serial); else ClipOff(pid);
                    break;
                case "vibrate":
                    RenewLink(pid);        // the companion hears it with the next word
                    break;
            }
        }
        if (name == "notifications" && !on)
        {
            try { _notifier.RemoveAllPhoneNotifications(); } catch (Exception e) { AgentLog.Write("notes: " + e.Message); }
            ForgetAllNotes();
        }
    }

    // ------------------------------------------------------------------ notifications
    void EventsOn(string phoneId, string serial)
    {
        if (_events.ContainsKey(phoneId))
            return;
        Kept? entry = null;
        try
        {
            var proc = Rt.Spawn(new ChildSpec(Adb.Path, ["-s", serial, "exec-out", "content", "read", "--uri", Companion.EventsUri],
                    Adb.Env) { MergeErrors = false },
                line =>
                {
                    if (entry is not null && _events.GetValueOrDefault(phoneId) == entry)
                        OnEvent(phoneId, line);
                },
                _ => OnEventsEnd(phoneId, entry));
            entry = new Kept(proc, serial, Rt.Now);
            _events[phoneId] = entry;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            AgentLog.Write("events: " + e.Message);
        }
    }

    void EventsOff(string phoneId)
    {
        _ringerKnown.Remove(phoneId);
        _volumeKnown.Remove(phoneId);
        if (_events.Remove(phoneId, out var entry))
            entry.Stop();
    }

    void OnEventsEnd(string phoneId, Kept? entry)
    {
        if (entry is null || _events.GetValueOrDefault(phoneId) != entry || entry.Stopping)
            return;
        _events.Remove(phoneId);
        // it ended by itself with the phone still there (the companion was updated, a hiccup): again in a while
        Once(StreamRestart, () =>
        {
            if (SerialOf(phoneId) is { } serial && _companionOk.Contains(phoneId))
                EventsOn(phoneId, serial);
        });
    }

    internal void OnEvent(string phoneId, string line)
    {
        if (Companion.ParseEvent(line) is not { } ev)
            return;
        switch (ev.Type)
        {
            case "hello" or "ringer" or "media":
                RingerNow(phoneId, ev.Ringer);
                VolumeNow(phoneId, ev.Volume, ev.VolumeMax);
                return;
            case "removed":
                if (_notes.Remove((phoneId, ev.Key), out var key))
                {
                    try { _notifier.RemovePhoneNotification(key); } catch (Exception e) { AgentLog.Write("notes: " + e.Message); }
                    ForgetNote(key);
                }
                return;
        }
        if (_settings.Notifications)
            ShowNote(phoneId, ev);
    }

    void ShowNote(string phoneId, PhoneEvent ev)
    {
        var key = NoteKey(phoneId, ev.Key);
        var icon = Names.ValidPackage(ev.Package) ? Places.IconFile(phoneId, ev.Package) : "";
        var picture = NotePicture(key, ev);
        // the toast's text is plain (no markup to escape, unlike the freedesktop body)
        var summary = ev.Title.Length > 0 ? ev.Title : ev.App;
        try
        {
            _notifier.ShowPhoneNotification(key, phoneId, ev.Package, ev.App, summary, ev.Text,
                icon.Length > 0 && File.Exists(icon) ? icon : "", picture ?? "",
                ev.Actions.Select(a => (a.Index, a.Title)).ToList(), quiet: ev.Earlier, when: ev.When);
        }
        catch (Exception e)
        {
            AgentLog.Write("notes: " + e.Message);
            return;
        }
        _notes[(phoneId, ev.Key)] = key;
        var had = _noteInfo.TryGetValue(key, out var old);
        if (had && old!.Picture is { } oldPicture && oldPicture != picture)
            TryDelete(oldPicture);
        _noteInfo.Remove(key);
        _noteInfo[key] = new NoteInfo(phoneId, ev.Key, ev.Package, picture);
        while (_noteInfo.Count > NotesKept)
            ForgetNote(_noteInfo.GetAt(0).Key);
        if (!had || old!.Package != ev.Package)
            Changed_();         // a badge in the Phone app's Apps tab
    }

    /// <summary>{package: its notifications shown here now} for PHONE (the Apps tab's badges).</summary>
    internal Dictionary<string, int> NoteCounts(string phoneId) =>
        PhoneNotes.Counts(_noteInfo.Values.Select(n => (n.Phone, n.Package)), phoneId);

    /// <summary>The sender's picture (a contact's photo) as a file the toast can show.</summary>
    string? NotePicture(string key, PhoneEvent ev)
    {
        if (string.IsNullOrEmpty(ev.Picture))
            return null;
        byte[] png;
        try
        {
            png = Convert.FromBase64String(ev.Picture);
        }
        catch (FormatException)
        {
            return null;
        }
        if (!Companion.GoodPng(png))
            return null;
        var path = Path.Combine(Places.NotesDir, key + ".png");
        try
        {
            Directory.CreateDirectory(Places.NotesDir);
            File.WriteAllBytes(path + ".tmp", png);
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return path;
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    NoteInfo? ForgetNote(string key)
    {
        if (!_noteInfo.Remove(key, out var info))
            return null;
        Changed_();             // its badge
        if (_notes.GetValueOrDefault((info.Phone, info.Key)) == key)
            _notes.Remove((info.Phone, info.Key));
        if (info.Picture is not null)
            TryDelete(info.Picture);
        return info;
    }

    void ForgetAllNotes()
    {
        foreach (var key in _noteInfo.Keys.ToList())
            ForgetNote(key);
        _notes.Clear();
    }

    void RemovePhoneNotes(string phoneId)
    {
        foreach (var (k, key) in _notes.Where(kv => kv.Key.Item1 == phoneId).ToList())
        {
            try { _notifier.RemovePhoneNotification(key); } catch (Exception e) { AgentLog.Write("notes: " + e.Message); }
            ForgetNote(key);
        }
    }

    /// <summary>A click on the toast: the app opens here (KiteOS ActionInvoked "default").</summary>
    void OnNoteActivated(string key)
    {
        if (!_noteInfo.TryGetValue(key, out var info) || info.Package.Length == 0)
            return;
        if (!Reg.Apps(info.Phone).Any(a => a.Package == info.Package))
            return;
        LaunchAppAsync(info.Phone, info.Package).ContinueWith(t => AgentLog.Write("open: " + t.Exception?.GetBaseException().Message),
            TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>A toast's button: the phone's button is pressed (KiteOS "press-N").</summary>
    void OnNoteButton(string key, int index)
    {
        if (!_noteInfo.TryGetValue(key, out var info) || SerialOf(info.Phone) is not { } serial)
            return;
        var args = Companion.PressArgs(info.Key, index);
        Rt.Background(() => Adb.Shell(serial, 15, args));
    }

    /// <summary>Dismissed by the person: gone from the phone too (KiteOS NotificationClosed reason 2).</summary>
    void OnNoteDismissed(string key)
    {
        if (!_noteInfo.TryGetValue(key, out var info))
            return;
        if (SerialOf(info.Phone) is { } serial)
        {
            var args = Companion.DismissArgs(info.Key);
            Rt.Background(() => Adb.Shell(serial, 15, args));
        }
        ForgetNote(key);
    }

    // ------------------------------------------------------------------ clipboard
    void ClipOn(string phoneId, string serial)
    {
        if (_clips.ContainsKey(phoneId))
            return;
        Kept? entry = null;
        try
        {
            var proc = Rt.Spawn(new ChildSpec(Adb.Path, ["-s", serial, "shell", "-T", Companion.ClipCommand], Adb.Env)
                    { Stdin = true, MergeErrors = false },
                line =>
                {
                    if (entry is not null && _clips.GetValueOrDefault(phoneId) == entry)
                        OnClipLine(entry, line);
                },
                _ => OnClipEnd(phoneId, entry));
            entry = new Kept(proc, serial, Rt.Now);
            _clips[phoneId] = entry;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            AgentLog.Write("clipboard: " + e.Message);
            return;
        }
        ClipWatchOn();
    }

    void ClipOff(string phoneId)
    {
        if (_clips.Remove(phoneId, out var entry))
            entry.Stop();
        if (_clips.Count == 0)
            ClipWatchOff();
    }

    void OnClipEnd(string phoneId, Kept? entry)
    {
        if (entry is null || _clips.GetValueOrDefault(phoneId) != entry || entry.Stopping)
            return;
        _clips.Remove(phoneId);
        if (_clips.Count == 0)
            ClipWatchOff();
        Once(StreamRestart, () =>
        {
            if (SerialOf(phoneId) is { } serial && _companionOk.Contains(phoneId) && _settings.Clipboard)
                ClipOn(phoneId, serial);
        });
    }

    void OnClipLine(Kept entry, string line)
    {
        if (Companion.ParseClipLine(line) is not { } what)
            return;
        if (what.Kind == "ready")
            entry.Ready = true;
        else if (what.Kind == "clip" && what.Value != _clipLast)
        {
            // the phone copied: here too (SetText is not raised back as Copied)
            _clipLast = what.Value;
            try { _clipboard.SetText(what.Value!); } catch (Exception e) { AgentLog.Write("clipboard: " + e.Message); }
        }
    }

    void ClipWatchOn()
    {
        if (_clipWatching)
            return;
        try
        {
            _clipboard.Start();
            _clipWatching = true;
        }
        catch (Exception e)
        {
            AgentLog.Write("clipboard: " + e.Message);
        }
    }

    void ClipWatchOff()
    {
        if (_clipWatching)
        {
            _clipWatching = false;
            try { _clipboard.Stop(); } catch (Exception e) { AgentLog.Write("clipboard: " + e.Message); }
        }
        Cancel(ref _clipPending);
        _clipPendingText = null;
    }

    /// <summary>KiteOS on_local_clip: text copied here goes to the phone CLIP_SETTLE_MS later (several changes in a
    /// row send only the last). A password manager's copy is not raised at all (IClipboardHost).</summary>
    void OnLocalClip(string text)
    {
        if (!_clipWatching || string.IsNullOrEmpty(text) || text == _clipLast)
            return;
        Cancel(ref _clipPending);
        _clipPendingText = text;
        _clipPending = Later(ClipSettle, () =>
        {
            _clipPending = 0;
            var t = _clipPendingText;
            _clipPendingText = null;
            if (t is null || t == _clipLast)
                return false;
            _clipLast = t;
            if (Companion.ClipLine(t) is not { } line)
                return false;
            foreach (var c in _clips.Values.ToList())
            {
                var proc = c.Proc;
                Rt.Background(() => proc.Write(line));
            }
            return false;
        });
    }

    // ------------------------------------------------------------------ managed sleep
    /// <summary>Managed sleep (owner, 2026-12-14): while the phone is connected it never really sleeps; ScreenBridge,
    /// one idle `adb shell` per phone, turns every sleep Android would take (its screen timeout, the power button)
    /// into a locked phone with its panel off that stays awake, so the windows here keep working. To the owner it is
    /// the phone's usual screen timeout. The phone goes dark as soon as the bridge is up.</summary>
    void ScreenOn(string phoneId, string serial)
    {
        if (_screens.ContainsKey(phoneId))
            return;
        Kept? entry = null;
        try
        {
            var proc = Rt.Spawn(new ChildSpec(Adb.Path, ["-s", serial, "shell", "-T", Companion.ScreenCommand], Adb.Env)
                    { Stdin = true, MergeErrors = false },
                line =>
                {
                    if (entry is not null && _screens.GetValueOrDefault(phoneId) == entry)
                        OnScreenLine(phoneId, entry, line);
                },
                _ => OnScreenEnd(phoneId, entry));
            entry = new Kept(proc, serial, Rt.Now);
            _screens[phoneId] = entry;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            AgentLog.Write("screen: " + e.Message);
        }
    }

    /// <summary>The phone is let go: a dark phone sleeps for real (the bridge does it on END), then the bridge goes.
    /// LET_GO false: only the bridge goes (the connection moved; the next one's bridge carries on).</summary>
    void ScreenOff(string phoneId, bool letGo = true)
    {
        if (letGo)
            _dark.Remove(phoneId);
        if (!_screens.Remove(phoneId, out var entry))
            return;
        entry.Stopping = true;
        if (!letGo)
        {
            entry.Stop();
            return;
        }
        // written at once (a pipe write): on the way out the adb server is killed soon after
        entry.Proc.Write(Companion.ScreenEnd);
        Later(ScreenEndGrace, () =>
        {
            entry.Stop();
            return false;
        });
    }

    /// <summary>Tell ScreenBridge DARK or LIGHT (a phone without one: nothing).</summary>
    void ScreenSay(string phoneId, string word)
    {
        if (_screens.TryGetValue(phoneId, out var entry) && entry.Ready)
        {
            var proc = entry.Proc;
            Rt.Background(() => proc.Write(word));
        }
    }

    internal bool Managed(string phoneId) => _screens.ContainsKey(phoneId);

    void OnScreenLine(string phoneId, Kept entry, string line)
    {
        if (Companion.ParseScreenLine(line) is not { } what)
            return;
        switch (what.Kind)
        {
            case "ready":
                entry.Ready = true;
                // dark at once when the computer connects (owner, 2026-12-14), unless its own screen is shown here
                if (!_sessions.ContainsKey((phoneId, Streaming.Screen)))
                    ScreenSay(phoneId, Companion.ScreenDark);
                break;
            case "dark" when _dark.Add(phoneId):
            case "light" when _dark.Remove(phoneId):
                RenewLink(phoneId);         // the companion holds the screen on only while it is dark
                break;
            case "error":
                AgentLog.Write("screen: " + what.Value);
                break;
        }
    }

    void OnScreenEnd(string phoneId, Kept? entry)
    {
        if (entry is null || _screens.GetValueOrDefault(phoneId) != entry || entry.Stopping)
            return;
        _screens.Remove(phoneId);
        if (_dark.Remove(phoneId))
            RenewLink(phoneId);
        Once(StreamRestart, () =>
        {
            if (SerialOf(phoneId) is { } serial && _companionOk.Contains(phoneId))
                ScreenOn(phoneId, serial);
        });
    }

    // ------------------------------------------------------------------ ringer
    /// <summary>KiteOS ringer_now: the phone said its ringer: in the status the Phone app reads, at once.</summary>
    void RingerNow(string phoneId, string? mode)
    {
        if (string.IsNullOrEmpty(mode))
            return;
        _ringerKnown[phoneId] = mode;
        if (_status.GetValueOrDefault(phoneId) is { Phone: { } phone } known && phone.Ringer != mode)
        {
            known.Phone = phone with { Ringer = mode };
            Changed_();
        }
    }

    // ------------------------------------------------------------------ media volume
    /// <summary>The phone said its media volume (owner, 2026-12-10: the volume from KiteOS Phone).</summary>
    void VolumeNow(string phoneId, int? level, int? max)
    {
        if (level is not { } l || max is not { } m || m <= 0)
            return;
        var now = (Math.Clamp(l, 0, m), m);
        if (_volumeKnown.TryGetValue(phoneId, out var was) && was == now)
            return;
        _volumeKnown[phoneId] = now;
        Changed_();
    }

    /// <summary>The slider: the phone's media volume, now, while phone windows are open too (the level from
    /// before they opened still comes back when they close).</summary>
    public void SetVolume(string phoneId, int level)
    {
        Touch();
        NeedPhone(phoneId);
        var serial = SerialOf(phoneId) ?? throw new PhoneError("NotConnected", "The phone is not connected.");
        if (!_volumeKnown.TryGetValue(phoneId, out var known))
            throw new PhoneError("NoVolume", "The phone has not said its volume yet.");
        level = Math.Clamp(level, 0, known.Max);
        _volumeKnown[phoneId] = (level, known.Max);
        Rt.Background(() =>
        {
            var r = Adb.Shell(serial, 15, Companion.VolumeArgs(level));
            if (!r.Ok || !r.Out.Contains("result=1", StringComparison.Ordinal))
                Rt.Post(() => Say("error", "The phone did not change its volume."));
        });
    }

    public void SetRinger(string phoneId, string mode)
    {
        Touch();
        NeedPhone(phoneId);
        var serial = SerialOf(phoneId) ?? throw new PhoneError("NotConnected", "The phone is not connected.");
        if (!Companion.RingerModes.Contains(mode))
            throw new PhoneError("BadMode", "Ring, vibrate or silent.");
        if (_status.GetValueOrDefault(phoneId) is { } known)
            known.Time = double.NegativeInfinity;
        Rt.Background(() =>
        {
            var r = Adb.Shell(serial, 15, Companion.RingerArgs(mode));
            if (!r.Ok || (r.Out + r.Err).Contains("rror", StringComparison.Ordinal))
                Rt.Post(() => Say("error", "The phone did not change its ringer."));
            // read the phone again, so the Phone app shows what it is now
            StatusWorker(phoneId, serial, false);
        });
    }
}
