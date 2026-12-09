// The phone's status for the Phone window and the tray (KiteOS agent.py m_GetPhoneStatus, status_worker,
// ping_once, status_done). Read only while something asks: nothing reads the phone otherwise.
using KitePhone.Core;

namespace KitePhone.Agent;

public sealed partial class PhoneAgent
{
    /// <summary>KiteOS m_GetPhoneStatus: the phone's battery, Wi-Fi and mobile network and the link, as last read;
    /// a read older than STATUS_FRESH s starts a new one in the background (Changed follows). Null while the phone
    /// is connected and has not been read yet.</summary>
    public PhoneStatus? GetPhoneStatus(string phoneId)
    {
        Touch();
        NeedPhone(phoneId);
        var serial = SerialOf(phoneId);
        var live = _live.GetValueOrDefault(phoneId);
        _status.TryGetValue(phoneId, out var known);
        if (serial is not null && !_reading.Contains(phoneId) && Rt.Now - (known?.Time ?? double.NegativeInfinity) >= StatusFresh)
        {
            _reading.Add(phoneId);
            var wifi = live?.Wifi ?? false;
            Rt.Background(() => StatusWorker(phoneId, serial, wifi));
        }
        if (serial is not null && known?.Phone is null)
            return null;
        var p = known?.Phone;
        return new PhoneStatus
        {
            Battery = p?.Battery, Charging = p?.Charging ?? false, Wifi = p?.Wifi ?? "", WifiBars = p?.WifiBars,
            Mobile = p?.Mobile ?? "", MobileBars = p?.MobileBars, WifiLink = p?.WifiLink, Media = p?.Media,
            Ringer = p?.Ringer ?? "",
            Volume = _volumeKnown.TryGetValue(phoneId, out var vol) ? vol.Level : null,
            VolumeMax = _volumeKnown.TryGetValue(phoneId, out var vmax) ? vmax.Max : null,
            Link = new LinkInfo
            {
                Connected = serial is not null, How = live is { Wifi: true } ? "wifi" : "cable",
                Ms = serial is not null ? known?.Ms : null, Fps = StreamFps(phoneId),
            },
            Name = NameOf(phoneId),
        };
    }

    /// <summary>KiteOS status_worker: the phone's status, and the link's response time: over Wi-Fi one ping to the
    /// phone, on a cable the read's own time.</summary>
    void StatusWorker(string phoneId, string serial, bool wifi)
    {
        var start = Rt.Now;
        var r = Adb.Shell(serial, 15, StatusText.Command);
        var ms = (int)((Rt.Now - start) * 1000);
        if (wifi && PingOnce(phoneId) is { } rtt)
            ms = rtt;
        var phone = r.Ok ? StatusText.Parse(r.Out) : null;
        Rt.Post(() => StatusDone(phoneId, phone, ms));
    }

    /// <summary>KiteOS ping_once: one ping to the phone's Wi-Fi address, its round trip in ms, or null.</summary>
    int? PingOnce(string phoneId)
    {
        var host = Host(Reg.Get(phoneId)?.Address ?? "");
        return host.Length == 0 ? null : Rt.PingOnce(host);
    }

    void StatusDone(string phoneId, PhoneRead? phone, int ms)
    {
        _reading.Remove(phoneId);
        // the events stream says each change as it happens: a read that started before it may not bring the old one back
        if (phone is not null && _ringerKnown.TryGetValue(phoneId, out var ringer))
            phone = phone with { Ringer = ringer };
        if (phone is not null)
            _status[phoneId] = new StatusEntry { Phone = phone, Ms = ms, Time = Rt.Now };
        Changed_();
    }
}
