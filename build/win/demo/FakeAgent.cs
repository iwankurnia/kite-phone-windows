// A fake agent with canned state and status, for the tray and flyout demo.
using KitePhone.Core;

namespace KitePhone.Demo;

internal sealed class FakeAgent : IPhoneAgent
{
    public event Action? Changed;
    public event Action<string, string>? Message;
    public Action<string> Log = _ => { };

    AgentState state = new()
    {
        Installed = true,
        Phones =
        [
            new PhoneInfo { Id = "demo1", Name = "Pixel 8", Android = "17", State = "device", Wifi = true, Active = true },
            new PhoneInfo { Id = "demo2", Name = "Galaxy Tab S9", Android = "15", State = "away" },
        ],
        Power = "ac",
    };

    public AgentState State => state;

    public PhoneStatus Status { get; set; } = new()
    {
        Battery = 81,
        Charging = false,
        Wifi = "HomeNet",
        WifiBars = 3,
        Mobile = "Telkomsel",
        MobileBars = 2,
        WifiLink = 390,
        Media = new MediaInfo { Package = "com.android.settings", Title = "Morning Light", Artist = "The Kites", Album = "Open Skies", Playing = true },
        Ringer = "normal",
        Link = new LinkInfo { Connected = true, How = "wifi", Ms = 23, Fps = 30 },
        Name = "Pixel 8",
    };

    public void Ping() { }
    public void RestartConnection() { }
    public void SetVolume(string phoneId, int percent) { }
    public void SetQuality(int quality) => Log($"SetQuality {quality}");
    public void SetMaxFps(int fps) => Log($"SetMaxFps {fps}");
    public void QualityMenu(string phoneId, string package) { }
    public Task<string> StartPairingAsync() => Task.FromResult("WIFI:T:ADB;S:kiteos-demo;P:demo;;");
    public void CancelPairing() { }
    public Task PairWithCodeAsync(string address, string code) => Task.CompletedTask;
    public Task ConnectAddressAsync(string address) => Task.CompletedTask;
    public IReadOnlyList<AppEntry> ListApps(string phoneId) => [];
    public void RefreshApps(string phoneId) { }
    public Task LaunchAppAsync(string phoneId, string package) => Task.CompletedTask;
    public void CloseApp(string phoneId, string package) { }
    public void Forget(string phoneId) { }
    public void Disconnect(string phoneId) { }

    public void SetSetting(string name, bool value)
    {
        Log($"SetSetting {name} {value}");
        var s = state.Settings;
        s = name switch
        {
            "link" => s with { Link = value },
            "start_at_sign_in" => s with { StartAtSignIn = value },
            _ => s,
        };
        state = state with { Settings = s };
        Changed?.Invoke();
    }

    public PhoneStatus? GetPhoneStatus(string phoneId)
    {
        Log($"GetPhoneStatus {phoneId}");
        return phoneId == "demo1" ? Status with { Name = state.Phones.First(p => p.Id == phoneId).Name } : null;
    }

    public void Reconnect(string phoneId) { }
    public Task SwitchToWifiAsync(string phoneId) => Task.CompletedTask;
    public Task MirrorScreenAsync(string phoneId) => Task.CompletedTask;
    public void MediaKey(string phoneId, string key)
    {
        Log($"MediaKey {phoneId} {key}");
        if (key == "play-pause" && Status.Media is { } m)
            Status = Status with { Media = m with { Playing = !m.Playing } };
        Changed?.Invoke();
    }
    public string ToggleFit(string phoneId, string package) => "phone";
    public void SetRinger(string phoneId, string mode) { }

    public void SetActivePhone(string phoneId)
    {
        Log($"SetActivePhone {phoneId}");
        state = state with
        {
            Phones = state.Phones.Select(p => p with { Active = p.Id == phoneId, State = p.Id == phoneId ? "device" : "away" }).ToList(),
        };
        Changed?.Invoke();
    }

    public ILibrary Library => throw new NotSupportedException();

    public Task RemoveFromThisComputerAsync(bool keepPairings)
    {
        Log($"RemoveFromThisComputer keep={keepPairings}");
        return Task.CompletedTask;
    }

    public void Fire() => Changed?.Invoke();
    public void Say(string kind, string text) => Message?.Invoke(kind, text);
}
