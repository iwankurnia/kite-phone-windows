// A pretend agent and library with canned data, for the Phone window's demo and checks. Nothing here talks
// to a phone, opens a file or writes outside the demo's temp folder.
using KitePhone.Core;

namespace KitePhone.Demo;

internal sealed class FakeAgent : IPhoneAgent
{
    public event Action? Changed;
    public event Action<string, string>? Message;
    public AgentState State { get; private set; }
    public ILibrary Library { get; } = new FakeLibrary();
    public int Pings { get; private set; }
    public int StatusReads { get; private set; }
    readonly bool away;

    public FakeAgent(bool away, bool noPhones)
    {
        this.away = away;
        var phones = noPhones ? new List<PhoneInfo>() :
        [
            new PhoneInfo
            {
                Id = "a1b2c3", Name = "Galaxy S24", Android = "16", State = away ? "away" : "device", Wifi = true,
                Address = "192.168.1.20:37123", Serial = "adb-R5CX123-abc._adb-tls-connect._tcp", Active = true,
                Wallpaper = Assets.Wallpaper,
            },
            new PhoneInfo { Id = "p8x", Name = "Pixel 8", Android = "15", State = "away", Serial = "38011FDJH00", Active = false },
        ];
        State = new AgentState
        {
            Installed = true,
            Phones = phones,
            Sessions = away || noPhones ? [] :
            [
                new SessionInfo("a1b2c3", "com.spotify.music", "Spotify"),
                new SessionInfo("a1b2c3", "com.whatsapp", "WhatsApp"),
            ],
            Other = [new OtherDevice("R58N70ABCDE", "unauthorized")],
            Power = "balanced",
        };
    }

    void Set(AgentState s)
    {
        State = s;
        Changed?.Invoke();
    }

    public void Say(string kind, string text) => Message?.Invoke(kind, text);

    public void Ping() => Pings++;

    public Task<string> StartPairingAsync()
    {
        const string payload = "WIFI:T:ADB;S:kiteos-ab12cd34;P:Xy12Ab34Cd56;;";
        Set(State with { Pairing = new PairingInfo { Payload = payload, Status = "waiting" } });
        return Task.FromResult(payload);
    }

    public void CancelPairing() => Set(State with { Pairing = null });
    public Task PairWithCodeAsync(string address, string code) => Task.CompletedTask;
    public Task ConnectAddressAsync(string address) { Say("info", "Connected."); return Task.CompletedTask; }

    public IReadOnlyList<AppEntry> ListApps(string phoneId) => Assets.AppNames.Select((n, i) => new AppEntry
    {
        Package = "com.example." + new string(n.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray()),
        Label = n,
        Icon = File.Exists(Assets.Icon(i)) ? Assets.Icon(i) : "",
    }).Append(new AppEntry { Package = "com.spotify.music", Label = "Spotify", Icon = Assets.Icon(12) })
      .GroupBy(a => a.Package).Select(g => g.First()).ToList();

    public void RefreshApps(string phoneId)
    {
        Set(State with { Phones = State.Phones.Select(p => p.Id == phoneId ? p with { Refreshing = true } : p).ToList() });
    }

    public Task LaunchAppAsync(string phoneId, string package) => Task.CompletedTask;
    public void CloseApp(string phoneId, string package) =>
        Set(State with { Sessions = State.Sessions.Where(s => s.Package != package).ToList() });
    public void Forget(string phoneId) => Set(State with { Phones = State.Phones.Where(p => p.Id != phoneId).ToList() });
    public void Disconnect(string phoneId) { }

    public void SetSetting(string name, bool value)
    {
        var s = State.Settings;
        s = name switch
        {
            "screen_off" => s with { ScreenOff = value }, "sound" => s with { Sound = value },
            "prefer_cable" => s with { PreferCable = value }, "link" => s with { Link = value },
            "notifications" => s with { Notifications = value }, "clipboard" => s with { Clipboard = value },
            "vibrate" => s with { Vibrate = value }, "start_at_sign_in" => s with { StartAtSignIn = value },
            _ => throw new PhoneError("BadSetting", "No such setting: " + name),
        };
        Set(State with { Settings = s });
    }

    public void SetQuality(int quality) => Set(State with { Settings = State.Settings with { Quality = quality } });
    public void SetMaxFps(int fps) => Set(State with { Settings = State.Settings with { MaxFps = fps } });
    public void QualityMenu(string phoneId, string package) { }
    public void SetVolume(string phoneId, int level) { }
    public void RestartConnection() { }

    public PhoneStatus? GetPhoneStatus(string phoneId)
    {
        StatusReads++;
        if (away) return null;
        return new PhoneStatus
        {
            Battery = 76, Charging = true, Wifi = "Home 5G", WifiBars = 3, Mobile = "Telkomsel", MobileBars = 2,
            WifiLink = 433, Ringer = "vibrate", Name = "Galaxy S24",
            Media = new MediaInfo { Package = "com.spotify.music", Title = "Bohemian Rhapsody", Artist = "Queen", Album = "A Night at the Opera", Playing = true },
            Link = new LinkInfo { Connected = true, How = "wifi", Ms = 19, Fps = 58 },
        };
    }

    public void Reconnect(string phoneId) { }
    public Task SwitchToWifiAsync(string phoneId) => Task.CompletedTask;
    public Task MirrorScreenAsync(string phoneId) => Task.CompletedTask;
    public void MediaKey(string phoneId, string key) { }
    public string ToggleFit(string phoneId, string package) => "window";
    public void SetRinger(string phoneId, string mode) { }

    public void SetActivePhone(string phoneId) =>
        Set(State with { Phones = State.Phones.Select(p => p with { Active = p.Id == phoneId }).ToList() });

    public Task RemoveFromThisComputerAsync(bool keepPairings) => Task.CompletedTask;
}

internal sealed class FakeLibrary : ILibrary
{
    readonly List<MediaItem> media;
    readonly Dictionary<string, List<PhoneFile>> tree = [];
    readonly List<PackageInfo> packages;

    public FakeLibrary()
    {
        long now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        media = Enumerable.Range(0, 500).Select(i =>
        {
            bool video = i % 7 == 3;
            string name = video ? $"VID_2026{i:0000}.mp4" : $"IMG_2026{i:0000}.jpg";
            return new MediaItem((video ? "v" : "i") + (10000 + i), 10000 + i, video ? "video" : "image", name,
                video ? "video/mp4" : "image/jpeg", 1_200_000 + i * 7919L, now - i * 3_600_000L, i % 3 == 0 ? 3000 : 4000,
                i % 3 == 0 ? 4000 : 3000, video ? (5 + i % 300) * 1000L : 0, "/sdcard/DCIM/Camera/" + name, "Camera");
        }).ToList();

        long t = DateTimeOffset.Now.ToUnixTimeSeconds();
        void Dir(string path, params (string Name, bool Folder, long Size)[] items) =>
            tree[path] = items.Select((x, i) => new PhoneFile(path + "/" + x.Name, x.Name, x.Folder, x.Size, t - i * 86_400)).ToList();
        Dir("/sdcard", ("Alarms", true, 0), ("Android", true, 0), ("DCIM", true, 0), ("Documents", true, 0),
            ("Download", true, 0), ("Movies", true, 0), ("Music", true, 0), ("Pictures", true, 0), (".thumbnails", true, 0),
            (".nomedia", false, 0), ("notes.txt", false, 2_345), ("backup-2026-12-01.zip", false, 734_003_200),
            ("Recording 12.m4a", false, 4_812_000));
        Dir("/sdcard/DCIM", ("Camera", true, 0), ("Screenshots", true, 0));
        Dir("/sdcard/Download", ("invoice-0042.pdf", false, 182_330), ("kite-phone-companion.apk", false, 2_940_000),
            ("holiday.jpg", false, 3_100_000));
        Dir("/storage", ("emulated", true, 0), ("self", true, 0), ("1A2B-3C4D", true, 0));
        Dir("/storage/1A2B-3C4D", ("Android", true, 0), ("DCIM", true, 0), ("Music", true, 0), ("song.mp3", false, 5_100_000));
        foreach (var d in new[] { "Alarms", "Android", "Documents", "Movies", "Music", "Pictures" }) tree["/sdcard/" + d] = [];

        packages = Enumerable.Range(0, 60).Select(i =>
        {
            string label = i < Assets.AppNames.Length ? Assets.AppNames[i] : $"System service {i}";
            bool system = i % 3 == 0 || i >= Assets.AppNames.Length;
            string pkg = "com.example." + new string(label.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
            return new PackageInfo(pkg, label, $"{1 + i % 9}.{i % 13}.{i * 7 % 100}", 1000 + i, system, system && i % 2 == 0,
                i % 11 != 5, i < Assets.AppNames.Length, 0, 0, "", [], "", 12_000_000L * (1 + i % 17), 3_000_000L * (i % 23), 0,
                i < Assets.AppNames.Length && File.Exists(Assets.Icon(i)) ? Assets.Icon(i) : "");
        }).ToList();
    }

    public async Task<MediaPage> MediaAsync(string phoneId, int offset, int count, CancellationToken ct = default)
    {
        await Task.Delay(150, ct);
        return new MediaPage(media.Count, offset, media.Skip(offset).Take(count).ToList());
    }

    public async Task<IReadOnlyDictionary<string, string>> ThumbsAsync(string phoneId, IReadOnlyList<MediaItem> items, CancellationToken ct = default)
    {
        await Task.Delay(200, ct);
        return items.ToDictionary(i => i.Key, i => Assets.Thumb((int)(i.Id - 10000) % 500));
    }

    public async Task<IReadOnlyList<PhoneFile>> ListAsync(string phoneId, string folder, bool hidden, CancellationToken ct = default)
    {
        await Task.Delay(60, ct);
        if (folder == "/sdcard/DCIM/Camera")
            return media.Select(m => new PhoneFile(m.Path, m.Name, false, m.Size, m.Taken / 1000)).ToList();
        return tree.TryGetValue(folder, out var l) ? l.ToList() : [];
    }

    public async Task<IReadOnlyList<PhoneVolume>> VolumesAsync(string phoneId, CancellationToken ct = default)
    {
        await Task.Delay(40, ct);
        return [new PhoneVolume("/storage/1A2B-3C4D", "SD card", true)];
    }

    public async Task<IReadOnlyList<PackageInfo>> PackagesAsync(string phoneId, CancellationToken ct = default)
    {
        await Task.Delay(250, ct);
        return packages;
    }

    public async Task<IReadOnlyList<string>> PullAsync(string phoneId, IReadOnlyList<string> phonePaths, string localFolder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        // only into the demo's own temp folder; anywhere else it pretends
        var got = new List<string>();
        for (int i = 0; i < phonePaths.Count; i++)
        {
            await Task.Delay(300, ct);
            progress?.Report((i + 1.0) / phonePaths.Count);
            string to = Path.Combine(localFolder, Path.GetFileName(phonePaths[i]));
            if (localFolder.StartsWith(Paths.Home, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(localFolder);
                await File.WriteAllTextAsync(to, "demo copy of " + phonePaths[i], ct);
            }
            got.Add(to);
        }
        return got;
    }

    public async Task PushAsync(string phoneId, IReadOnlyList<string> localPaths, string phoneFolder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        for (int i = 1; i <= 10; i++) { await Task.Delay(80, ct); progress?.Report(i / 10.0); }
    }

    public Task DeleteAsync(string phoneId, IReadOnlyList<string> phonePaths) => Task.CompletedTask;
    public Task RenameAsync(string phoneId, string phonePath, string newName) => Task.CompletedTask;
    public Task NewFolderAsync(string phoneId, string parent, string name) => Task.CompletedTask;
    public Task<string> SaveApkAsync(string phoneId, PackageInfo app, string localFolder, CancellationToken ct = default) =>
        Task.FromResult(Path.Combine(localFolder, app.Package + ".apk"));
    public Task InstallAsync(string phoneId, IReadOnlyList<string> apkPaths, IProgress<double>? progress = null) => Task.CompletedTask;
    public Task UninstallAsync(string phoneId, string package) => Task.CompletedTask;
    public Task StopAsync(string phoneId, string package) => Task.CompletedTask;
    public Task OpenAsync(string phoneId, string phonePath) => Task.CompletedTask;
}
